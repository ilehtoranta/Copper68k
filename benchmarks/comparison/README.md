# MC68040 benchmark matrix

The 12 December 2026 comparisons cover hot integer loops, CoreMark and Dhrystone on a Ryzen 5 5600X. All engines emulate an MC68040. Both studies measured the same **unreleased Copper68k CPU source** with different timing protocols.

[Loop trials](results.csv) · [Program timings](program-results.csv) · [Run metadata](benchmark-run.json) · [Previous loop trials at `892c6cd`](history/892c6cd/results.csv) ([metadata](history/892c6cd/benchmark-run.json))

## Library results

Median million guest instructions per second (MIPS) over seven trials per cell. Higher is faster. The loop run used a Release build from a source archive of `c9cc488`.

| Engine | Register guest MIPS | RAM guest MIPS |
| --- | ---: | ---: |
| Copper68k interpreter | 33.5 | 25.2 |
| Copper68k JIT | 10,070.0 | 338.8 |
| Musashi interpreter | 144.3 | 140.3 |
| Unicorn JIT | 1,343.5 | 61.1 |

System QEMU 11.1.0 took **1.323 s** on the register loop and **1.416 s** on RAM. Its [system timings](#optional-system-qemu-comparison) include debugger transport and breakpoint delivery.

## CoreMark and Dhrystone

Median milliseconds per complete guest execution. Lower is faster. The compiler flag describes the guest binary. Each row uses identical guest bytes across the engines shown.

| Guest | Compiler target | Pairs | Copper68k interpreter | Copper68k JIT | Unicorn JIT | JIT vs Unicorn |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| CoreMark | `-m68000` | 128 | 1,827.96 | 111.79 | 117.10 | 1.047× |
| Dhrystone | `-m68000` | 128 | 1,984.12 | 166.75 | 313.71 | 1.903× |
| CoreMark | `-m68040` | 72 | 1,866.87 | 105.06 | — | — |
| Dhrystone | `-m68040` | 32 | 1,698.11 | 188.59 | 275.06 | 1.456× |

The speedup column is the median of Unicorn time divided by Copper68k JIT time **within each pair**. Above 1 favors Copper68k. On the shared `-m68000` images, Copper68k JIT won 101 of 128 CoreMark pairs and all 128 Dhrystone pairs. Unicorn 2.1.4 stops on a wide multiply in the `-m68040` CoreMark image.

The program study used `56e71f3`. Engines stayed resident for each series. Copper68k warmed up for two to six passes and Unicorn for two. The driver rotated engine order and reset guest state and writable RAM before each sample. All engines agreed on PC, A7 and the 32 result words. These execution times do not establish official CoreMark scores or DMIPS.

## Register and RAM workloads

Each engine runs the same big-endian machine code in one MiB of flat memory. The two guest programs differ by one addressing mode.

| Workload | Inner loop | Final accumulator |
| --- | --- | --- |
| Register | `ADDQ.L #1,D1`, `SUBQ.L #1,D0`, `BNE.S loop` | D1 = 20,000,000 |
| RAM | `ADDQ.L #1,(A0)`, `SUBQ.L #1,D0`, `BNE.S loop` | Long word at $80000 = 20,000,000 |

Each program initializes D0, D1, A0 and the RAM accumulator. It executes 20,000,000 three-instruction iterations, then writes a completion marker to $90000. The four setup instructions and marker bring the total to **60,000,005 guest instructions**. The driver validates PC ($101C), D0, D1 and the RAM accumulator for every timed sample. The CSV includes those values and the SHA-256 of the guest image.

## Loop execution

- **Copper68k** uses the benchmark bus, the MC68040 interpreter and the MC68040 JIT. The adapter runs an exact instruction budget and resets the benchmark state between passes. It sets the JIT's CACR to $00000001. The MC68040 instruction cache is disabled, and the benchmark bus's read-only-code capability admits traces.
- **[Musashi](https://github.com/kstenerud/Musashi/tree/313ebf1bd9f4d0d93341eb5ce21fd8a119e9dbdd)** uses its 68040 model and default emulator options. The native C adapter provides flat RAM callbacks and ends the timeslice on the completion write. Zig 0.14.1 compiled the generated opcode handlers and core with `cc -O3 -DLSB_FIRST`.
- **[Unicorn](https://github.com/unicorn-engine/unicorn/tree/2.1.4)** uses its QEMU-derived JIT compiler, the Windows x64 2.1.4 wheel, the M68040 model and native mapped memory. One `emu_start` call runs to the address after the marker. Python installs no per-instruction or memory hooks.

Each sample uses a fresh engine and executes one full untimed pass before measurement. The driver rotates engine order each trial and alternates workload order. The library comparison times execution through the engine API after process startup and image loading. Guest MIPS is guest instructions divided by elapsed wall seconds and one million.

**Host.** AMD Ryzen 5 5600X, Windows 11 Home x64 build 26300, Balanced power plan and process affinity mask `0xC00`. Copper68k used .NET SDK 11.0.100 and runtime 11.0.0 in Release. The driver used CPython 3.13.15. These loops measure hot integer code with each engine's own memory and dispatch paths. Device accesses, exceptions, cold compilation, FPU/MMU workloads, whole-machine performance and timing accuracy require different experiments. The earlier homepage run used an Intel Core i9-13950HX, so changes between these datasets combine host and software differences. [Earlier homepage results](https://github.com/ilehtoranta/Copper68k/blob/1017d6ce9a68593225bc859c2bced6b91ebc136c/results.csv).

## Reproduce on Windows x64

To check the program table, group [program timings](program-results.csv) by workload and compiler target. Take the median of each engine’s seconds and multiply by 1,000. For speedups, take the median of the per-row Unicorn/JIT ratios, skipping rows without a Unicorn time. The development checkout contains the full study in `docs/JIT_TRANSITIONS.md` and the driver instructions in `benchmarks/portable/README.md`.

The commands below measure the checked-out CPU source. Matching the loop build requires development revision `c9cc488`. Use a dedicated PowerShell process at the repository root with Git, Python and the .NET 11 SDK installed. Adjust the affinity mask for your host.

```powershell
git clone https://github.com/kstenerud/Musashi.git ../musashi-bench
git -C ../musashi-bench checkout --detach 313ebf1bd9f4d0d93341eb5ce21fd8a119e9dbdd
python -m venv ../bench-venv
../bench-venv/Scripts/python -m pip install unicorn==2.1.4 ziglang==0.14.1
$env:DOTNET_PROCESSOR_COUNT = '2'
(Get-Process -Id $PID).ProcessorAffinity = 0xC00
../bench-venv/Scripts/python benchmarks/comparison/run.py ../musashi-bench comparison-local.csv
```

Use a clean Musashi checkout and a new output path. The driver builds the native adapter in a temporary directory, builds the Copper68k benchmark executable and writes a new CSV after validation. The default run produces 56 samples. Adding QEMU produces 70, matching the checked-in dataset.

See the [interpreter dispatch study](interpreter-profile/dispatch/README.md), [initial interpreter profile](interpreter-profile/README.md), [retained-loop interpreter study](interpreter-profile/retained-loops/README.md) and [JIT optimization results](../../docs/JIT_OPTIMIZATION_RESULTS.md) for before-and-after measurements.

## Optional system QEMU comparison

Pass `--qemu` to include a native `qemu-system-m68k` executable:

```powershell
../bench-venv/Scripts/python benchmarks/comparison/run.py ../musashi-bench comparison-qemu.csv --qemu C:/qemu/qemu-system-m68k.exe
```

The adapter selects the `virt` machine, an MC68040, TCG and one MiB of
RAM. The generic loader installs the same image at $1000. The adapter runs
one warm pass, rewinds the PC and times continuation through a local GDB
connection until a hardware breakpoint immediately after the completion
store. It checks PC, D0, D1 and the RAM accumulator.
