# MC68040 JIT programme 2 — integer workloads and qualification

The [follow-up study](JIT_FALLBACK.md) uses this guarded build as the
baseline for the CoreMark and SysInfo fallback changes.

On 12 December 2026 Copper68k retained its register and RAM leads on the
two short loops. Unicorn led every valid Dhrystone and CoreMark comparison.
The largest actionable finding was a decoder error in the original MC68040
Dhrystone build. The checked workload exposed a wrong result that would
have passed a PC-only completion check.

## Compared builds and method

The baseline is merge `892c6cd`. The candidate includes register-loop fusion
and the indexed-address guard in `41ec6cb`. Both ran the same .NET 11 Release
benchmark assembly. See [binaries and environment](../benchmarks/portable/results/run.json)
and [build, measurement and validation instructions](../benchmarks/portable/README.md).

The host was a Ryzen 5 5600X on Windows 11 with concurrent jobs, including
qualification tests. Times are medians of individual executions in seconds.
Each relative throughput is the median of the reference engine's time divided
by candidate time within a trial. Ratios above 1 favor Copper68k's candidate.
Trials within a series share warm engines. Treat these as observations on
one loaded machine, especially where fallback counts vary across restarts.

## Checked integer programs

All engines emulate an MC68040. The first two images were compiled with
`-m68000` so all four engines could execute the very same code. Three fresh
process sets ran eight trials each. Two supplementary `-m68040` images each
ran nine trials, excluding the engines that failed validation.

| Workload and compiler target | Instructions | Interpreter s | Baseline JIT s | Candidate JIT s | Unicorn s | vs baseline | vs Unicorn |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Dhrystone 68000 | 12,001,065 | 2.296 | 0.741 | 0.733 | 0.359 | 1.014× | 0.494× |
| CoreMark 68000 | 11,630,005 | 2.214 | 1.116 | 0.785 | 0.131 | 1.742× | 0.207× |
| Dhrystone 68040 | 10,951,061 | 2.123 | invalid | 0.843 | 0.323 | — | 0.382× |
| CoreMark 68040 | 12,143,202 | 2.232 | 0.917 | 0.899 | exception | 1.039× | — |

Dhrystone runs 25,000 iterations. CoreMark runs both seed sets with 16
iterations each on the shared image and 20 each on the 040 image. The
instruction counts are from the single-stepped Copper68k interpreter.
The two compiler targets use different instruction streams. Only compare
engines on the same row. These timings describe the guest runs and do
not establish official benchmark scores.

The [first](../benchmarks/portable/results/portable-1.csv),
[second](../benchmarks/portable/results/portable-2.csv) and
[third](../benchmarks/portable/results/portable-3.csv) series, plus the
[040 Dhrystone](../benchmarks/portable/results/040-dhrystone.csv) and
[040 CoreMark](../benchmarks/portable/results/040-coremark.csv) series,
contain 246 timed samples. Every accepted row passed the workload checks
and matched the return PC, stack and full result block. All Copper68k
rows also matched the interpreter's execution count, cycles, register
digest and 1 MiB RAM hash.

## Why two cells have no timings

Both `892c6cd` and the pre-guard candidate `d6da194` reported `Int_Glob = 12`
instead of 5 on 040 Dhrystone. At the interpreter's exact budget they had
already reached the stop loop. PC and SP were correct, but the last opcode
was `$60FE` instead of RTS. At `$157E` the JIT decoded
`2392 0920 0FB4` as a four-byte MOVE. It then treated the displacement as
an opcode, consuming the next `7005` (MOVEQ #5,D0) as an extension.

The [decoder](../Copper68k/M68kDecodedInstruction.cs) now leaves MC68040
address-register and PC-relative full-format indexing to the interpreter.
Bit 8 distinguishes the full extension from the brief form in the
[Motorola programmer's reference manual](https://www.nxp.com/docs/en/reference-manual/M68000PRM.pdf#page=63).
The 68000 and brief 040 forms remain eligible. All four
[regression cases](../Copper68k.Tests/M68040UncachedJitTests.cs)
failed on the previous build and passed with the guard. The original 040
binary now completes with correct results.

Unicorn 2.1.4 returned `UC_ERR_EXCEPTION` at `$179A` on 040 CoreMark,
on the long multiply `4C3C 0402 CCCC CCCD`. The result marker was still
zero. The shared CoreMark image passed both seed sets in Unicorn.

## What to profile next

Dhrystone's shared-image median paired ratios against the baseline were
1.033×, 1.004× and 1.011×. Both JITs fell back on 2.50% of instructions.
CoreMark's corresponding ratios were 1.988×, 1.030× and 1.941×. Individual
pairs ranged from 0.463× to 3.488×. The candidate had 1.53–9.81% fallback,
and installed additional traces during 17 of 24 passes. This makes the
pooled 1.742× a poor prediction for another process.

Four additional [CoreMark controls](../benchmarks/portable/results/controls/)
tested process order with twelve trials each. These 144 samples are
separate from the table. The first JIT slot always ran the guarded build.
With that same DLL in both slots the median second/first time ratios were
1.069× and 1.060×. With the old baseline in the second slot they were
0.953× and 0.983×. Both slots had a median 1,123,892 fallback instructions
in all four controls. There is no reliable general CoreMark speedup here.

The [untimed fallback profiles](../benchmarks/portable/results/profiles.json)
each reproduced the reference state. Two CoreMark profiles reached the
16-pass warmup cap and continued compiling. They locate hot instructions
but cannot assign a stable share of wall time to them.

* In one high-fallback shared CoreMark run, five PCs at `$164C–$1654`
  accounted for 899,232 of 1,129,203 fallback instructions. This is the
  list-reversal loop in `core_bench_list`. It loads and rewrites a link
  through A2 before testing D1. Investigate trace admission and entry
  into this memory loop across fresh processes. Its pointer writes require
  bus, fault and invalidation checks.
* In 040 CoreMark, `TST.L A0`, two `BFEXTU` sites and a signed long
  multiply dominate the sampled fallback list. Test each independently
  for legal forms, flags and precise exits before extending compilation.
* On 040 Dhrystone the next candidates include `EXTB.L D0` at `$1210` and
  signed division at `$1236`. Preserve the full-index guard until the
  emitter supports the complete addressing semantics.

## Short-loop controls

The [nine paired trials](../benchmarks/portable/results/loops.csv) used
60,000,005 guest instructions per sample. All 54 final states matched.
The guarded JIT exceeded Unicorn on both images in every trial.

| Image | Baseline MIPS | Candidate MIPS | Unicorn MIPS | vs baseline | vs Unicorn |
| --- | ---: | ---: | ---: | ---: | ---: |
| Register | 249.2 | 2,798.0 | 781.9 | 11.315× | 3.540× |
| RAM | 126.8 | 128.7 | 31.6 | 1.009× | 4.034× |

The [register-loop study](JIT_REGISTER_LOOPS.md) explains the optimized
path. The [Amiga replays](JIT_AMIGA_WORKLOADS.md) cover SysInfo and
ProTracker with real guest media and chipset emulation.

## Synthetic qualification

The [Release qualification record](../benchmarks/portable/results/qualification.json)
uses the same guarded net11.0 core binary as the timed comparisons. The
repository's [approved coverage](COPPER68K_QUALIFICATION_SCOPE.json) gate
passed with 86,663,530 deterministic logical cases in 783 batches. The
deep run added 320,000 cases across 32 reports. Each of the eight models
ran 10,000 samples in each of four groups (move, arithmetic, logical
and control) using seed 68020. All seeded cases passed with zero
mismatches, unsupported cases or untested cases.

The combined synthetic and deep filter passed 855 tests with no skips.
The complementary filter passed 6,551 tests with 108 skips, including
opt-in discovery and external reference tests. No tests failed. These
are separate xUnit counts. The logical case counts describe how much
work the tests performed. The scope's deferred items remain open, and
the semantic checks do not certify physical CPU timing.

To reproduce the validation, run the following from the repository root.
The measured run used isolated Release output directories, six logical
processors for the synthetic suite and three for the other tests. It ran
the same filters against the built test DLL and checked the fresh reports
with the script's `-Deep -ValidateReportsOnly` mode.

```powershell
dotnet build Copper68k -c Release
dotnet test Copper68k.Tests -c Release --filter "Suite!=Synthetic&Suite!=SyntheticDeep"
./scripts/test-copper68k-synthetic.ps1 -Deep -Seed 68020 -Samples 10000
```
