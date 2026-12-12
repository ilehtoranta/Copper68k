# MC68040 JIT performance baseline

The [second programme](JIT_REGISTER_LOOPS.md) uses merge `892c6cd` as its
baseline. The [trace transition comparison](JIT_TRANSITIONS.md) uses
`b215fc8`, the qualified integer build, with the same benchmark DLL
on both sides. The protocol and numbers below describe the first programme.

| Item | Value |
| --- | --- |
| Baseline core | `b7654b73728a546fd251dbc80f6cc971d8bd1fab` |
| Candidate core | `98887732505beda30c4d9c377c585ae8a985d8b7` |
| Host | AMD Ryzen 5 5600X, Windows 11 Home x64 build 26300, Balanced power plan |
| Runtime | .NET 11.0.0 x64, SDK 11.0.100, Release |
| Process affinity and priority for headline results | `0xC00`, Above Normal |

The [initial baseline](../benchmarks/jit/results/baseline.csv) used the
first version of the study harness. The
[interim raw measurements](../benchmarks/jit/results/before-system-filter.csv)
and [run metadata](../benchmarks/jit/results/before-system-filter.csv.json)
cover the first three changes. The [headline measurements](../benchmarks/jit/results/paired.csv)
use the complete candidate. The [headline metadata](../benchmarks/jit/results/paired.csv.json)
records the two core digests and identical benchmark binary digest.
Other host workloads, including qualification tests, were active during the
comparisons. The [normal-priority run](../benchmarks/jit/results/contended.csv)
documents the larger variation under contention. The earlier
[controlled run](../benchmarks/jit/results/before-warmup-settling.csv)
records how pending compiler work affected the promoted-loop samples before
the warmup was extended.

## Workloads

| Workload | Guest behavior |
| --- | --- |
| Register | MOVEQ, register ADD and EOR inside a backward branch |
| Conditional | Counted SUBQ.L/BNE loop with periodic reset |
| Conditional uncached | Same instructions with uncached generation guards |
| Promoted loop | Uncached call/read/return and arithmetic loop, with bound-lap counters |
| Read | Repeated aligned longword load and accumulator update |
| Sequential | Postincrement load, arithmetic, postincrement store and DBRA |
| Random | Indexed data reads in a deterministic 1,024-address permutation |
| Effective address | Displacement and scaled-index address formation, then a longword load |
| MOVEM | Six-register longword store to private RAM followed by a six-register load |
| Call and return | Uncached short BSR/RTS loop with a private stack |
| Mixed | Load, rotate, add, compare, branch, XOR and store |
| Fallback | MOVEC CACR read alternating with a guest branch |
| Self-modifying | Alternating host writes to an uncached MOVEQ between 1,023-instruction slices |
| Cache misses | First traversal of 128 roots spaced 256 bytes apart |

Each timed invocation has an exact guest instruction budget. Warm runs restore
guest state and RAM before measurement while retaining generated code. The
study executes a warmup pass and polls compilation progress before resetting.
When compilation is pending, it gives background workers time to run
between warmup chunks. The self-modifying workload continues to exercise
invalidation and recompilation during measurement.
The benchmark bus presents flat zero-wait RAM, with writable instruction code,
a separate CPU-private data region and no external DMA. Cold samples start
with a new CPU and empty translation cache. The cold root walk stops after
256 guest instructions. The other cold rows include first encounters and
any compilation that finishes during 20,003 guest instructions.

The script requires matching cycles and SHA-256 digests of the integer state
and complete backing memory image for every sample. `allocated_bytes` includes
allocations on the emulation thread during the interval and
`worker_compile_bytes` reports completed background compilation allocation.
`compile_ms` sums synchronous and completed worker compiler time with the
core's per-event millisecond resolution. Cold wall time includes CPU execution,
managed startup costs within the interval and compilation overhead. Async
compiler milliseconds can overlap guest execution, while sub-millisecond
compiles can round down to zero. Warm compile counters cover the measured
interval and `warming_compiled_traces` covers the preceding warmup. The
final harness also reports measured-interval collection counts and GC pause
time, background requests and failed worker compiles, and fallback percentage.

## Reproduce the paired run

Run from the candidate checkout with the SDK selected by `global.json`.
Use an unused output path.

```powershell
New-Item -ItemType Directory -Force artifacts/jit | Out-Null
git archive --output=artifacts/jit/base.zip b7654b7 Copper68k global.json
Expand-Archive artifacts/jit/base.zip artifacts/jit/base-source
dotnet build artifacts/jit/base-source/Copper68k -c Release -f net11.0
dotnet build Copper68k.Benchmarks -c Release
$candidate = 'Copper68k.Benchmarks/bin/Release/net11.0'
Copy-Item -Recurse $candidate artifacts/jit/paired-baseline
Copy-Item artifacts/jit/base-source/Copper68k/bin/Release/net11.0/Copper68k.dll artifacts/jit/paired-baseline/
(Get-Process -Id $PID).ProcessorAffinity = 0xC00 # Use an appropriate mask for the local host.
./benchmarks/jit/measure.ps1 -Baseline artifacts/jit/paired-baseline/Copper68k.Benchmarks.dll `
    -Candidate "$candidate/Copper68k.Benchmarks.dll" -Output artifacts/jit/paired-local.csv `
    -Trials 7 -Instructions 72000001 -SlowInstructions 1500003 -Warmup 6000000 -AboveNormal
```

For sampled managed stacks and translated x64 code, run the same command
against each build. Use a fresh PowerShell session for disassembly so the
environment settings apply only to that capture.

```powershell
dotnet-trace collect --profile dotnet-sampled-thread-time --format Speedscope --output read.nettrace -- `
    dotnet "$candidate/Copper68k.Benchmarks.dll" --jit-study jit warm 200000000 3000000 read
dotnet-trace report read.nettrace topN -n 25 --verbose
python benchmarks/jit/summarize_profile.py read.speedscope.json
$env:COPPER_M68K_JIT_ASYNC_WORKERS = '1'
$env:DOTNET_JitDisasm = 'M68kV2BusAccessTrace_Tier1_201000'
$env:DOTNET_JitStdOutFile = Join-Path $PWD 'read.asm'
dotnet "$candidate/Copper68k.Benchmarks.dll" --jit-study jit warm 24000001 10000000 read
```
