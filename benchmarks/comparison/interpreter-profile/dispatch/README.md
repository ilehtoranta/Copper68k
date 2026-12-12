# MC68040 interpreter dispatch and block construction

The default 25 MHz MC68040 interpreter now dispatches uncached instructions from the timed opcode fetch. Compared with `957bc7b`, the change sped up CoreMark and Dhrystone for both guest compiler targets. Musashi’s speed advantage narrowed from 12.0–14.3× to 6.6–8.0×. Copper68k retained its lead on both short loops.

## Portable programs

Median host milliseconds per run on 12 December 2026. Lower is faster. Both targets ran on the same emulated MC68040. CoreMark used 16 iterations per seed and Dhrystone used 25,000 iterations. The [68000 trials](68000.csv) and [68040 trials](68040.csv) record all seven runs for each engine.

| Program | Guest target | Baseline | Candidate | Musashi | Candidate speedup over baseline | Musashi vs baseline | Musashi vs candidate |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| CoreMark | `-m68000` | 1,088.87 | 603.60 | 91.44 | 1.82× | 12.78× | 6.59× |
| Dhrystone | `-m68000` | 1,309.23 | 747.64 | 102.63 | 1.75× | 12.02× | 6.78× |
| CoreMark | `-m68040` | 938.82 | 526.98 | 66.87 | 1.79× | 14.30× | 8.05× |
| Dhrystone | `-m68040` | 1,054.63 | 595.38 | 77.40 | 1.82× | 13.11× | 7.51× |

## Register and RAM controls

Median guest MIPS over [seven trials](loops.csv) and a [seven-trial repeat](loops-repeat.csv), each with 60,000,005 guest instructions. Higher is faster. The minimum shows the slowest candidate trial.

| Run | Loop | Baseline | Candidate | Musashi | Minimum | Candidate vs baseline | Candidate vs Musashi |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| First | Register | 1,240.0 | 2,422.5 | 143.8 | 2,222.6 | 1.95× | 17.04× |
| First | RAM | 780.9 | 692.0 | 130.1 | 606.4 | 0.93× | 5.34× |
| Repeat | Register | 1,377.0 | 2,382.3 | 147.3 | 1,480.5 | 1.72× | 16.71× |
| Repeat | RAM | 792.8 | 838.5 | 132.8 | 584.4 | 1.08× | 6.20× |
| Combined | Register | 1,298.5 | 2,415.5 | 144.1 | 1,480.5 | 1.89× | 16.73× |
| Combined | RAM | 781.1 | 788.0 | 132.5 | 584.4 | 1.03× | 5.92× |

The first RAM results varied enough to warrant a repeat. The combined figures use all 14 trials. RAM throughput was close to the Copper68k baseline across both runs, with no consistent gain between runs. Speedups use the median of within-trial elapsed-time ratios. Engine order rotated each trial. The register and RAM loops fit in the instruction fetch unit and run with host permission to batch iterations. Their throughput does not predict general application performance.

## What changed

The baseline repeatedly tried to build blocks at instructions that could not start a fast block. On a separate instrumented pass, [block construction counts](blocks.csv) dropped from 7.77–9.95 million per program run to zero. The counter incremented on entry to `BuildHotBlock` in a separate build, once per attempt including rejected blocks. The timed binaries had no counters. The [sampled profiles](profile.csv) show the top 12 functions by exclusive share in ten-second `dotnet-trace` runs on the warmed `-m68000` programs. The shares describe each run independently. In the new build, `ExecuteInstructionBody`, `ExecuteInstructionWithTrace` and `ExecuteDispatchedInstruction` together account for 48.6% of CoreMark and 46.6% of Dhrystone exclusive samples. These functions are the next targets for reducing dispatch overhead.

* [Instruction dispatch](../../../../Copper68k/M68kAdvancedTimingInterpreter.cs) uses the existing fast and integer tables after one demand fetch. Address-updating long moves keep their retry path. Model-specific decoding, deferred faults and prefetched instruction words keep their existing handling.
* When the host supports CPU or bus-access batching, uncached execution skips speculative block construction. The [loop executor](../../../../Copper68k/M68kAdvancedTimingInterpreter.RetainedLoops.cs) decodes short backward BEQ/BNE loops from words held by the CPU and rechecks them after a grant. It binds operands once per batch. A register source still sees updates from either operation, even when the source and destination name the same register. Hosts using ordinary per-instruction callbacks and code using the instruction cache retain the warmed block path.
* The [timing engine](../../../../Copper68k/M68kTimingEngine.cs) retires the default profile's fixed one-tick plans directly when the instruction pipe is empty and the instruction cache is disabled. Bus waits still advance time. Inspection reconstructs the last plan from its key.

## Verification and reproduction

Release built for .NET 10 and 11. The .NET 11 suite passed 7,469 tests with 0 failures and 109 skips. The synthetic coverage gate passed 86,663,530 logical cases across 783 deterministic batches. This covers the repository's semantic checks. Skipped tests and external hardware qualification remain outside the result.

The [regression tests](../../../../Copper68k.Tests/M68040RetainedLoopTests.cs) compare scalar and batch execution through every prefix of a byte-copy loop and a word branch with and without read waits. They check state, timing, fetched addresses, memory and the absence of speculative host reads. The tests also cover register aliases across successive operations and loop iterations. The existing warmed-block fault test passed all 10,368 cases.

Both Copper68k builds used one benchmark driver and matched baseline scalar discovery on instruction and cycle totals, register and RAM digests, exit PC, stack and guest results. Musashi checked the exit PC and stack and matched the 32 result words. Its instruction and cycle fields are empty. These measurements describe host execution time on one machine.

Follow the [retained-loop reproduction steps](../retained-loops/README.md#reproduction) with `957bc7b` as the control. Use the same driver with only the Copper68k core exchanged. The [run metadata](run.json) records hashes, tool versions, CPU and affinity. Measurements used a Ryzen 5 5600X, Windows x64, Balanced power plan, affinity `0xC00`, .NET 11 Release and Musashi `313ebf1`.
