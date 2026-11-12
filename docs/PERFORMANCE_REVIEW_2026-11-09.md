# Deeper performance review — 9 November 2026

**Release follow-up:** The user subsequently requested an updated MSI. Release 1.8.115
has been published, packaged and signed with the existing MultiExplorer certificate.
All 244 selected Release checks and 17 installer launch checks passed; all 7,496
published payload files matched the extracted MSI. The CMS signature and MSI digest
were independently verified. This MSI request used Release only and preserved the
existing Debug binaries. The component timings and Debug delivery status below
describe the earlier performance pass.

**Baseline:** Debug 1.8.114  
**Source implementation:** Debug 1.8.115  
**Build status:** Code compiles without warnings or errors; 168 component cases pass.
The final standard Debug output is pending because the running MultiExplorer executable is locked.
The compiled component assemblies used for tests and measurements are diagnostic artifacts.

Five changes address repeated work in selected-size calculation, content scanning, hit storage,
metadata sorting and copy eligibility. The largest measured gains are in sparse text searches and
copy requests with many destinations. Measurements describe these workloads, rather than overall
application speed.

## Measurements and limits

The diagnostic projects reference compiled application/helper assemblies and do not rebuild the
application into another output folder. The final source was compiled through the standard
project's Compile target while the executable remained open. The normal Debug build initially
failed copying the locked executable. Finishing that build and testing the delivered output
remain required after the app exits.

All data is synthetic and local under a unique system temporary directory. No user files or
network shares were used as scratch space. Fixture creation is excluded from timings. Runs use
.NET 8.0.33 on 16 logical processors, with framework-dependent Debug application code. The pinned
self-contained Release runtime remains 8.0.31. There is one warm-up followed by seven samples per
core workload; the copy-eligibility harness uses one warm-up and five samples per request size.
Tables show medians. Allocation figures are means from process-wide managed allocation counters.

The existing application remained running. Background work, antivirus, storage cache and runtime
tiering cause variation; unchanged cache/name-sort controls also vary. The complete workflow,
cold startup, sustained storage throughput, Release performance, GPU frame rate and network
throughput were not measured. Network policy is covered with fake drive providers and skipped
UNC inputs, without contacting a share.

### Component timings

| Workload | 1.8.114 | 1.8.115 compiled code | Ratio |
| --- | ---: | ---: | ---: |
| Total 5,000 selected local files | 507.14 ms | 274.74 ms | 1.85× |
| Search 16 MiB, one literal hit | 126.69 ms | 17.49 ms | 7.24× |
| Search 16 MiB, no literal hits | 132.29 ms | 18.38 ms | 7.20× |
| Search 256 × approximately 64 KiB files | 196.28 ms | 75.82 ms | 2.59× |
| Literal search, 100,000 hits | 215.31 ms | 98.13 ms | 2.19× |
| Regex search, 100,000 hits | 173.09 ms | 119.93 ms | 1.44× |
| Sort 50,000 files by equal sizes | 75.73 ms | 46.00 ms | 1.65× |
| Sort 50,000 files by equal modified times | 90.90 ms | 54.67 ms | 1.66× |
| Sort 50,000 unique sizes | 50.42 ms | 47.69 ms | 1.06× |
| Sort 50,000 unique modified times | 82.80 ms | 68.59 ms | 1.21× |

The Name comparer and ordering policy are preserved. Nine complete 50,000-row order checksums
match the baseline across tied, mixed and unique datasets, for Name, Size and Date modified.
Results and statistics are checked on every timed search, including hit totals, matching files,
errors, pending work and completion status. Archive-read runs verify every record.

### Managed allocations

MB here means 1,000,000 bytes.

| Workload | Before | After |
| --- | ---: | ---: |
| Archive 100,000 existing hit records | 32.09 MB | 0.25 MB |
| Literal search with 100,000 hits | 66.71 MB | 34.82 MB |
| Regex search with 100,000 hits | 135.09 MB | 73.65 MB |
| Search 256 small files | 60.39 MB | 43.61 MB |
| Unique-key sort of 50,000 files | 13.07 MB | 9.00 MB |

In separate, freshly started memory probes, 500 completed archives containing 102 hits each
retained 16.93 MB before and 0.40 MB after a full garbage
collection. Their handles remain open for paging, while completed write buffers are released.
The retained-memory fields at the end of the general timing runs are excluded: unrelated
previous-workload objects can become collectible across that measurement. Only the dedicated
memory-baseline and memory-candidate process results support this comparison.

## 1. Selected-size totals

Source: [SelectionSizeCalculator.cs](../SelectionSizeCalculator.cs).

Previously every selected path queried its drive type, then a file's attributes and length were
read through separate metadata objects. A large selection repeatedly queried the same drive.

A dictionary now shares successful drive-type probes only within the current calculation.
The next calculation probes again, so remapping a drive does not leave a process-wide cached
answer. Failed probes are not retained. UNC inputs and drives classified as network locations
are skipped before file access. A FileInfo instance supplies both attributes and length from
the current metadata read. Missing entries keep the total incomplete; recursive folder handling
and directory-link exclusion remain in use. Cancellation is checked before even an empty
calculation can probe a drive.

The one-folder/5,000-file control remained inexpensive, around 6–7 ms. The improvement targets
selecting individual files, and reduces repeated metadata and drive work off the UI thread.

## 2. Content scanning and excerpts

Source: [FileSearchService.cs](../FileSearchService.cs).

The binary detector previously examined every decoded character in managed code. SearchValues
and span searches now locate unusual controls, keeping the same NUL rule and percentage threshold.
Line-feed counting uses the framework's span counter. Both retain existing matching semantics.

Literal reads go directly into the existing overlap window, saving a 32 Ki-character allocation
per file and the copy from a second buffer. Cross-buffer matches retain their existing offsets,
line labels and overlap rules. A shared excerpt helper searches for CR/LF/tab, copies printable
runs efficiently and replaces only controls that need normalization. Regex excerpts avoid
substring-plus-replacement allocations.

Reader limits, regex timeout/input limits, text encoding fallback, binary handling, pause and
cancellation remain in use. This pass also preserves the separately tracked search correctness
follow-ups for spilled Boolean-hit ordering and CR-only line labels.

## 3. Search-hit storage and retained memory

Source: [SearchHitArchive.cs](../SearchHitArchive.cs).

Previously each hit created a fresh UTF-8 JSON byte array and made two buffered stream writes.
The archive now reuses a Utf8JsonWriter and batches complete newline-delimited JSON records in
a 64 KiB buffer. The stream itself uses no second write buffer. Completion flushes the short tail,
then releases the managed writer/buffer while keeping delete-on-close storage available to readers.

Every hit is retained. JSON escaping, Unicode, highlights, repeated reads, large records, appending
after completion, cancellation and deletion on disposal have dedicated checks. A cancelled or
rejected search still discards its owned archive. Retaining completed write buffers would have
increased memory for searches with many matching files, so releasing them is part of the change.

The archive-only writing workload primarily improves allocation; its timing change is modest.
The record-reading implementation remains the same.

## 4. Large-folder metadata sorting

Source: [ManagedDetailsListView.cs](../ManagedDetailsListView.cs).

The old comparator looked up both full paths in a dictionary for every tied comparison.
Now a rank array resolves each row's prior position once. The index is built on the first actual
tie between distinct rows. Array.Sort's self-comparisons return immediately, allowing unique-key
sorts to avoid the dictionary and rank array.

Folder placement, grouping, case-insensitive path identity, first-occurrence ranks, Name/Type
culture rules, and ordinal/new-row fallback are retained. The nine large order checksums and
tests for added, removed, repeated and differently cased previous paths cover these rules.

For a 50,000-row tied sort the rank array adds approximately 0.20 MB to transient allocation.
For unique keys, laziness saves approximately 4.07 MB versus the former unconditional dictionary.
The measurements show the clearest timing gain in datasets with ties; they do not establish a
uniform speedup for every column or data distribution.

## 5. Copy preparation with many destinations

Source: [FastFileOperation.cs](../MultiExplorer.OperationHost/FastFileOperation.cs).

Eligibility checked whether every source/destination path was in a destination array by scanning
the whole array repeatedly. Requests that distribute files into many folders could do quadratic
string-comparison work before transfer began. A case-insensitive destination set supplies that
membership check while the original destination enumeration order and validation remain in use.

| Separate destinations | Before | After |
| ---: | ---: | ---: |
| 1 | 0.65 ms | 0.59 ms |
| 500 | 35.38 ms | 27.47 ms |
| 2,000 | 200.07 ms | 102.82 ms |
| 5,000 | 968.78 ms | 253.99 ms |

These measurements isolate eligibility, using actual local directory ancestors and supplied
volume features. They exclude preflight scanning and payload transfer. Native multi-destination
tests separately verify eligibility and all 40 copied payloads, including mixed path casing.

The current transfer-worker limits, large-file gates, staging, compression preservation,
conflict handling and pause/cancel logic are retained. This change reduces preparation time;
it does not establish a change in disk-copy throughput.

## Reviewed areas retained for follow-up

- Directory snapshots: the 16-entry warm-cache workload costs about 5 microseconds per lookup.
  Trimming allocates and takes locks, but changing its lifecycle would need separate bounded-memory
  and invalidation work. Keep the existing coalescing, age, watcher and item-count safeguards.
- File/folder comparison: enumeration metadata and equal-block binary skipping are already present.
  Checksums also protect operations from concurrent changes; reducing checksum work requires
  equivalent validation.
- Startup: native browser startup is serialized because panes share Shell state. Capture a fully
  exited process with separate first-paint, file-list and both-pane-ready milestones before
  changing that ordering.
- File transfers: changing worker counts requires sustained tests on the actual storage. Local
  warm-cache timings do not establish HDD, removable-drive, disconnected-share or network behavior.
- Office/archive work: private Office-engine reuse, bounded document caching and native archive
  writing are already present. Measure representative cold/warm documents and archives before
  changing their concurrency or caching.

## Validation and delivery status

All **168 component cases passed**, including **40 new cases**. They cover search semantics,
encodings, dense storage, Unicode/escaping, highlights, binary thresholds, 32 KiB boundary matches
up to 8,000-character terms, pause/cancel, drive probing/remapping, missing files, folder handling,
culture-aware sorting, Sync scan/binary-comparison controls and native copy behavior.

The component harness links the repository's actual test source files against the compiled Debug
application and standard helper assemblies. Its application/helper hashes match those inputs.
The normal application-output build and repository test-project run still need completing after
the running executable exits. No installer was built.

Application component SHA-256:

```text
1D5D581842B94F09496BF909265441E7A14C71820904C8A495C10125499875CB
```

The 1.8.114 startup/compression fixes are retained. The withdrawn damaged-CD experiment remains
reverted. Source version, Help footer, release notes and the decision log identify 1.8.115.

The workspace AGENTS.md requires the standard Debug output and asks the user to close a locking
application. The open process was PID 20904 at the final check. A user-close request is pending.

## Reproduction records

```text
C:\Users\piscda\AppData\Local\Temp\MultiExplorer.DeepPerformance.2ef53462202646f19e7122a3086e9419
```

Core source/harness and baseline binaries are retained there. The main evidence files are
baseline-confirmed.json, candidate-verified.json, comparison-verified.json,
copy-eligibility-baseline.json, copy-eligibility-candidate.json,
memory-baseline.json, memory-candidate.json and
test-results/compiled-component-tests-verified.trx. The before directory contains source backups.
Earlier exploratory samples are retained with different names; the tables above use the
confirmed baseline and verified candidate.

For a future Debug delivery, finish the standard Debug build after the app exits, run the
repository's relevant tests against those binaries, and verify their versions/hashes. The
subsequent explicit MSI request was fulfilled with the separately verified Release package.
