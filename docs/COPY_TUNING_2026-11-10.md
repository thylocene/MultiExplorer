# Copy-engine measurement and tuning — 10 November 2026

**Release follow-up:** The user subsequently requested MSI 1.8.120. The fresh Release package is
signed with the existing MultiExplorer certificate; all 7,496 packaged application files match
the publish, signature integrity verifies, and all 17 installer launch checks pass. The component
measurements below remain Debug measurements. The tested Debug output is preserved.

**Baseline:** Debug 1.8.119  
**Updated build:** Debug 1.8.120  
**Machine:** KIOXIA KXG60ZNV1T02 NVMe, one local C: NTFS volume, 16 logical processors  
**Runtime:** .NET 8.0.33

The existing transfer limits perform well on this machine. Higher file, large-file or directory
concurrency did not produce a consistent improvement across the workloads. The retained tuning
therefore reduces copy preparation: repeated Keep both names and unnecessary stream-policy work.

## Transfer-concurrency measurements

The sweep performs 36 measured copies plus an untimed warm-up for each workload. Each profile has
three repetitions in seeded randomized order and a fresh destination each time. Every run verifies
SHA-256 payloads, lengths, file modification times, directory structure and completion counts.

The harness compiles the current FastFileOperation source with Release optimization, changing only
its namespace and the concurrency selector. It uses the saved Debug 1.8.119 helper for preflight,
native CopyFile2, metadata and state persistence. Source/helper hashes are retained in provenance.
These timings are not timings of a complete Release application or its installer.

Profiles are **file workers / simultaneous large files / directory-completion workers**. The local
production setting is **16/4/2** on this processor; the threshold for large files remains 32 MiB.

| Workload | Current 16/4/2 median | Alternative medians |
| --- | ---: | --- |
| 1,536 × 32 KiB files, 65 folders | 1.137 s | 8/4/2: 1.528 s; 24/4/2: 1.178 s |
| 512 × 2 KiB files, 1,041 folders | 1.001 s | 16/4/4: 1.092 s; 16/4/8: 0.980 s |
| Eight 64 MiB files | 0.117 s | 16/2/2: 0.149 s; 16/8/2: 0.117 s |
| Eight 64 MiB files plus 512 × 32 KiB files | 0.376 s | 8/4/2: 0.456 s; 24/4/2: 0.355 s |

Application-copy timing includes preflight, eligibility, transfers, timestamps, directory
finalization and normal progress-state writes. A separate explicit flush pass follows every copy,
before verification and cleanup. Median flush times for the current profile are 2.781 s, 0.691 s,
0.361 s and 1.103 s respectively. Opening and closing the files are included in that diagnostic
flush pass, so it is not a measurement of deferred writes alone.

Windows caches are warm and normal applications/security software remain running. Variability is
retained: small-file 24-worker copies range from 0.866 to 2.266 seconds; the current profile ranges
from 1.009 to 1.212 seconds. The folder-heavy first round is slower across profiles. A small median
difference from three runs is insufficient evidence for changing general defaults.

The raw-copy sweep does not establish cold-cache, sustained physical-disk, HDD, cross-drive,
network or compressed-destination throughput. No network share was used. Existing local/network
limits, transfer flags, compression handling and native copy implementation remain unchanged.

## Measured preparation improvements in the actual Debug helpers

A separate harness loads the saved 1.8.119 helper and the delivered 1.8.120 helper in separate
processes. Both run under .NET 8.0.33. Each workload has one warm-up followed by five measured
samples; the following values are medians. Every sample's result is validated after timing.

| Preparation workload | Debug 1.8.119 | Debug 1.8.120 |
| --- | ---: | ---: |
| Plan 1,000 equally named Keep both items | 105.157 ms | 1.061 ms |
| Plan 5,000 equally named Keep both items | 1,401.532 ms | 4.916 ms |
| Evaluate stream policy for 100,000 ordinary files | 51.559 ms | 0.595 ms |

| Managed allocation per workload | Before | After |
| --- | ---: | ---: |
| 1,000 Keep both items | 31,168,960 bytes | 410,112 bytes |
| 5,000 Keep both items | 698,549,920 bytes | 2,013,112 bytes |
| 100,000 stream-policy decisions | 3,200,000 bytes | 0 bytes |

The name fixture has actual existing destination entries `same.txt`, `same (2).txt` and
`same (4).txt`. Source paths are not opened because this workload measures name planning only.
All 5,000 generated names are checked in order, including the preserved suffix gaps. The same local
NTFS volume supplies real capabilities for the policy benchmark; the 100,000 paths are existing
strings and are not opened. Directory policy still requires checking source stream support.

These are preparation measurements, not elapsed times for copying 5,000 file payloads. The strong
gain applies to many identical original names. Ordinary copies without name conflicts do not
perform this naming loop. The stream-policy benchmark isolates CPU/allocation work and does not
measure complete preflight or disk throughput. Reflection overhead is included once per allocation
call; a bound delegate invokes policy checks without per-path reflection.

An earlier paired source experiment also verified both algorithms and their output equality. Its
Release measurements are retained as `preparation-results.json`; the tables above use the actual
Debug helper records instead.

## Implementation

[CopyNameAllocator](../CopyNameAllocator.cs) previously restarted at suffix 2 for every item.
With repeated original names, each item scanned the names reserved by all earlier items. The
number of comparisons and temporary strings therefore grew quadratically.

The allocator now remembers the next suffix per original name and file/folder kind within each
destination's current call. Reservations only grow, so earlier rejected suffixes cannot become
free during that call. Existing/planned names, extension placement, dotted folder names,
case rules, cancellation and lowest-available numbering remain in use. The next operation starts
fresh, and native collision protection still handles destinations changed after preparation.

[CopyPathProfile](../CopyPathProfile.cs) now determines whether a stream probe is needed before
normalizing the source path and looking up its cached volume capabilities. Ordinary files whose
destination preserves streams avoid that unused lookup. Directory checks and checks for streamless
destinations remain active, as verified across all source/destination capability combinations.

## Validation and delivery

All **120 selected copy cases pass**, including **13 new cases**, with no failures or skipped cases.
Coverage includes naming gaps/repeated names, case and dotted folders, independent destinations,
cancellation, source/destination stream combinations, preflight, native conflicts/reviewed copies,
normal/compressed copies, metadata, pause/resume and descendant-before-parent folder finalization.
All 36 measured copies also pass complete verification.

The standard Debug build succeeds with no warnings or errors. App and helper identify as 1.8.120;
tested helper/application hashes and loose Help/release notes are checked against the delivered
output. Existing 1.8.119 features are retained. The prior general-UI cleanup issue remains recorded
in its build history; copy-focused validation does not establish a fix for it. The initial Debug
delivery did not build an installer; the subsequent explicit MSI request is recorded above.

The executable is:

```text
C:\Projects\MultiExplorer\bin\Debug\net8.0-windows10.0.18362.0\MultiExplorer.exe
```

Close an existing instance before testing. Keep the entire Debug folder and its subfolders together
when transferring it to another computer.

## Reproduction records

```text
C:\Users\piscda\AppData\Local\Temp\MultiExplorer.CopyTuning.4a7e4654640043edadea7c8571b462ea
```

`results.json` and `concurrency-summary.json` contain all 36 transfer samples and summaries.
`before-assembly-results.json`, `after-assembly-results.json` and `assembly-comparison.json`
contain the final Debug preparation measurements. `copy-tuning-regression.trx` records the tests.
`provenance.json`, the source backups, both harnesses and the saved baseline helper are retained.
Generated transfer fixtures were removed after verification; the small naming fixtures remain in
this task's temporary directory. The source sweep's initial generated report is retained separately
because its inherited header described the historical harness; the corrected report uses this
pass's date and per-profile directory worker counts.
