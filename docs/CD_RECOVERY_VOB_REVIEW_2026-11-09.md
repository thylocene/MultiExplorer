# Archived VOB recovery investigation — 9 November 2026

**Withdrawn in Debug 1.8.118:** the user rejected the corrupt-CD recovery experiment.
The feature and its reopen changes have been removed. The material below records
historical investigation and test results, not functionality in the current app.
Do not reintroduce this feature without a new explicit user request.

The user reported that an individual VOB played directly from the optical disc in VLC, but
the recovered copy did not. The disc is on another computer and was unavailable for inspection.
The withdrawn 1.8.113 recovery implementation was inspected from its preserved source backup.
The initial investigation used application/MSI 1.8.115 and changed no product code.
The follow-up below records the revised recovery option integrated into Debug 1.8.116.
The later real-disc timeout follow-up is Debug 1.8.117. The latest installer remains 1.8.115.

## Confirmed problems in the withdrawn copier

A timeout could cause the entire 256 KiB request to be left as zeros. That request could include
readable bytes around a small problem area. Repeated failed blocks also triggered growing skips
over untested regions. After 15 seconds of damaged-read time, the code recorded the entire
remaining file as a gap without attempting it. Failure to open or reopen the source could
likewise leave all or the rest of the staged output as zeros.

Because the destination was extended to the source length in advance, those cases could still
produce an output file of the expected size. The implementation could promote that staged file
and finish with a warning even when all its bytes were zeros.

These are verified code behaviors, not a confirmed diagnosis of the user's particular disc.
No matching saved recovery report was found in the inspected application locations.

## Controlled test

A 720 × 480, 25 fps YUV source with 75 generated frames was encoded by the locally installed
VLC 3.0.20 into a 7,623,894-byte MPEG-2 program stream named healthy.vob. It is a synthetic
standalone-video fixture, not an authored DVD with navigation files.

A separate .NET 8.0.33 diagnostic links the original OpticalRecoveryFile.cs unchanged, with
injected readers. A second, experimental copy routine demonstrates smaller-read fallback and
an incomplete output status. It is a diagnostic prototype, not the replacement product feature.

The readers simulate:

- A large read timing out when it spans one location, while sector-sized reads remain readable.
- One permanently unreadable 2,048-byte sector.
- A sector that keeps timing out.
- Five initial reads that each take 3.05 seconds and fail; later bytes would be readable.

VLC's executable decoded the resulting files through its software avcodec path into raw I420
frames. All helper processes were hidden and used independent configuration. Playback evidence
uses the executable, not the initial ctypes embedding attempt, which failed in native code.
No personal files, optical drive or network share was used for the fixture.

## Results

| Case | Old copier | Diagnostic prototype |
| --- | --- | --- |
| Large request times out; small reads succeed | Zeroed the first 262,144 bytes | Recovered the whole file byte for byte |
| One permanent bad sector | Zeroed 2,048 bytes | Zeroed 2,048 bytes; all other bytes unchanged |
| A sector continues timing out | Produced a finished-looking file with a zero-filled block | Kept .partial output and reported an unresolved timeout |
| Five slow initial failures | Produced a 38,119,470-byte file containing only zeros; no later reads | This test exercises the old global-limit behavior |

The intact control decoded to 73 frames through this VLC transcode path. The exact-byte
prototype copy also decoded to 73 frames, with the same decoded-video SHA-256. The old
first-block-zeroed copy still decoded 72 frames in this fixture. Thus a leading zero-filled
block does not inevitably prevent VLC playback; the all-zero budget-limit result decoded
zero frames.

The bad-sector copies both decoded 73 frames but their pixels differed from the intact
control. Frame count alone does not establish successful recovery or unchanged video quality.

Control and exact-byte prototype decoded-video SHA-256:

```text
E38B0C03D65E3DBA5065D2819C502BB23C3125C920D5F7FE8591E9B66804179E
```

Original test VOB SHA-256:

```text
046639ED3FF8596149D47A1949C611F8E59C8ECCD654321174A84321CE3166C7
```

## Requirements for a replacement recovery option

1. Preserve every byte successfully read, including readable video headers and readable data
   after a damaged region. Use normal bulk reads on healthy ranges.
2. On an error, isolate the affected logical sectors using smaller requests. In particular,
   reconsider a timed-out bulk request rather than assuming its whole range is unreadable.
   The prototype proves byte preservation, but its fallback scheduling still needs tuning for
   real drives to avoid repeated slow requests.
3. Distinguish sector read errors, timeouts and untested regions in a persistent range map.
   Record zero-filled sectors separately from unresolved or unattempted regions.
4. When a time/work limit is reached, report an incomplete recovery and retain an explicitly
   partial result. Do not promote an untested zero-filled remainder as a finished recovery.
5. Keep the UI responsive and cancellation available through isolated optical I/O. A deadline
   controls how long the application waits; it cannot make an optical drive recover data faster
   or guarantee immediate cancellation of firmware retries.
6. Preserve existing destinations through staging. Provide explicit gap/incomplete warnings.
7. Test recovered bytes outside known fault ranges and video decoding, including early faults,
   late readable regions, short reads, stalls, cancellation and replacement safety.

This testing supports a revised algorithm without requiring the user's exact VOB.
Real optical-drive timing, cancellation and resulting playback still require a test on the
other computer. Playability cannot be guaranteed when essential source data is genuinely
unrecoverable.

## Debug 1.8.116 follow-up

Following the user's request for a Debug build, the revised algorithm is integrated into the
application and copy helper. Enable Settings > Performance > Recover damaged CD/DVD files.
It starts disabled, uses a fresh persisted setting, and works independently of fast copying.
The withdrawn option cannot silently enable it. The helper queue uses a new version to isolate
requests from older running helpers.

Healthy data uses bulk reads. A failed bulk read, including a timeout, is refined into
2,048-byte sector reads. Only sectors that fail twice with media errors are zero filled.
An unresolved timeout, 20 seconds spent on damaged reads, or 64 consecutive failed sectors
leaves an explicitly named partial file and a report instead of replacing the destination.
Existing destinations remain intact on incomplete recovery. Reports distinguish failed
sectors, completed files, partial paths, unresolved offsets and untested remaining data.
Pause time is excluded from the damage budget.

The actual integrated copier recovered the generated VOB byte for byte under the simulated
bulk timeout. VLC decoded that product-generated copy into the same 73 frames and the same
decoded-video SHA-256 as the intact control above. This validates data preservation for this
controlled case; it does not establish that a physically damaged VOB can always be recovered.

All 281 selected regression cases passed, covering optical recovery, normal/NTFS-compressed
copies, startup, settings and the preceding performance improvements. Settings controls passed
the light/dark layout checks at 100%, 150%, 200% and 250% scaling. All 90 final focused cases
passed against the rebuilt application and its updated help page. One artifact-producing
case was rerun in a fresh temporary directory after the original run correctly refused
to overwrite an earlier test output. Physical-drive retries,
cancellation and VLC playback remain to be tested on the user's other computer.

The standard Debug output contains both application and helper version 1.8.116. No installer
was created for this follow-up. Integration validation records are under:

```text
C:\Users\piscda\AppData\Local\Temp\MultiExplorer.OpticalV2.8e561aa87e3e4c8eaddfeb889d514ee5
```

## Real-disc reopen timeout follow-up — Debug 1.8.117

The user's 1.8.116 log stopped at byte 8,650,752: a data read timed out and the
subsequent reopen also timed out. The user clarified that the original VOB plays
only about 30 seconds from the disc and asked to focus on MultiExplorer rather
than the player's capabilities. Player behaviour does not establish the
readability of later ranges. The logged failure identifies a definite copier
behaviour: the first failed reopen ended recovery even when damage time remained.

Debug 1.8.117 now allows up to three reopen attempts with 0.5, 1 and 1.5 second
settling delays. Delays and reopen I/O share the existing damaged-read budget;
the remaining time cancels a stalled reopen. Pause time is excluded and user
cancellation propagates. The session still refuses to accumulate child readers
if an earlier reader has not exited. Successful reopening continues at the
unchanged byte offset. Opening timeouts have a separate exception/message from
data-read timeouts, including reader-startup timeouts.

The 35 focused recovery cases passed, including an error beginning at the exact
reported offset, two failed reopen attempts followed by a successful reopen,
temporary reader unavailability and media errors, persistent reopen failure,
deadline expiry, cancellation during the delay and open, and pause accounting.
Resumed data matched the complete expected byte sequence. Live IPC tests checked
both opening/read timeout classification and successful reuse of the session with
a fresh actual reader after the timed-out fixture process was stopped.

The final standard Debug 1.8.117 build passed all 295 selected regression cases,
including those 35 recovery cases, normal and compressed copies, preflight,
operation handling, settings, startup, help and the earlier performance work.
Application/helper hashes match the tested files. Loose and embedded help both
match the updated source. The build reported no warnings or errors.

This fix does not classify unresolved timeouts as confirmed corrupt sectors or
skip untested ranges. If the bounded retries fail, it still preserves the
existing destination and retains an explicitly partial output with a report.
The changed behaviour requires testing against the user's physical drive.

Validation records:

```text
C:\Users\piscda\AppData\Local\Temp\MultiExplorer.OpticalReopen.4b738be4bf234a918c2be6ff76f7d0cb
```

## Reproduction records

```text
C:\Users\piscda\AppData\Local\Temp\MultiExplorer.VobRecoveryReview.70dd4b63e84a483593a373bad7bb10bd
```

The main evidence is recovery-results.json, vlc-playback-results.json and verification.json.
The probe directory contains the diagnostic and its link to the unchanged withdrawn source.
Decode-Fixtures.ps1 runs the VLC executable checks. The generated source and outputs are local
fixtures and can be discarded after reviewing the investigation.
