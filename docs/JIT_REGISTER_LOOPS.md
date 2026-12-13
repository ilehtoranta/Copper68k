# MC68040 JIT programme 2 — short register loops

On 12 December 2026 the MC68040 JIT exceeded Unicorn 2.1.4 in all nine
trials of each [comparison image](../benchmarks/comparison/run.py).
The register image improved by 9.53× over the merged Copper68k baseline
on paired elapsed times. RAM throughput was essentially unchanged.

| Guest image | Baseline MIPS | Candidate MIPS | Unicorn MIPS | Paired speedup over baseline | Paired speedup over Unicorn |
| --- | ---: | ---: | ---: | ---: | ---: |
| Register | 263.9 | 2,574.0 | 785.5 | 9.53× | 3.19× |
| RAM | 133.0 | 133.2 | 32.8 | 0.99× | 3.99× |

MIPS columns are independent medians. Speedups are medians of the nine
within-trial time ratios. Register rates ranged from 2,323 to 2,742 MIPS for
the candidate and 717 to 888 for Unicorn. On RAM the ranges were 114–151
and 30–38 MIPS. Other jobs were active on this host. Compare engines
within this run. [All 54 observations](../benchmarks/jit/results/register-loops/paired.csv)
include the guest hash, elapsed time, PC, D0, D1 and RAM accumulator.
All results matched the expected end state.

## What changed

The register image runs `ADDQ.L #1,D1`, `SUBQ.L #1,D0`, `BNE.S` twenty
million times. The RAM variant increments `(A0)`. The baseline JIT already
branched inside a single compiled trace. The x64 listing for the register
loop showed three instruction checks and three cycle checks per iteration,
intermediate PC and opcode stores, repeated flag updates and a mask helper.

The [new emitter](../Copper68k/M68kJitCore.RegisterLoops.cs) recognizes one
to eight contiguous register-only instructions followed by a BEQ or BNE
back to the first instruction. It uses the MC68040 minimal timing profile
and the existing register-run eligibility rules. The last instruction must
produce a supported arithmetic, comparison or test result. Memory accesses,
calls and flag consumers cannot enter the body. The RAM image retains
the existing bus path.

* After the normal batch guards, divide the smaller remaining instruction
  and cycle budgets by the loop length. Run at most that many whole
  iterations, testing the actual branch every time. The ordinary trace
  handles any remaining instructions and entries into the middle.
* Suppress overwritten condition codes and preserve the last X writer
  independently. A comparison or test can leave X from earlier arithmetic.
  Branch directly on the correctly sized result. Save the last producer's
  operands for flag reconstruction on exit.
* Give data registers short-lived IL locals. Commit the branch count, retired
  instructions, cycles, last opcode, last instruction address and next PC
  when leaving the loop.

The first version still spilled both guest registers and pending flag data
each lap. With separate locals and delayed flags the sampled Tier 1 x64
loop at $1010 has ten native instructions on its continuing path, with no
calls or stack traffic. The full trace grew from 2,188 to 2,408 bytes because
it retains the original path. Every guest iteration executes. No closed-form
arithmetic substitution, program hash or special register assignment is used.

## Wider controls

The [seven-workload study](../benchmarks/jit/results/register-loops/study.csv)
alternated two builds for five trials each. All 70 JIT executions matched
the interpreter's register and control state digest, memory digest, retired
count and guest cycles. Measured execution-thread allocations were zero.

| Warm workload | Baseline MIPS | Candidate MIPS | Median paired ratio |
| --- | ---: | ---: | ---: |
| Conditional | 312.06 | 1,926.19 | 6.283× |
| Conditional uncached | 313.76 | 3,318.49 | 10.244× |
| Register with unconditional BRA | 724.48 | 628.49 | 0.875× |
| Read | 234.42 | 229.66 | 0.994× |
| Sequential RAM | 149.58 | 149.15 | 1.003× |
| Random indexed RAM | 171.03 | 166.67 | 0.988× |
| Mixed | 105.93 | 112.27 | 1.060× |

The unconditional register workload uses MOVEQ, ADD, EOR and BRA. Its
generated assembly listings had identical SHA-256 hashes. A separate
[nine-trial control](../benchmarks/jit/results/register-loops/control.csv)
with 72,000,001 instructions per sample measured 781.89 and 758.07 MIPS
and a paired ratio of 0.969×. The ranges overlapped at 658–820 and
665–841 MIPS. Retain the lower observation for follow-up on an idle host.

These results describe two flat-memory images and short control workloads.
They do not establish whole-machine speed, hardware cycle accuracy, cold
translation costs or performance on Arm. The follow-up
[Dhrystone and CoreMark comparison](JIT_WORKLOADS.md) and
[Amiga replays](JIT_AMIGA_WORKLOADS.md) measure broader workloads.

## Correctness checks

The [11 regression cases](../Copper68k.Tests/M68040UncachedJitTests.cs)
compare pure and bus traces with single-instruction execution with V2
disabled. They exercise partial and complete iterations under both budget
types, early fallthrough, byte and word masks, wraparound, signed overflow,
X preservation, aliased operands and address arithmetic. Checks cover
registers, SR, PC, last instruction address, last opcode, cycles, retired
count and branch statistics. The shortest and longest eligible bodies
are included.

The .NET 11 Release run with `--filter "Suite!=Synthetic"` passed 6,547
tests with 109 skips. The [follow-up report](JIT_WORKLOADS.md) covers
the subsequent decoder fix and synthetic qualification.
On .NET 10.0.12 the Release core ran the register image to the
expected end state and matched the interpreter on all seven study
workloads at 500,003 instructions each after a 1,000,000-instruction warmup.

## Reproduction

Baseline source is `892c6cd809d2f15ef2e8c8f37d35c085dd21fb00`.
The candidate core is recorded in `ad50d18`.
The [study metadata](../benchmarks/jit/results/register-loops/study.csv.json)
identifies both binaries used for the comparison and study. The source head
in the metadata is the base commit before local changes. Both runs used
the same benchmark DLL with the corresponding Copper68k.dll. The
[longer control metadata](../benchmarks/jit/results/register-loops/control.csv.json)
records its distinct counts.

Host was an AMD Ryzen 5 5600X running Windows 11 Home x64 build 26300,
Balanced power plan, affinity 0xC00 and Above Normal priority for timed
engines. Release builds used .NET SDK 11.0.100 and runtime 11.0.0.
The Python driver used CPython 3.13 and the Unicorn 2.1.4 Windows wheel.
Each trial rotates engine order and alternates image order. Each engine
executes a full untimed pass before measuring 60,000,005 guest instructions.
Copper68k uses an instruction limit. Unicorn runs to the end PC without
instruction or memory hooks.

Build the benchmark in separate baseline and candidate checkouts with
`dotnet build Copper68k.Benchmarks -c Release`. From the candidate checkout,
set the two DLL paths and use fresh output names. Adjust the affinity mask
for other machines.

```powershell
$base = '../baseline/Copper68k.Benchmarks/bin/Release/net11.0/Copper68k.Benchmarks.dll'
$new = 'Copper68k.Benchmarks/bin/Release/net11.0/Copper68k.Benchmarks.dll'
(Get-Process -Id $PID).ProcessorAffinity = 0xC00
uv run --python 3.13 --with unicorn==2.1.4 python benchmarks/comparison/jit_pair.py $base $new paired.csv --above-normal
./benchmarks/jit/measure.ps1 -Baseline $base -Candidate $new -Output study.csv -Phase warm -Trials 5 -Instructions 12000001 -Warmup 5000000 -AboveNormal -Workload register,conditional,conditional-uncached,mixed,read,sequential,random
./benchmarks/jit/measure.ps1 -Baseline $base -Candidate $new -Output control.csv -Phase warm -Trials 9 -Instructions 72000001 -Warmup 10000000 -AboveNormal -Workload register
```

For native inspection set `DOTNET_JitDisasm=M68kV2*` and a separate
`DOTNET_JitStdOutFile` for each build. Use `--compare-image` with
the register image from `run.program(False)`, `JitM68040` and `60000005`.
Remove both settings before collecting timing data.
