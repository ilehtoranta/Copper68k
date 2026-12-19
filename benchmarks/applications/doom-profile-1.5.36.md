# Why Copper68k 1.5.36 slows down on Doom

See the [follow-up JIT comparison](diagnostics/README.md) for measurements after implementing the proposed changes.

On the full DEMO3 playback, Copper68k interpreted 7.75% of guest instructions but spent **43.9% of sampled main-thread time in the fallback path**. Handling exits from compiled blocks took another **10.5%**. Two problems stand out. The JIT repeatedly leaves compiled code in the software math routines, and it keeps trying to compile renderer instructions it cannot decode. The background compiler also competes with the emulation thread on one physical core. Allowing two physical cores cut playback time by **38.9%** in a separate release test, from 97.24 to 59.45 seconds.

## Size of the gap

These are the [published idle measurements](results/1.5.36/engine-summary.json). Higher is better for DEMO3. All engines emulate an MC68040.

| Guest build and test | Copper68k JIT | Musashi | Unicorn | QEMU |
| --- | ---: | ---: | ---: | ---: |
| `-m68040` DEMO1 warm, ms | 1,184.877 | 293.174 | — | 140.347 |
| `-m68040` DEMO3, fps | 21.934 | 116.175 | — | 172.332 |
| `-m68000` DEMO3, fps | 23.765 | 86.806 | 106.985 | 286.466 |

Musashi and QEMU ran the original full demo 5.30× and 7.86× as fast as Copper68k. Unicorn failed during setup on a long multiply with a 64-bit result. It ran 4.50× as fast as Copper68k on the shared `-m68000` image. The [comparison protocol](README.md#engine-comparison) covers timing boundaries, including QEMU’s debugger round trip. Only Copper68k was profiled here.

## Where the emulation thread spends time

The following buckets are mutually exclusive. Setup is excluded. The short test uses passes 3–7 of eight in the same process. DEMO3 starts in a fresh process and includes level loading and compilation during playback.

| Main-thread stack, classified in order | Warm DEMO1 | Full DEMO3 |
| --- | ---: | ---: |
| Fallback, observing hot addresses and requesting compilation | 14.4% | 11.7% |
| Fallback, interpreter execution | 23.5% | 25.9% |
| Other fallback work | 4.6% | 6.2% |
| Handling exits outside a compiled block | 10.0% | 10.5% |
| Generated trace frames after the exclusions above | 24.4% | 18.1% |
| Remaining trace batch machinery | 9.0% | 9.2% |
| Remaining stacks including inlined or unresolved work | 14.1% | 18.3% |

The sampled DEMO3 run executed 2,222,798,848 guest instructions, including 172,202,503 fallbacks. The [idle run](results/1.5.36/demo3.json) had 162,909,678 fallbacks for the same instruction count. Asynchronous compile timing changes how many instructions run before a trace is ready. Even the warm short profile had 42.5% of its samples in fallback for just 5.73% of instructions. On the first short pass, fallback took 77.6% of samples.

### 1. Software floating point breaks up hot loops

PureDOOM’s [FixedDiv2](https://github.com/Daivuk/PureDOOM/blob/355cfbd16fac119718879239336ee2ea408886bd/PureDOOM.h#L21225) divides two doubles and multiplies by the fixed-point scale. With `-msoft-float`, GCC emits calls to `__divdf3` and `__muldf3`. Their integer carry chains contain register forms of `ADDX.L` and `SUBX.L` that the JIT decoder rejects. The interpreter handles one instruction at a time and the JIT keeps checking whether it can resume.

A separate per-address run counted **158,715,482** fallback instructions in DEMO3. Eight guest PCs in these two helpers accounted for **87,790,070 (55.3%)** of them.

| DEMO3 guest PCs in hex | Operation | Fallback instructions |
| --- | --- | ---: |
| `2FDE6`, `2FDE8`, `2FDEA`, `2FDEE` | `__muldf3` ADDX.L | 63,227,516 |
| `2FF76`, `2FF9E` | `__divdf3` ADDX.L | 16,403,365 |
| `2FF70`, `2FF98` | `__divdf3` SUBX.L | 8,159,189 |
| `11146` | `R_FindPlane` ST (A0)+ | 7,285,440 |

All register-to-register long ADDX/SUBX sites combined contributed 89,629,913 fallbacks. The eight helper instructions alone accounted for 1,012,607 of 1,526,914 fallbacks (66.3%) on pass 7 of the short test. The profile measures the cost of fallback as a whole. It does not isolate time spent on each opcode.

### 2. Two indexed loads keep triggering compilation

In the sampled release run the worker recorded **738,650 failures and 8,336 completions**. The resulting 98.9% failure rate measures attempts. A rejected decode can be much cheaper than preparing a successful native method. The system also deduplicated 10,565,930 requests and dropped 509,290.

In the separate per-address run, 1,041,909 failed attempts came from just 282 distinct addresses. Two renderer loads caused **79.9% of failures** and **92.6% of calls** to `TryFillV2GraphHoleTarget`, which tries to compile or link a missing destination within a trace’s address range.

| DEMO3 renderer | PC and first two words | Failed attempts | Calls to fill missing destination |
| --- | --- | ---: | ---: |
| R_DrawColumn | `00FF58  2070 0DB0` | 449,915 | 1,427,932 |
| R_RenderSegLoop | `02A1FE  2030 9DB0` | 382,420 | 1,248,262 |
| All destinations | | 1,041,909 | 2,890,717 |

Both use a 68040 full-format extension with the base register suppressed, a 32-bit displacement and a long index scaled by four, without memory indirection. [TryFetchBriefIndex](https://github.com/ilehtoranta/Copper68k/blob/dff4edabf8bea0584734381b2cfdb1cd10975c24/Copper68k/M68kDecodedInstruction.cs#L2222) deliberately rejects that encoding. [ObserveHotRoot](https://github.com/ilehtoranta/Copper68k/blob/dff4edabf8bea0584734381b2cfdb1cd10975c24/Copper68k/M68kJitCore.cs#L3440) backs off after a failure, but [TryFillV2GraphHoleTarget](https://github.com/ilehtoranta/Copper68k/blob/dff4edabf8bea0584734381b2cfdb1cd10975c24/Copper68k/M68kJitCore.cs#L11009) can enqueue the same target directly. [IsUnsupportedV2GraphHole](https://github.com/ilehtoranta/Copper68k/blob/dff4edabf8bea0584734381b2cfdb1cd10975c24/Copper68k/M68kJitCore.cs#L11247) returns false on decode failure. Repeated exits therefore keep doing work at these addresses.

In the sampled release run, filling missing destinations was on 8.8% of main-thread stacks. [ForTrace](https://github.com/ilehtoranta/Copper68k/blob/dff4edabf8bea0584734381b2cfdb1cd10975c24/Copper68k/M68kJitCore.cs#L19174), which constructs a compilation request, was also on 8.8%, mostly in a runtime copy helper. These overlap the earlier categories and each other.

The shared `-m68000` image effectively removes this renderer problem. There were only 738 attempts to fill missing destinations and no recorded failed roots with unsupported addressing. Yet the same eight helper instructions still accounted for 87,790,070 of 149,452,246 fallbacks (58.7%). This helps explain why the gap persists on Unicorn’s compatible build.

For a diagnostic check I skipped further trace requests when a worker failure was followed by a failed decode at the same PC. The code bytes were fixed for the test. The full demo still produced the reference frame. Failed attempts fell from 1,041,909 to 288, and total managed allocation fell from 1.867 to 1.361 GB. The 89,629,913 long register ADDX/SUBX fallbacks remained. Host utilization averaged 21.7% in the control and 67.1% with suppression, so the two elapsed times cannot establish a speedup.

I also alternated the same check within one warm DEMO1 process after eight priming passes (control, suppression, suppression, control, repeated twice). Median elapsed time changed from 1.189 to 1.163 seconds on sibling threads, about 2.2%. The worker remained busy compiling other traces. Avoiding known failures alone leaves most of the gap.

### 3. Background compilation competes for a physical core

The sampled release run recorded 113.71 seconds of .NET JIT compilation time across threads, just 0.036 seconds on the emulation thread, during 135.85 seconds of playback. This compilation overlaps guest execution. It includes runtime work beyond the Copper68k worker. The [trace compiler](https://github.com/ilehtoranta/Copper68k/blob/dff4edabf8bea0584734381b2cfdb1cd10975c24/Copper68k/M68kJitCore.cs#L3815) explicitly prepares generated delegates. Even in the five warm [published passes](results/1.5.36/cpu.csv), Copper68k compiled another 105–175 traces per pass.

The published mask `0xC00` selects logical processors 10 and 11. Windows reports both on one Ryzen 5 5600X core. Mask `0x500` allows 8 and 10 on separate physical cores with the same two logical processors available to .NET. This changes process affinity without assigning a particular thread to either core.

| Release driver, one process per cell | Sibling threads | Separate cores |
| --- | ---: | ---: |
| Warm DEMO1 median, lower host load | 1.215 s | 0.728 s |
| DEMO3 elapsed | 97.244 s | 59.447 s |
| DEMO3 throughput | 21.94 fps | 35.90 fps |

The short trials ran in sibling, separate, separate, sibling order. The first pair averaged 77–88% host utilization (1.655 and 1.002 seconds) and is excluded from the lower-load row. The second pair began below 3% host utilization and averaged 26.2% and 20.6% including the test. The full runs began at 5.1% and 3.3% and averaged 24.8% and 25.0% respectively, separate cores first. With separate cores, elapsed time fell 38.9% despite an increase from 155.1 to 164.1 million fallbacks. These single pairs are diagnostic. Even with separate cores, Copper68k remained well behind the published Musashi and QEMU results.

A final warm DEMO1 check blocked all new async trace and promotion requests during the timed phase only, in the same eight-pass alternating sequence. The worker still completed 55–115 compilations per blocked pass from previously queued work, including setup. Median elapsed time was 1.196 seconds versus 1.176 for the control. This tested stopping new requests with a backlog, so it cannot isolate the cost of running with a fully idle compiler.

### 4. Compiled execution still has frequent boundaries

The release profile counted 2.051 billion direct IL instructions over 160.5 million trace hits, about **12.8 guest instructions per hit**. There were 89.4 million attempts to continue directly to another trace, including 12.8 million failures. Pure CPU batches averaged 2.15 instructions and bus-access batches averaged 39.44. Trace length, dispatch and state synchronization are worth measuring again once the hot fallbacks are gone. GC pauses totaled 0.58 seconds, about 0.43% of profiled wall time.

## What to try first

1. Implement register `ADDX.L` and `SUBX.L` in the JIT. Test carry-in, X/C, signed overflow, N and cumulative Z against the interpreter across linked traces and exits. Then check the memory form of `ST` used in `R_FindPlane`. Keep the same guest binary for the comparison.
2. Handle the direct full-format indexed addressing used by the two loads. Separately, share deterministic decoder failures across hot-root and exit paths before capturing code or building requests. Key the decision by CPU mode and code generation, invalidate it on writes and mapping changes, and allow transient failures to retry.
3. Recheck worker activity and tier promotion on both affinity masks. Measure longer trace linking after addressing the unsupported instructions. Compare medians under the same idle conditions and repeat on all engines before changing published affinity.

## Measurement notes

* 17 December 2026, Windows 11 x64, Ryzen 5 5600X, .NET 11, `DOTNET_PROCESSOR_COUNT=2`. The [benchmark driver](../../Copper68k.Benchmarks/ApplicationGuest.cs) ran the pinned [images](results/1.5.36/engines.json) and [IWAD](inputs.json). The release assembly SHA-256 matched [demo3.json](results/1.5.36/demo3.json). Timed work excluded setup, output copying and hashing. Diagnostic runs checked tick ranges and the SHA-256 of the final 64,000 bytes against the reference.
* For sampling, use the Release driver with non-inlined wrappers around the work phase for pass 0, passes 1–2 and passes 3–7. Record differences in `M68kJitCounters`, `JitInfo.GetCompilationTime` for current and all threads, process CPU, total allocation and GC pause duration around the timed phase. Collect with `dotnet-trace collect --profile dotnet-sampled-thread-time,dotnet-common --format Speedscope` around `dotnet cpu/Copper68k.Benchmarks.dll --application output/demo3.bin pure/doom1.wad jit 1`. For the short run use `output/doom.bin` and eight passes.
* Weight main-thread Speedscope `CPU_TIME` spans by duration within the selected wrappers. Check for `ExecuteFallbackInstruction` first, splitting by `ObserveHotRoot` and `ExecuteInstruction`. Next check `RecordV2OutOfBlockSideExit`, generated `Trace_` frames, then V2 batch entry and chain methods. Sampling, inlining, unresolved native work and host activity limit attribution. These shares are approximate and cannot be converted directly into expected speedups.
* For address attribution, instrument a separate build of [the 1.5.36 core](https://github.com/ilehtoranta/Copper68k/tree/dff4edabf8bea0584734381b2cfdb1cd10975c24/Copper68k). Count by guest PC in `ExecuteFallbackInstruction`, `RecordAsyncCompileFailure` and `TryFillV2GraphHoleTarget`. Clear counters after setup, dump after the timer, and map addresses with `m68k-elf-objdump -d` and `m68k-elf-addr2line -f` on the matching ELF. Addresses differ between images. The diagnostic builds and affinity experiments are separate from the published results.
