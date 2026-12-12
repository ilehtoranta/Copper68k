# MC68040 interpreter throughput on retained loops

On 12 December 2026 the interpreter exceeded 150 guest MIPS in **all 14 timed loop runs**. These results apply to short arithmetic loops that fit in the instruction fetch unit and run with host permission to batch instructions. CoreMark and Dhrystone still ran faster on Musashi.

The comparison used a Ryzen 5 5600X, Windows x64, Balanced power plan, process affinity `0xC00`, .NET 11 Release and the default MC68040 interpreter. The baseline was `eb01757`. [Run metadata](run.json) identifies the core builds, source hashes and qualification results. The test and benchmark binaries came from separate build directories with matching CPU sources. The final measurements ran after the test suites completed.

## Short loops

Median guest MIPS from [seven trials per engine and workload](loops.csv). Higher is faster. The minimum refers to the candidate. Each pass executed 60,000,005 guest instructions.

| Loop | Baseline | Candidate | Musashi | Candidate minimum | Gain over baseline | Gain over Musashi |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Register | 34.7 | 1,347.1 | 142.7 | 1,027.7 | 39.39× | 9.28× |
| RAM | 25.3 | 708.4 | 140.2 | 602.1 | 30.67× | 5.44× |

## Integer programs

Median milliseconds per run. Lower is faster. Each program ran seven times per engine for each compiler target. The two binaries of each program use the same MC68040 model. Each CoreMark pass uses 16 iterations per seed and each Dhrystone pass uses 25,000 iterations. See the [68000-target trials](68000.csv) and [68040-target trials](68040.csv).

| Guest | Compiler target | Baseline | Candidate | Musashi | Candidate vs baseline | Musashi vs candidate |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| CoreMark | `-m68000` | 1,156.00 | 1,064.74 | 79.07 | 1.090× | 13.45× |
| Dhrystone | `-m68000` | 1,359.42 | 1,131.87 | 87.22 | 1.197× | 13.67× |
| CoreMark | `-m68040` | 981.22 | 872.30 | 64.57 | 1.131× | 13.44× |
| Dhrystone | `-m68040` | 1,295.68 | 1,033.36 | 78.92 | 1.185× | 13.05× |

The speed ratios are medians of paired elapsed-time ratios. For example, the candidate gain over baseline is the median of baseline seconds divided by candidate seconds within each trial. The final column of the program table shows how many times faster Musashi ran.

## Qualification

The Release solution built for .NET 10 and .NET 11. The net11.0 test suite passed 7,465 tests with zero failures and 109 skips. The accepted synthetic gate passed 86,663,530 logical cases in 783 deterministic batches. Skips and external hardware qualification remain outside that result.

## How the interpreter executes a loop

The first trip through a block uses ordinary instruction execution. At a taken back edge the [batch executor](../../../../Copper68k/M68kAdvancedTimingInterpreter.RetainedLoops.cs) checks the words actually held by the uncached MC68040 fetch unit. Only the first six bytes in one aligned eight-byte half-line can remain available. This limits the body to one or two long additions or subtractions followed by a short BEQ or BNE back to the start. The first addition may update an address-indirect long.

The executor decodes register numbers and immediates once per batch. It performs the arithmetic on every iteration, tests the final result for the branch and writes the full condition codes on exit. The last arithmetic instruction overwrites all five flags. The default 25 MHz profile rounds up to the next machine cycle between instructions. The executor accounts for those boundaries, records the final bus use and retires the last branch through the timing engine.

The host must grant a CPU or bus batch. Both the instruction limit and cycle deadline apply. Anything less than a full iteration stays on the ordinary path. The RAM path requires aligned, identity-mapped, zero-wait real fast memory with the data cache disabled. It performs a big-endian read and write and calls the host write notification on **every** lap. Single stepping, tracing, frequency recording, other CPU profiles and code outside the retained words keep their existing execution paths.

## Profiles and correctness

[Sampled stacks](profile.csv) give the top five methods by exclusive sample share per capture. On the baseline, hot-block execution including inlined code accounted for 79.06% of register samples. The memory ADDQ helper accounted for 29.55% of RAM samples. On the candidate, the batch executor accounted for 90.87% and 94.55% respectively. The loop captures include process startup, warmup and measurement. The baseline uses 20 million iterations and the candidate uses 200 million to collect enough samples. These shares identify where time went. The throughput table uses separate, uninstrumented runs.

In ten-second samples of warmed `-m68000` workers, the ordinary instruction body accounted for 24.56% of CoreMark and 22.92% of Dhrystone. Block construction alone accounted for 8.35% and 9.18%. These workloads spend most of their time outside the short arithmetic loops.

The `-m68040` Dhrystone control exposed a pre-existing reset problem. The integer fallback retained its own bus time after the outer CPU reset. Synchronizing that timeline at reset restores repeatability. A [regression test](../../../../Copper68k.Tests/M68040RetainedLoopTests.cs) exercises an indexed MOVE and absolute CMPI sequence across repeated resets. The same file checks every prefix through a loop exit, register aliasing, arithmetic edges, cycle grants, held code modified by stores, write notifications, cache controls, wait states and mirrored banks.

## Reproduction

Use the [Windows comparison environment](../../README.md#reproduce-on-windows-x64) and the [portable guest build](../../../portable/README.md#build-the-images). Build the candidate and `eb01757` in Release. Keep the candidate benchmark driver in both directories and replace only `Copper68k.dll` in the control directory with the baseline library. Use a clean Musashi checkout at `313ebf1bd9f4d0d93341eb5ce21fd8a119e9dbdd`.

```powershell
$env:DOTNET_PROCESSOR_COUNT = '2'
(Get-Process -Id $PID).ProcessorAffinity = 0xC00
$control = '../control/Copper68k.Benchmarks.dll'
$current = 'Copper68k.Benchmarks/bin/Release/net11.0/Copper68k.Benchmarks.dll'
$musashi = '../musashi-bench'
python benchmarks/comparison/compare_interpreters.py $control $current loops.csv --musashi $musashi
foreach ($target in '68000', '68040') {
    python benchmarks/comparison/compare_programs.py $control $current $musashi "artifacts/portable/$target" "$target.csv"
}
```

The loop adapter starts a fresh process for each sample, runs one warmup and checks PC, D0, D1 and RAM. Register and RAM order alternates. All three engines rotate starting order over seven trials.

The portable workers perform two warmups. Each Copper68k program pass uses a fresh CPU outside the timed interval to isolate the older build's reset behavior. Scalar discovery on the baseline establishes the instruction budget, architectural state digest, cycle count and RAM hash. Both Copper68k builds must match all of them. Musashi restores a reset context and stops through its PC-change callback at the guest return address. Each engine must return to $100C with A7 at $F0000 and agree on all 32 result words, including the validated CoreMark CRCs or Dhrystone outputs. Musashi instruction and cycle columns are empty because the native worker does not measure them. The program measurements describe host execution time. They do not establish official scores.
