# Mixed-copy performance — 24 November 2026

**Safety follow-up:** Debug 1.8.165 protects mixed-operation Shell replacements
with private staging and gives Shell prompts the progress-window owner. Both
review reproductions and the replacement/owner regression checks pass; see
`release-validation/1.8.165-copy-safety-debug.json`. The measurements below describe
1.8.164 and do not establish throughput for the safety update.

Debug 1.8.164 keeps eligible ordinary files on the fast pipeline when a batch
also contains special files or subtrees. It also reserves large-file capacity
before dequeueing, leaving workers available for small files. Local/network
worker limits, the 32 MiB large-file threshold and buffered native I/O are retained.

## Measurements

The same checked-in `CopyRoutingBenchmarks` harness loads the saved Debug 1.8.162
operation helper and the delivered Debug 1.8.164 helper in one test process, in
separate assembly load contexts. The saved helper contains the copy implementation
retained by release 1.8.163. Both run under .NET 8.0.34 with 16 logical processors.

Every workload has one warm-up per engine and three measured rounds with
alternating engine order. Sources and fresh destinations are in unique local
system-temporary folders on the same volume. Every copied payload is SHA-256
verified and every modification time checked after timing. Results include
preflight, eligibility, copying, metadata completion and normal progress writes.
Fixture creation, verification and cleanup are excluded.

| Workload | Before median | After median | Observation |
| --- | ---: | ---: | --- |
| 1,024 ordinary 8 KiB files | 600.483 ms | 601.264 ms | Similar; no gain claimed |
| Same file mix, one source file NTFS-compressed | 7,291.896 ms | 634.644 ms | 11.5 times faster; 91.3% less elapsed time |
| Twenty 33 MiB files created ahead of 1,024 small files | 793.549 ms | 734.712 ms | 7.4% less elapsed time |

The compressed-file workload previously selected whole-batch Shell copying. The
updated helper uses native copying for its ordinary neighbours and Shell copying
for the compressed file. The small-file control already used fast copying in
both versions. The large-first case exercises the revised scheduling under the
same limits; it does not establish the gain for every file order or mix.

These are synthetic warm-cache results, with normal applications and security
software running. There is no explicit durability flush. They do not measure
cold-cache or sustained physical SSD throughput, network copying, other storage,
or the user's real backup. Three samples do not establish a universal percentage.
All 24 copies, including warm-ups, passed full payload and timestamp verification.

Raw final-binary samples are in
`benchmarks/copy-routing-2026-11-24/results.json`; warm-up output is retained in the
task's `copy-benchmark-verified.trx` record. An earlier candidate run measured a
17.5-times improvement in the compressed-file case, 10.7% less time in the
large-first case and 4.2% more time in the ordinary small-file control. Those
samples are retained as `results-initial.json`. The variation reinforces the
limited scope of three-sample, warm-cache measurements; ordinary small files
have no established speedup. The checked-in harness can be enabled with
`MULTIEXPLORER_COPY_ROUTING_BENCHMARK=1`, a saved helper under the local temporary
directory in `MULTIEXPLORER_COPY_BASELINE_ASSEMBLY`, and a unique local temporary
report directory in `MULTIEXPLORER_COPY_BENCHMARK_REPORT`.

## Retained behaviour

- Preflight and conflict review finish before writing. Replace, Skip, per-file
  review and Keep both keep their destinations and reserved names, including
  independently chosen descendants inside a compressed subtree.
- Live traversal still checks ordinary items. A newly special ordinary item
  fails without retrying the already partially written operation through Shell.
- File timestamps, attributes, supported file streams, destination compression
  and protected native replacements retain their existing rules. Parent directory
  metadata is finalized after both native and Shell children complete.
- Wholly special selections, unsupported roots/volumes, incomplete scans and
  directory alternate streams retain the existing whole-Shell policy. The work
  does not change Windows' directory-stream copying behaviour.
- Bounded Shell batches have their own STA and private progress state. Only the
  combined operation is persisted. Linked cancellation stops every lane, and
  all tasks are observed before returning. Mixed bytes are labelled estimated.
- Mixed copies do not add an Undo entry for only their Shell portion. Disabling
  fast copying retains the existing whole-operation Windows path and its history.
- Operation JSON records native-file/Shell-item counts and preparation, transfer
  and finalization-tail timings. Transfer time includes live traversal and
  metadata work overlapping payload copying; it is not isolated disk throughput.

## Final validation

All 204 selected regression checks pass, with no failures or skips. These cover
mixed native/Shell copies, multiple bounded Shell batches, actual helper-process
routing and persisted diagnostics, combined monotonic progress, compressed
subtrees and destinations, live changes, file streams, one conflict review across
multiple destinations, Replace/Skip/Keep both, nested replacement policy,
linked cancellation, error propagation, protected replacements and folder
finalization. The separate final benchmark passes all 24 verified copies.

The standard Debug build completes without reported warnings or errors. The
tested application/helper hashes match the delivered standard output; compact
evidence is in `release-validation/1.8.164-copy-debug.json`. Test and benchmark
payloads were generated in unique local temporary folders. No network integration
test, filesystem/antivirus setting change or native Explorer browser launch was
performed. User acceptance with representative real files remains the next step.

The standard Debug application is the test delivery. No installer was built;
the existing 1.8.163 MSI remains the release package.
