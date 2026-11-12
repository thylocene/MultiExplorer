# Performance update: bounded search and less redundant UI work

**Date:** 2 November 2026  
**Debug version:** 1.8.89  
**Latest MSI:** 1.8.88

This follow-up implements opportunities 1–3 from the latest performance discussion. The earlier
[performance review](PERFORMANCE_REVIEW_2026-11-02.md) describes separate improvements shipped in
1.8.83.

## Changes

1. `FileSearchService` uses up to two readers for local Boolean/literal content searches, limited by
   processor availability. The 256-candidate channel bounds queued work. Regex and searches
   containing an ordinary/extended UNC or mapped network location remain serial. Shared statistics
   stay locked, and each file owns its hit storage. Pause, cancellation, encoding fallbacks and
   regex limits are preserved.
2. Local Shell selection snapshots refresh on input/navigation, with a ten-second fallback after
   completion. Generation tracking retains one follow-up when input arrives during a query. The
   fallback never enables idle network queries. Preview/status polling reads cached snapshots.
3. `ThemeManager.ApplyTo` clears shared GDI resources once, traverses controls, then invalidates the
   root once. Native window ownership checks, popup styling and Shell exclusions remain in use.

## Verification

All 176 distinct focused cases passed: 97 search/date/network-idle/theme cases and 79
disabled-control/dialog/toolbar cases. A subsequent selection/toolbar run verifies the final
generation-based coalescing change. Checks cover equivalent serial/parallel results and statistics,
complete spilled-hit ownership, pause/cancellation, regex/encoding behavior, local versus network
reader policy, idle throttling, immediate and in-flight input requests, and root invalidation.
Dialog regressions cover Light/Dark rendering and the supported DPI scales. Network policy tests use
local fixtures and fake providers; no network share was used for test data.

The standard Debug build has no warnings or errors. The complete application suite was not rerun.
Previously documented browser-shutdown and filtered-view teardown concerns remain separate from
these changes.

## Warm local content-search measurement

The component harness searched 512 local files totaling 64 MiB, each with a known matching term.
Fixture creation was excluded. Both modes used the same Debug assembly, .NET 8.0.32 and 16 logical
processors. After one warm-up per mode, five measured runs alternated their ordering. Every run
returned 512 matching/searched files with no pending work.

| Readers | Median      | Range                | Mean allocated bytes |
| ------- | ----------- | -------------------- | -------------------- |
| One     | 1,377.86 ms | 1,210.04–1,501.39 ms | 121,180,987          |
| Two     | 708.31 ms   | 626.83–875.13 ms     | 121,186,059          |

Two readers reduced median elapsed time by about 49% on this warm local fixture. This is a component
result, not an application-wide speed claim. Cold caches, rotational disks, Release builds, network
throughput and first startup were not measured. No user-facing dialog-opening timing is claimed for
the theme change.

Raw measurements, harness source, test results and logs are retained here:

```text
C:\Users\piscda\AppData\Local\Temp\MultiExplorer-SpeedPass2-8284b9e77f734d73b4e60f7db3a7f8a5
```

## Testing build

```text
C:\Projects\MultiExplorer\bin\Debug\net8.0-windows10.0.18362.0\MultiExplorer.exe
```

Keep supporting DLLs and OperationHost beside the executable. No new installer is built for this
Debug testing update.
