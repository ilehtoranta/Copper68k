# Copper68k application benchmarks

[Published tables](https://ilehtoranta.github.io/Copper68k/#benchmarks) · [Engine comparison](#engine-comparison) · [Doom JIT profile](doom-profile-1.5.36.md) · [JIT improvements vs 1.5.36](diagnostics/README.md) · [Measured data](results/1.5.36/) · [Input identities](inputs.json)

This Windows x64 protocol measures time spent executing useful guest work. The CPU tests and the complete Amiga replays answer different questions. Compare the interpreter and JIT within a CPU row. Use the replays to estimate headless emulation speed on a PAL A500.

## CPU work

All four guest programs run on the 1.5.36 MC68040 interpreter and JIT using the same Ocs68040JitMaxSpeed timing profile, CACR 1 and 16 MiB of flat RAM. The cross compiler targets the MC68040 with software floating point. The host checks a mailbox after every 2,048 guest instructions. The instruction counts include up to 2,047 instructions waiting for the host at the end of each phase. Guest setup and input restoration are outside the execution timer.

| Workload | Work per pass | Output checked against Musashi |
| --- | --- | --- |
| LZ4 | Decode a raw 256 KiB block eight times, for 2 MiB of output. Input is the first 262,144 bytes of the pinned PureDOOM header with LF line endings. | Final block, also checked against original bytes |
| JPEG | Prepare and decode the TJpgDec R0.03 250 × 250 sample and assemble RGB888 rows | 187,500 bytes |
| MOD | Mix the first second of Elysium using HxCModPlayer at 44,100 Hz with filtering and stereo separation set to 1. Module loading is in setup. | 44,100 signed 16-bit stereo frames |
| Doom, repeated | PureDOOM shareware DEMO1, one setup tick then 35 consecutive game and rendering ticks | 320 × 200 indexed framebuffer at tick 36 |
| Doom, complete | One fresh JIT process runs all 2,134 commands of DEMO3 including level loading. Engine initialization precedes the timer. | End marker, tick count and final 64,000 framebuffer bytes |

Both Doom tests use the shareware 1.9 IWAD with sound off, fixed single-tick stepping and no display presentation. The complete run stops immediately before the final demo marker. It uses a separate recording and includes compilation during playback. Its throughput is a single observation. No official Doom score is implied.

The [guest source](doom.c) uses the upstream software renderer. [Musashi](reference.c) runs the same guest images and inputs independently and supplies the expected SHA-256 values. Checks cover the output bytes. Intermediate registers and frames may differ. The Musashi timing runs are separate from reference generation.

Each short workload starts a fresh process for each backend. Backend order alternates by workload. Each process restores guest RAM and CPU state between passes while retaining compiled code. Pass 0 provides the first-pass observation, passes 1 and 2 allow further warmup, and passes 3 through 7 contribute to the median. JIT compilation can continue after warmup. Speedup divides interpreter median time by JIT median time. Coverage is one minus the ratio of summed fallback instructions to summed instructions across the five measured JIT passes. The two backends are separate runs, so speedups are descriptive ratios of medians.

## Engine comparison

[Results](results/1.5.36/engine-summary.json) · [Passes](results/1.5.36/engines.csv) · [Engine versions, image hashes and failure records](results/1.5.36/engines.json)

This run includes fresh Copper68k measurements in [cpu.csv](results/1.5.36/cpu.csv) and [demo3.json](results/1.5.36/demo3.json). All four engines ran sequentially under the same load limits. The [previous run](https://github.com/ilehtoranta/Copper68k/tree/011ada9638e30775f9ec490d99e4110a2a883e7b/benchmarks/applications/results/1.5.36) preserves the measurements taken under heavy load.

Compare within a compiler target and workload. Every engine uses an MC68040 model. Each short series has eight passes in one process with RAM and architectural state restored between passes. The median covers passes 3–7. Full DEMO3 has one unprimed run per engine, with only the JIT measured on Copper68k. Engine initialization, output retrieval and hashing are outside the timer. Every pass must match the published output size, SHA-256 and tick range.

* **Musashi** uses the pinned 313ebf1 source and the same C flat-memory callbacks as the output oracle, built with Zig 0.14.1 at `-O3`. A mailbox write ends each timeslice. QueryPerformanceCounter brackets execution after the host releases the guest.
* **Unicorn 2.1.4** runs in big-endian mode. Each phase ends at the instruction after the matching mailbox store. We time the second `emu_start` call. Restoring writable pages leaves guest code in place.
* **QEMU 11.1.0** uses system TCG on the virt machine. The lower 16 MiB hold the guest. The upper 16 MiB hold a pristine copy for an untimed restore loop at 0x900. The harness resets the integer registers, stack, status, PC and mailbox and sets breakpoints at the same boundaries as Unicorn. Time runs from local GDB continue through breakpoint delivery, which includes debugging and system emulation overhead. QEMU results describe this harness and differ in scope from in-process calls.

Unicorn raised `UC_ERR_EXCEPTION` before the timer at 0x1460 in HxCModPlayer and 0x503a in both PureDOOM binaries, on long multiplies with a 64-bit result. The original `-m68040` table leaves these entries untimed. We compiled the same sources for `-m68000` and repeated those three tests on all engines. The inputs and expected output hashes are unchanged. The two A500 replays require CopperScreen checkpoint state, chipset timing, disk and input devices. The CPU adapters and QEMU virt cannot replay these checkpoints.

## Complete Amiga replays

CopperScreen revision [9b0d8ab1](https://github.com/ilehtoranta/CopperScreen/tree/9b0d8ab139cd0366f43a98ccb18498534f8dd707) runs the Lightweight PAL OCS 68000 interpreter with 512 KiB Chip RAM, Agnus 8371 and Denise 8362. Both replays produce video and PCM. Boot, checkpoint loading, display presentation, audio-device output and the first 250 fields after restore are excluded.

* **CopperBench** restores field 800 with no expansion RAM. Fields 1051–2400 open the CopperOS volume, the C drawer and RAM Disk. The mouse moves the window and drags LoadWB into RAM Disk. A diagnostic capture confirmed the new icon and the transfer completion message. Use a private copy of the floppy.
* **Lotus II** restores field 12000 with Kickstart 1.3 and 512 KiB Slow RAM. Fields 12251–13250 replay active driving with the existing checkpoint-night joystick script. The run covers a segment of the race.

The [instrumentation](instrument.py) adds one elapsed-tick reading per field and exports timestamps after the timer stops in a disposable runner checkout. The engine is unchanged. Every run must match the expected cycle, CPU, hardware and output fingerprints. Five fresh processes per replay alternate order by trial. Real time divides measured fields per second by a nominal 50. Reported field times are medians across the five per-run medians and five nearest-rank 99th percentiles. Counts over 20 ms include every measured field. This protocol is separate from CopperScreen's historical hybrid-host qualification.

## Host and measurement limits

The recorded run used Windows 11 Home build 26300, Ryzen 5 5600X, Balanced power plan, normal priority, affinity mask 0xC00 and DOTNET_PROCESSOR_COUNT=2. Copper68k NuGet 1.5.36 ran on .NET 11.0.0 for the CPU tests and .NET 10.0.12 for the replays. The SDK was 11.0.100. The short CPU tasks and complete demo used the same driver built from this checkout.

Before each measured process the harness samples Windows GetSystemTimes in three consecutive two-second windows. Each must show at most 5% total host CPU use. A busy window resets the count. The launcher waits until the check passes. The initial collection allowed up to 10% before launch. We tightened that limit when background work subsided and repeated every series that exceeded 5%, regardless of the timings.

During execution, total host CPU use includes the benchmark. We reject the entire process and wait again if average use exceeds 25% or any full one-second sample exceeds 45%. Shorter runs use the process average as their peak. We keep the first qualifying series regardless of elapsed time. The limit on an individual process is 600 seconds. These are elapsed times on one host and do not measure hardware cycle accuracy.

Each process records its local start time and UTC offset, highest preflight reading, mean and peak load, and the number of preceding load rejections. These values repeat across all passes from that process. The offline checks enforce the same limits on all published series.

### Detecting contention on the benchmark cores

The current Windows x64 launcher also reads the process affinity, physical core topology and per-logical-CPU utilization. It supports a single Windows processor group. It records `logicalCpuPeaks` for the selected CPUs and their SMT siblings at roughly one-second intervals, including a final interval if it lasts at least 250 ms. A whole process is retried when any of these checks fails.

* `peakSiblingPct` must stay at or below 50% on every sibling outside the affinity mask.
* `peakOtherCpuPct` must stay at or below half a logical CPU (50 percentage points). The monitor subtracts the child’s CPU time from total utilization inside the mask. A Windows job object accounts for the Python adapter and its QEMU child together, including helper threads.
* `peakOffCpuPct` must stay at or below 15% for each timed playback lasting at least one second. Copper68k reports the emulation thread’s CPU seconds. QEMU reports process CPU seconds, which include helper threads and can underestimate descheduling. Shorter playbacks still use the utilization checks.

These thresholds can miss brief interference. The [controlled replay experiment](diagnostics/doom-round2-profile.md#why-was-one-warm-series-so-slow) shows why the system-wide measurements alone can miss a competing thread. The published 1.5.36 results predate the new fields and retain their original validation criteria.

## Verify the published data

From this directory, Python 3.13 can check the sample counts, workload outputs, replay fingerprints, field timings, ratios, end marker evidence and input identities without external media.

```powershell
python summarize.py results/1.5.36
python engine_summary.py results/1.5.36
python -m unittest -v test_results
```

## Reproduce the workloads

Use PowerShell 7, Git, the SDK and runtimes above, CPython 3.13 and the [pinned GCC 9.3.1 toolchain](../portable/README.md#build-the-images). Keep the source checkout and private build directory on the same drive for the Windows compiler. The example starts in a new private working directory with a copy of this checkout at `code`. Supply the paths in the first block. The preparation script downloads the pinned guest projects and extracts a clean CopperScreen archive. It never writes to the original media.

The [CopperBench build](https://github.com/ilehtoranta/CopperOS/blob/c885df544835780fbc99afbd85a963e06125c0c9/docs/CopperBench.md) used CopperOS c885df5 and CopperStart 8699f7e6. Supply the two ROM banks and CopperBench.adf from that build. Also supply the matching Kickstart 1.3 ROM and an extracted Lotus Turbo Challenge 2 ADF. The runner checks exact input hashes. Keep private media, state files, generated guest images and framebuffer data outside version control.

```powershell
$gcc = 'D:/tools/m68k-elf/bin/m68k-elf-gcc.exe'
$screen = 'D:/sources/CopperScreen'
$desktop = 'D:/media/CopperBench'
$kick = 'D:/media/Kickstart_13.rom'
$lotus = 'D:/media/Lotus2.adf'
$bench = 'code/benchmarks/applications'
$env:DOTNET_PROCESSOR_COUNT = '2'
python -m venv env
$python = './env/Scripts/python.exe'
& $python -m pip install lz4==4.4.5 ziglang==0.14.1
& $python "$bench/prepare.py" $gcc $screen $desktop
dotnet build screen/CopperMod.Amiga.Lightweight.Runner -c Release -o instrumented
dotnet build code/Copper68k.Benchmarks -c Release -o cpu
# Use the exact NuGet binary restored by the pinned runner, including for the .NET 11 host.
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$HOME/.nuget/packages" }
Copy-Item "$packages/copper68k/1.5.36/lib/net11.0/Copper68k.dll" cpu/Copper68k.dll -Force
& $python "$bench/run.py" $kick $lotus measurements --prepare
& $python "$bench/timedemo.py" measurements/demo3.json
& $python "$bench/summarize.py" measurements
# Supply the absolute path to the QEMU 11.1.0 binary used for the comparison.
$qemu = 'D:/tools/qemu/qemu-system-m68k.exe'
& $python -m pip install unicorn==2.1.4
& $python "$bench/build.py" $gcc mixer doom demo3 --compat
& $python "$bench/compare.py" measurements $qemu
& $python "$bench/engine_summary.py" measurements
```

Use a new measurement directory for each run. Omit `--prepare` only when reusing the matching locally generated checkpoints. The input hashes and reference outputs intentionally pin this protocol to 1.5.36. The raw timing data are machine dependent.

### Rerun the additional engines without Amiga media

Start with the same private directory layout, compiler and Python environment above. Set `$qemu` to the Windows `qemu-system-m68k.exe` used for the [synthetic comparison](../comparison/). Keep the local debugger on loopback. These commands create the CPU inputs, Musashi runner and driver without CopperScreen or private media. If you have already prepared the full suite, skip the preparation and driver build.

```powershell
& $python -m pip install unicorn==2.1.4
& $python "$bench/prepare.py" $gcc
& $python "$bench/build.py" $gcc mixer doom demo3 --compat
dotnet build code/Copper68k.Benchmarks -c Release -o cpu
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$HOME/.nuget/packages" }
Copy-Item "$packages/copper68k/1.5.36/lib/net11.0/Copper68k.dll" cpu/Copper68k.dll -Force
& $python "$bench/compare.py" comparison $qemu
& $python "$bench/engine_summary.py" comparison "$bench/results/1.5.36"
```

This optional procedure requires Copper68k 1.5.36 in the local NuGet cache. The second directory explicitly selects the published Copper68k baseline. For a fresh measurement of every engine and the two A500 replays, use the full procedure above.
