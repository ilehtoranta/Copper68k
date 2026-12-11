# MC68040 interpreter profiling and optimization

Measured on 11 December 2026 on an Intel Core i9-13950HX, Windows 11 Enterprise x64 build 26200, Corporate Balanced power plan, .NET SDK 11.0.101 and runtime 11.0.1. Scheduling was managed by Windows. The paired throughput baseline is `ce0f202afba51ac79f34a7aa2e288ad9ccd62b10`, including the comparison entry point from PR #3 and the concurrent MC68040 bus/timing changes. The optimized source is `cef853cfff47a18324000e9f99e3972d03f5467e`.

## Result

| Published guest workload | Baseline median guest MIPS | Optimized median guest MIPS | Speedup |
| --- | ---: | ---: | ---: |
| Register increment loop | 25.207 | 54.747 | 2.17× |
| RAM increment loop | 18.023 | 37.381 | 2.07× |

The [28 individual measurements](throughput.csv) alternate baseline and candidate order over seven trials per workload. Both builds run the same 60,000,005-instruction images as the [comparison with established alternatives](../README.md). Each sample has its own process and a full untimed execution before measurement. Every sample checks the final PC, D0, D1 and RAM accumulator. Guest image hashes and the exact measured core DLL hashes are included in the CSV.

These are same-host hot-loop throughput measurements. The original published comparison remains a record of its original CPU implementation. Other workloads and hosts can have different gains.

## Profile

The Windows `dotnet-trace` tool, version 9.0.661903, collected `dotnet-sampled-thread-time` stacks. The captures investigated the original published CPU sources at `aaefcfb537bf7e3305e1f0310968333e004b0eed` and this arithmetic optimization before integration of the concurrent MC68040 bus/timing changes. Each profile executes the same guest workload with the loop count extended to 200,000,000 iterations, for 600,000,005 guest instructions per pass. The trace spans process startup, the untimed pass and the timed pass. The sampling reports are separate from the final uninstrumented throughput measurements above.

| Exclusive sampled share before the change | Register | RAM |
| --- | ---: | ---: |
| Hot-block execution and its inlined work | 46.34% | 22.48% |
| General opcode dispatch | 18.56% | 18.29% |
| General instruction body | 11.13% | 6.92% |
| Hot-block construction | 4.81% | 5.42% |
| General memory ADDQ handler | — | 27.28% |

The missing fast kinds for `SUBQ.L #n,Dn` and `ADDQ.L #n,(An)` broke the loop into partial hot blocks and general dispatch. Adding those two kinds keeps both loops inside the existing hot-block executor. Its inclusive sampled share rises to 99.76% for the register workload and 99.84% for RAM. The final RAM profile attributes 40.08% of exclusive samples to the new memory ADDQ helper and its inlined work. Inlining means the percentages describe compiled call stacks rather than an exact cost for each source statement.

The fast handlers reuse the existing long-integer flag helpers. Register SUBQ uses the existing register fast-timing completion. Memory ADDQ uses the existing bus reads, writes and general ADDQ timing completion, including barriers. The general instruction handlers remain available as the differential oracle.

The four full top-function reports are [register baseline](register-before-top.txt), [RAM baseline](ram-before-top.txt), [register optimized](register-final-top.txt) and [RAM optimized](ram-final-top.txt).

## Reproduce

Use the Python environment described in the [comparison instructions](../README.md). From the candidate repository root, build the comparison entry point from PR #3 in a separate baseline checkout and build this change:

```powershell
git worktree add ../interpreter-baseline ce0f202afba51ac79f34a7aa2e288ad9ccd62b10
dotnet build ../interpreter-baseline/Copper68k.Benchmarks -c Release
dotnet build Copper68k.Benchmarks -c Release
python benchmarks/comparison/compare_interpreters.py ../interpreter-baseline/Copper68k.Benchmarks/bin/Release/net11.0/Copper68k.Benchmarks.dll Copper68k.Benchmarks/bin/Release/net11.0/Copper68k.Benchmarks.dll comparison-local.csv
```

For profiling, generate a guest image through `run.program(memory)` with `run.ITERATIONS = 200_000_000`, then collect each build separately:

```powershell
dotnet-trace collect --profile dotnet-sampled-thread-time --format Speedscope --output interpreter.nettrace -- dotnet Copper68k.Benchmarks/bin/Release/net11.0/Copper68k.Benchmarks.dll --compare-image guest.bin InterpreterM68040 600000005
dotnet-trace report interpreter.nettrace topN -n 15 --verbose
```

The original raw traces are retained in the task workspace under `work/interpreter-profile`. Their SHA-256 values bind the checked-in reports to those captures.

| Capture | SHA-256 |
| --- | --- |
| register-before.nettrace | 428c1ff4be6b18983a515813557aa59cce33640f3bdba3092238053ce1cce4c6 |
| ram-before.nettrace | ff739d0862341a08456f81ccead91af7ff05a0fc4f2d338c3f97ebb24d527d99 |
| register-final.nettrace | 01067f07400792f17e373c93184290c1d5c92dc6df28664abd3530254c9d6bf6 |
| ram-final.nettrace | bb6637dae7df82310c6905baa3155c0560c1951088107d292dd0f121e60f83e5 |

## Behavior and timing validation

The new differential tests cover all eight quick-immediate encodings and all eight data/address registers, including zero, signed overflow and unsigned wraparound inputs. They compare execution prefixes of one through six instructions across 68020, 68030 and 68040 profiles with instruction caches enabled and disabled. This checks registers, flags, memory, final timing records, per-instruction cycle boundaries, native cycles, fetch counts and instruction-frequency recording. Additional cases check profile wait states, a cycle-budget stop and writes that change the next opcode.

Validation on the integrated revision passed:

- Release solution build for .NET 10 and .NET 11.
- Full CPU suite: 7,368 passed, zero failed, 109 optional/deferred skips, in 31 minutes 14 seconds. Skipped tests remain unavailable coverage.
- Accepted synthetic semantic gate: 86,663,530 required logical cases.
- All 32 focused fast-path tests, including 2,304 comparisons of instruction prefixes and the added wait-state/code-mutation cases.
- Package-content validation and public API compatibility against published Copper68k 1.5.33.

The full test log, TRX and generated reports are retained in the task workspace. Software regression and differential checks preserve the existing qualification scope and its deferred areas.
