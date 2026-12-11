# MC68040 register and RAM throughput

The [project homepage](https://ilehtoranta.github.io/Copper68k/#benchmarks) summarizes the [raw trials](results.csv) from 11 December 2026. Each engine runs the same big-endian machine code in one MiB of flat memory. The two guest programs differ by one addressing mode.

| Workload | Inner loop | Final accumulator |
| --- | --- | --- |
| Register | `ADDQ.L #1,D1`, `SUBQ.L #1,D0`, `BNE.S loop` | D1 = 20,000,000 |
| RAM | `ADDQ.L #1,(A0)`, `SUBQ.L #1,D0`, `BNE.S loop` | Long word at $80000 = 20,000,000 |

Each program initializes D0, D1, A0 and the RAM accumulator. It executes 20,000,000 three-instruction iterations, then writes a completion marker to $90000. The four setup instructions and marker bring the total to **60,000,005 guest instructions**. The driver validates PC ($101C), D0, D1 and the RAM accumulator for every timed sample. The CSV includes those values and the SHA-256 of the guest image.

## Execution

- **Copper68k** uses the benchmark bus and the existing MC68040 interpreter and JIT configurations from [aaefcfb](https://github.com/ilehtoranta/Copper68k/commit/aaefcfb537bf7e3305e1f0310968333e004b0eed). The adapter runs an exact instruction budget and resets the benchmark state between passes. It sets the JIT's CACR to $00000001. The MC68040 instruction cache is disabled, and the benchmark bus's read-only-code capability admits traces.
- **[Musashi](https://github.com/kstenerud/Musashi/tree/313ebf1bd9f4d0d93341eb5ce21fd8a119e9dbdd)** uses its 68040 model and default emulator options. The native C adapter provides flat RAM callbacks and ends the timeslice on the completion write. Zig 0.14.1 compiled the generated opcode handlers and core with `cc -O3 -DLSB_FIRST`.
- **[Unicorn](https://github.com/unicorn-engine/unicorn/tree/2.1.4)** uses its QEMU-derived JIT compiler, the Windows x64 2.1.4 wheel, the M68040 model and native mapped memory. One `emu_start` call runs to the address after the marker. Python installs no per-instruction or memory hooks.

Each sample uses a fresh engine and executes one full untimed pass before measurement. The driver rotates engine order each trial and alternates workload order. Timing includes execution through the engine API and excludes process startup, engine setup, image loading and result checks. Medians use seven independent samples per cell. Guest MIPS is guest instructions divided by elapsed wall seconds and one million.

**Host.** Intel Core i9-13950HX, Windows 11 Enterprise x64 build 26200, Corporate Balanced power plan, OS-managed scheduling. Copper68k used .NET SDK 11.0.101 and runtime 11.0.1 in Release. The driver used CPython 3.14.3. The timings include each engine's own memory and dispatch paths. These loops measure hot integer code on one host. Device accesses, exceptions, cold compilation, FPU/MMU workloads, whole-machine performance and timing accuracy require different experiments.

## Reproduce on Windows x64

From this repository root, with Git, Python and the .NET 11 SDK installed, run in PowerShell:

```powershell
git clone https://github.com/kstenerud/Musashi.git ../musashi-bench
git -C ../musashi-bench checkout --detach 313ebf1bd9f4d0d93341eb5ce21fd8a119e9dbdd
python -m venv ../bench-venv
../bench-venv/Scripts/python -m pip install unicorn==2.1.4 ziglang==0.14.1
../bench-venv/Scripts/python benchmarks/comparison/run.py ../musashi-bench comparison-local.csv
```

Use a clean Musashi checkout. The driver builds the native adapter in a temporary directory, builds the Copper68k benchmark executable and writes a new CSV once all 56 samples pass validation. For each workload and engine, take the median of `instructions / seconds / 1e6`. The output path must be new.

The [interpreter profiling report](interpreter-profile/README.md) records a later optimization of the same two workloads, with alternating baseline/candidate measurements and differential timing checks.

## Optional system QEMU comparison

Pass `--qemu` to include a native `qemu-system-m68k` executable:

```powershell
../bench-venv/Scripts/python benchmarks/comparison/run.py ../musashi-bench comparison-qemu.csv --qemu C:/qemu/qemu-system-m68k.exe
```

The adapter selects the `virt` machine, an MC68040, TCG and one MiB of
RAM. The generic loader installs the same image at $1000. The adapter runs
one warm pass, rewinds the PC and times continuation through a local GDB
connection until a hardware breakpoint immediately after the completion
store. It checks PC, D0, D1 and the RAM accumulator. Report these as
system-level wall times. The timed interval includes debugger transport
and breakpoint delivery, so it has a different boundary from the library
calls above.
