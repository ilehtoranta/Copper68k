# Doom JIT comparison, 17 December 2026

**Warm DEMO3 throughput increased from 132.4 to 183.2 fps.** QEMU reached 185.1 fps. The new JIT took 0.12 s longer than QEMU on the median third playback. That 1.1% difference is smaller than the variation between processes. Fresh DEMO3 still took 6.49 s longer than QEMU.

## Results on two physical cores

| Workload | Previous JIT | New JIT | Speedup | Time saved | QEMU |
| --- | ---: | ---: | ---: | ---: | ---: |
| DEMO1 first 35 ticks | 2.591 s | 2.220 s | 1.17× | 14.3% | 141.8 ms |
| DEMO1 warm 35 ticks | 310.7 ms | 252.5 ms | 1.23× | 18.7% | 140.1 ms |
| DEMO3 first playback | 21.630 s | 18.067 s | 1.20× | 16.5% | 11.574 s |
| DEMO3 second | 15.738 s | 11.975 s | 1.31× | 23.9% | 11.441 s |
| DEMO3 third | 16.119 s | 11.651 s | 1.38× | 27.7% | 11.529 s |

[All recorded passes](doom-jit-round3.csv) include both accepted and rejected runs. Speedup is previous time divided by new time. DEMO1 used one eight-pass process per engine and reports the median of zero-based passes 3–7 for warm performance. DEMO3 includes level loading and 2,134 ticks. The table shows the median for each playback across three independent processes per engine. The third playback in even the slowest accepted new-JIT process beat the fastest previous JIT third playback. The warm ranges overlap between the new JIT and QEMU.

| Full DEMO3, seconds | First | Second | Third |
| --- | ---: | ---: | ---: |
| Previous JIT 1 | 21.630 | 16.153 | 16.119 |
| Previous JIT 2 | 21.428 | 15.472 | 15.549 |
| Previous JIT 3 | 23.383 | 15.738 | 16.663 |
| New JIT 1 | 18.067 | 11.975 | 11.560 |
| New JIT 2 | 16.974 | 11.644 | 11.651 |
| New JIT 3 | 18.633 | 13.242 | 12.519 |
| QEMU 1 | 11.454 | 11.630 | 11.803 |
| QEMU 2 | 11.748 | 11.410 | 11.529 |
| QEMU 3 | 11.574 | 11.441 | 11.516 |

## Changes measured together

The [previous JIT](doom-jit-round2.md) is the local working tree before this round, based on `764007a9`. The [profile](doom-round2-profile.md) motivated four changes to the 68040 JIT.

1. Direct RAM access recognizes a prefix of complete linear zero-wait banks backed by one array. True mirrors retain their wrapping mask. This brings Doom’s stack into range for direct MOVEM, call and frame operations. The page and physical mapping checks remain in place.
2. Generated register runs can fold a proven MOVEQ count into a long arithmetic or logical right shift, as in the span renderer. A complete run can skip overwritten flags. Partial runs continue to read the actual count register.
3. Direct cached trace handoffs on stable maps reuse the validated delegate and skip repeated batch entry checks. The loop checks execution budgets, stop state, PC and MMU generation before taking that path. Dynamic maps retain fetch checks.
4. For register-only ADDX.L and SUBX.L chains, intermediate limbs propagate extend and cumulative zero. Only the last limb computes all condition codes. The scalar path remains available for an interior entry or a budget cutoff.

The timings measure the combination. They cannot isolate the speedup of an individual change. Third-playback fallback remained small, with medians of 875,982 and 860,480 instructions out of 2,222,798,848 before and after the changes.

## Contention and validation

The Release CPU suite passed 7,549 tests with 109 skipped and no failures. All 192 focused CPU tests and 14 benchmark harness tests passed.

The [application harness](../README.md#detecting-contention-on-the-benchmark-cores) now records logical CPU peaks, work outside the benchmark on the selected CPUs, SMT sibling load and the largest off-CPU fraction in long passes. The old whole-host limits still apply. The selected affinity changed from `0x500` after four rejected baseline processes to `0x44` (logical CPUs 2 and 6 on separate cores, siblings 3 and 7). All accepted measurements used `0x44`. Do not compare these absolute times directly with the published sibling-thread layout.

* Twelve processes passed, giving 51 accepted playbacks. Fifteen processes failed the final load rules. Nine of those would have passed the previous whole-host checks. For example, the new JIT’s 14.59 s third playback at 14:39 Helsinki time had a peak sibling load of 86.15% while host-wide CPU peaked at 34.44%.
* Six additional QEMU attempts used an initial estimate of one busy CPU for TCG. That misclassified QEMU’s own helper work. They are marked `initial estimate` and excluded. All accepted QEMU processes used Windows job accounting for the adapter and its child. The JIT used measured process CPU time throughout. Neither the thresholds nor the JIT accounting changed during the comparison.
* Each recorded pass matched its reference tick range and 64,000-byte final framebuffer SHA-256. JIT instruction totals matched the expected 35,196,928 for DEMO1 and 2,222,798,848 for DEMO3. These checks cover host throughput and final output. They do not establish hardware cycle accuracy.

Measurements used Windows x64 on a Ryzen 5 5600X, .NET 11 Release, `DOTNET_PROCESSOR_COUNT=2`, the pinned `-m68040` PureDOOM binaries and shareware IWAD, and QEMU 11.1.0 virt with single-vCPU TCG. The driver restored guest state between passes while retaining compiled code. Setup and output validation are outside the timer. QEMU includes the debugger continue-to-stop round trip. The CPU test process was paused during benchmark measurement. Engine processes ran sequentially, so the recorded spread includes changes in host conditions over time.

| Binary | SHA-256 |
| --- | --- |
| Previous Copper68k.dll | `e6efd4bfd79951915f90374f860bdbfc626a3262b3aa9911807cc552ea9e763b` |
| New Copper68k.dll | `0e5ceba77da6db0f9997ab154f613bb3cd64e8a3253bf027ca7971f566dd5d5f` |
| Shared Copper68k.Benchmarks.dll | `a446bbaf2eb053b933e1fb7fdc7d69e4361e7b20d71056385b9ae0376b97a38e` |
| QEMU | `c53520b74010e112abfdeb845ca6095df167747f38b08f0252b114af06b935c8` |
