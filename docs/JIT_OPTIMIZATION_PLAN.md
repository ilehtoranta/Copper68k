# MC68040 JIT optimization plan

## Programme 2 — short register loops

The first milestone compares the managed JIT with Unicorn on the same
register and RAM images. Preserve the RAM lead while closing the register
gap. [Measurements and reproduction steps](JIT_REGISTER_LOOPS.md) cover
short-loop admission, flag liveness, direct zero tests and register residency.

The [checked Dhrystone and CoreMark runs](JIT_WORKLOADS.md) exposed an
indexed-address decoding error and substantial variation in fallback
counts across fresh CoreMark processes. [SysInfo and ProTracker
replays](JIT_AMIGA_WORKLOADS.md) provide whole-machine controls.

The [fallback study](JIT_FALLBACK.md) keeps the shared CoreMark
list-reversal trace available during asynchronous compilation and admits
guarded translated Fast RAM loops in SysInfo Speed with both caches on.

The [integer study](JIT_INTEGER.md) recovers the 040 CoreMark regression,
compiles more register forms and fixes large IL traces. Shared Dhrystone
reaches parity with Unicorn on the test host. Shared CoreMark reaches
60% of Unicorn's throughput.

The [trace transition study](JIT_TRANSITIONS.md) measures warm dispatch
and promotion costs separately from compiler startup. Faster register,
call and direct RAM paths brought shared CoreMark to 1.047× Unicorn's
throughput in 128 pairs. All four series favored Copper68k on this host.

Next, profile cold worker latency and reduce the cost of large emitted
methods. Test long division and full-format addressing on 040 Dhrystone.
Measure trace entry, slice lengths and interrupt exits in ProTracker.
Evaluate additional branch conditions and DBRA separately,
including exact exits and interrupt delivery. Keep any future arithmetic
loop folding separate in throughput reports.

## Programme 1

The starting revision is `b7654b73728a546fd251dbc80f6cc971d8bd1fab` on
`main`. Optimize the managed V2 compiler on the dedicated
`codex/jit-performance` branch. Use the same binaries and guest workloads
when investigating a throughput change.

| Area | Evidence and scope |
| --- | --- |
| Baseline and profiling | Measure the cached and uncached MC68040 paths, including cold roots, fallback and code writes. Verify PC, last opcode, Dn, An, SR, stack banks, elapsed guest cycles and the full backing RAM image against the MC68040 JIT-timing interpreter. Inspect native code and attribute managed samples by thread. |
| Registers and flags | V2 already computes load and dirty masks and keeps live Dn and An in CLR locals. Helper and fault edges materialize state. Measure their contribution before changing the writeback policy. Target common condition evaluation using the existing deferred NZVC representation, where X is independently maintained. |
| Dispatch | V2 already chains successor traces with generation and cycle checks. The hot register and RAM loops execute in single delegates. Measure short-budget and fallback dispatch separately before revising trace indexing or chaining. |
| RAM and effective addresses | Reuse the direct-RAM and bound-memory paths. Test immutable map setup costs, indexed access and longword loads and stores. Preserve scalar transfers for faults, alignment mismatches and observable writes. |
| Loops | Exercise the existing Fast RAM loop tier with a loop that actually retires bound laps. Measure a separate uncached conditional graph and BSR/RTS path. The historical CopperScreen SysInfo capture remains the consumer reference. |
| Translation and cache | Separate cold first encounters from stable warm traces. Record compile counters and invalidations. Use the cold root walk and repeated host code patches to identify where compilation and cache management need further work. |
| External engines | Rerun the shared register and RAM images on Musashi and Unicorn. Keep system-level WinUAE and ARM Emu68 timings separate from Windows x64 flat-memory results. |

Use the [baseline protocol](JIT_PERFORMANCE_BASELINE.md) and
[measured results](JIT_OPTIMIZATION_RESULTS.md) to decide which changes to
retain. The provisional targets are 1.5× geometric-mean warm throughput and
2× on selected hot loops, with zero observed architectural regressions and no
new allocations on previously allocation-free workloads.

For code changes, run discriminating Release regressions, benchmark
interpreter parity and native code inspection, then the full CPU suite and
accepted synthetic-report validator. Preserve the existing package API and
the .NET 10 and .NET 11 builds. Keep platform-specific code generation deferred
until comparable measurements establish a ceiling in the managed compiler.

The starting implementation and consumer evidence are described in the
[Fast RAM JIT record](COPPER68K_040_FAST_RAM_JIT_2026-11-21.md). The repo’s
existing external benchmark images and engine adapters are described in the
[MC68040 comparison](../benchmarks/comparison/README.md).
