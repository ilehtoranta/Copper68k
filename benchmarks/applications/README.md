# Copper68k application benchmarks

[Published tables](https://ilehtoranta.github.io/Copper68k/#benchmarks) · [Measured data](results/1.5.36/) · [Input identities](inputs.json)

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

The [guest source](doom.c) uses the upstream software renderer. [Musashi](reference.c) runs the same guest images and inputs independently and supplies the expected SHA-256 values. Checks cover the output bytes rather than every intermediate register or frame. No Musashi timing enters the tables.

Each short workload starts a fresh process for each backend. Backend order alternates by workload. Each process restores guest RAM and CPU state between passes while retaining compiled code. Pass 0 provides the first-pass observation, passes 1 and 2 allow further warmup, and passes 3 through 7 contribute to the median. JIT compilation can continue after warmup. Speedup divides interpreter median time by JIT median time. Coverage is one minus the ratio of summed fallback instructions to summed instructions across the five measured JIT passes. The two backends are separate runs, so speedups are descriptive ratios of medians.

## Complete Amiga replays

CopperScreen revision [9b0d8ab1](https://github.com/ilehtoranta/CopperScreen/tree/9b0d8ab139cd0366f43a98ccb18498534f8dd707) runs the Lightweight PAL OCS 68000 interpreter with 512 KiB Chip RAM, Agnus 8371 and Denise 8362. Both replays produce video and PCM. Boot, checkpoint loading, display presentation, audio-device output and the first 250 fields after restore are excluded.

* **CopperBench** restores field 800 with no expansion RAM. Fields 1051–2400 open the CopperOS volume, the C drawer and RAM Disk. The mouse moves the window and drags LoadWB into RAM Disk. A diagnostic capture confirmed the new icon and the transfer completion message. Use a private copy of the floppy.
* **Lotus II** restores field 12000 with Kickstart 1.3 and 512 KiB Slow RAM. Fields 12251–13250 replay active driving with the existing checkpoint-night joystick script. The run covers a segment of the race.

The [instrumentation](instrument.py) adds one elapsed-tick reading per field and exports timestamps after the timer stops in a disposable runner checkout. The engine is unchanged. Every run must match the expected cycle, CPU, hardware and output fingerprints. Five fresh processes per replay alternate order by trial. Real time divides measured fields per second by a nominal 50. Reported field times are medians across the five per-run medians and five nearest-rank 99th percentiles. Counts over 20 ms include every measured field. This protocol is separate from CopperScreen's historical hybrid-host qualification.

## Host and measurement limits

The recorded run used Windows 11 Home build 26300, Ryzen 5 5600X, Balanced power plan, normal priority, affinity mask 0xC00 and DOTNET_PROCESSOR_COUNT=2. Copper68k NuGet 1.5.36 ran on .NET 11.0.0 for the CPU tests and .NET 10.0.12 for the replays. The SDK was 11.0.100. The repeated tasks used driver revision [6070ce5](https://github.com/ilehtoranta/Copper68k/commit/6070ce56f5cfdf3dc6f176c7331ec2ec58e22544). The full demo driver raises the instruction safety limit to ten billion. Both releases of the driver use the same published CPU library.

Host load uses Windows GetSystemTimes. The CSV records each process's two-second preflight, whole-process average and highest complete one-second interval. Values repeat on the rows for one process. Run on a quiet machine. Compare telemetry before comparing versions. These are elapsed times on one host and do not measure hardware cycle accuracy.

## Verify the published data

From this directory, Python 3.13 can check the sample counts, workload outputs, replay fingerprints, field timings, ratios, end marker evidence and input identities without external media.

```powershell
python summarize.py results/1.5.36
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
```

Use a new measurement directory for each run. Omit `--prepare` only when reusing the matching locally generated checkpoints. The input hashes and reference outputs intentionally pin this protocol to 1.5.36. The raw timing data are machine dependent.
