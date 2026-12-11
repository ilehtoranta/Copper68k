/* Copyright (C) 2026 Ilkka Lehtoranta; SPDX-License-Identifier: MIT */
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Copper68k;

internal static class JitStudy
{
    private const uint Entry = 0x0020_1000;
    private const uint Data = 0x0022_0000;
    private const uint Stack = 0x002F_0000;
    private const int MemorySize = 1 << 20;

    private sealed record Workload(
        string Name, ushort[] Words, Action<M68kCpuState>? Setup = null,
        bool Uncached = false, bool PatchCode = false);

    private static readonly Workload[] Workloads =
    [
        // MOVEQ, ADD.L, EOR.L, BRA
        new("register", [0x7001, 0xD280, 0xB182, 0x60F8]),
        // MOVEQ, ADDQ.L, SUBQ.L, BNE, BRA
        new("conditional", [0x703F, 0x5281, 0x5380, 0x66FA, 0x60F6]),
        new("conditional-uncached", [0x703F, 0x5281, 0x5380, 0x66FA, 0x60F6], Uncached: true),
        // Call a read-only subroutine, update D0, then set flags independently of D0.
        new("promoted-loop", [0x6100, 0x0082, .. Enumerable.Repeat((ushort)0x5280, 60),
            0x7401, 0x5282, 0x6600, 0xFF7E, 0x2210, 0x4E75], Uncached: true),
        // MOVE.L (A0),D0; ADD.L D0,D1; BRA
        new("read", [0x2010, 0xD280, 0x60FA]),
        // MOVE.L (A0)+,D0; ADD.L D1,D0; MOVE.L D0,(A1)+; DBRA; BRA to setup
        new("sequential", [0x207C, 0x0022, 0, 0x227C, 0x0024, 0, 0x74FF,
            0x2018, 0xD081, 0x22C0, 0x51CA, 0xFFF8, 0x60E6]),
        // Read a shuffled word offset, use it for an indexed long read.
        new("random", [0x227C, 0x0023, 0, 0x343C, 0x03FF, 0x3019, 0x2630, 0x0000,
            0xD283, 0x51CA, 0xFFF6, 0x60E8]),
        // LEA d(An),An; LEA d(An,Dn.L*4),An; MOVE.L (An),Dn; BRA
        new("effective-address", [0x45E8, 0x0004, 0x47F2, 0x1C08, 0x2613, 0x60F4]),
        // MOVEM.L D0-D3/A0-A1,(A2); MOVEM.L (A2),D4-D7/A4-A5; BRA
        new("movem", [0x48D2, 0x030F, 0x4CD2, 0x30F0, 0x60F6],
            state => state.A[2] = Data + 0x3_0000),
        // BSR; BRA; ADDQ; RTS
        new("call-return", [0x6102, 0x60FC, 0x5280, 0x4E75], Uncached: true),
        // Load, rotate, add, compare, branch, XOR, store, loop.
        new("mixed", [0x2010, 0xE398, 0xD081, 0xB082, 0x6702, 0xB380, 0x2280, 0x60F0]),
        // MOVEC CACR,D0; BRA
        new("fallback", [0x4E7A, 0x0002, 0x60FA]),
        // Host replaces the entry MOVEQ between slices.
        new("self-modifying", [0x7001, 0xD280, 0x60FA], Uncached: true, PatchCode: true),
        new("cache-misses", ColdRoots())
    ];

    public static void Run(string[] args)
    {
        if (args is not [var backend, var phase, var count, var warmupCount, .. var names] ||
            backend is not ("jit" or "interpreter") || phase is not ("cold" or "warm") ||
            !int.TryParse(count, out var instructions) || instructions <= 0 ||
            !int.TryParse(warmupCount, out var warmup) || warmup <= 0 ||
            names.Any(name => !Workloads.Any(workload => workload.Name == name)))
            throw new ArgumentException("--jit-study <jit|interpreter> <cold|warm> <instructions> <warmup> [workload ...]");

        Console.WriteLine("workload,backend,phase,instructions,seconds,guest_mips,ns_per_instruction,cycles,cycles_per_second," +
            "allocated_bytes,allocated_bytes_per_second,compile_ms,worker_compile_bytes,compiled_traces," +
            "warming_compiled_traces,fallback_instructions,pure_instructions,bus_instructions,bound_lap_instructions," +
            "invalidations,state_sha256,memory_sha256,fallback_percent,async_requests,failed_worker_compiles," +
            "gen0_collections,gen1_collections,gen2_collections,gc_pause_ms");
        foreach (var workload in Workloads.Where(workload => names.Length == 0 || names.Contains(workload.Name)))
            Measure(workload, backend, phase, instructions, warmup);
    }

    private static void Measure(Workload workload, string backend, string phase, int instructions, int warmup)
    {
        var bus = new BenchmarkBus(MemorySize, privateRamStart: Data);
        for (var i = 0; i < workload.Words.Length; i++)
            bus.WriteWordValue(Entry + (uint)(2 * i), workload.Words[i]);
        for (var i = 0u; i < 0x1_0000; i += 4)
            bus.WriteLongValue(Data + i, unchecked(0x9E37_79B9 * i + 0x0123_4567));
        for (var i = 0u; i < 1024; i++)
            bus.WriteWordValue(Data + 0x1_0000 + i * 2, (ushort)(((i * 181 + 37) & 1023) * 4));

        using IM68kCore cpu = backend == "jit"
            ? CreateJit(bus, workload.Uncached)
            : new M68040Interpreter(bus, M68020CpuProfile.Ocs68040JitMaxSpeed);
        var jit = cpu as M68kJitCore;
        var batch = (IM68kBatchCore)cpu;
        cpu.Reset(Entry, Stack);
        SetupState(cpu.State, workload);
        long warmingCompiled = 0;
        if (phase == "warm")
        {
            var snapshot = bus.CaptureSnapshot();
            Execute(batch, bus, workload, warmup);
            if (jit != null)
            {
                var previous = JitCompilationSnapshot.Capture(jit);
                for (var chunks = 0; chunks < 40; chunks++)
                {
                    // Bound loops can retire a chunk before the worker gets
                    // another timeslice. Let pending work finish during warmup.
                    if (!workload.PatchCode && !jit.AsyncCompilationIdle)
                        Thread.Sleep(5);
                    Execute(batch, bus, workload, 50_000);
                    var current = JitCompilationSnapshot.Capture(jit);
                    if (current == previous && jit.AsyncCompilationIdle)
                        break;
                    previous = current;
                }
                warmingCompiled = jit.Counters.CompiledTraces;
            }
            bus.RestoreSnapshot(snapshot);
            if (jit == null)
                cpu.Reset(Entry, Stack);
            else
                jit.ResetForBenchmark(Entry, Stack);
            SetupState(cpu.State, workload);
        }

        var gen0 = GC.CollectionCount(0);
        var gen1 = GC.CollectionCount(1);
        var gen2 = GC.CollectionCount(2);
        var paused = GC.GetTotalPauseDuration();
        var beforeBytes = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        Execute(batch, bus, workload, instructions);
        var elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - beforeBytes;
        var pausedMilliseconds = (GC.GetTotalPauseDuration() - paused).TotalMilliseconds;
        gen0 = GC.CollectionCount(0) - gen0;
        gen1 = GC.CollectionCount(1) - gen1;
        gen2 = GC.CollectionCount(2) - gen2;
        var counters = jit?.Counters ?? default;
        var statistics = jit?.GetJitStatistics() ?? default;
        var state = cpu.State;
        var registers = state.D.Concat(state.A).Concat(
            [state.ProgramCounter, state.StatusRegister, state.LastOpcode, state.LastInstructionProgramCounter,
             state.UserStackPointer, state.SupervisorStackPointer, state.MasterStackPointer, state.CacheControlRegister,
             state.CacheAddressRegister, state.VectorBaseRegister, state.SourceFunctionCode, state.DestinationFunctionCode,
             unchecked((uint)state.LastExceptionVector),
             state.Stopped ? 1u : 0u, state.Halted ? 1u : 0u]).ToArray();
        var stateHash = Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(registers.AsSpan())));
        var memoryHash = Convert.ToHexString(SHA256.HashData(bus.CaptureSnapshot().Memory));
        Console.WriteLine($"{workload.Name},{backend},{phase},{instructions},{elapsed:R},{instructions / elapsed / 1e6:F3}," +
            $"{elapsed * 1e9 / instructions:F3},{state.Cycles},{state.Cycles / elapsed:F0},{allocated},{allocated / elapsed:F0}," +
            $"{counters.SynchronousCompileMilliseconds + counters.AsyncWorkerCompileMilliseconds}," +
            $"{counters.AsyncWorkerCompileAllocatedBytes},{statistics.CompiledTraces},{warmingCompiled}," +
            $"{statistics.FallbackInstructions},{counters.PureTraceBatchInstructions},{counters.V2BusAccessBatchInstructions}," +
            $"{counters.V2BoundLapInstructions},{statistics.Invalidations},{stateHash},{memoryHash}," +
            $"{statistics.FallbackInstructions * 100.0 / instructions:F4},{counters.AsyncRequestsQueued}," +
            $"{counters.AsyncWorkerCompilesFailed},{gen0},{gen1},{gen2},{pausedMilliseconds:F4}");
    }

    private static void SetupState(M68kCpuState state, Workload workload)
    {
        state.CacheControlRegister = workload.Uncached ? 0u : 0x8000u;
        state.A[0] = Data;
        state.A[1] = Data + 0x2_0000;
        state.D[1] = 0x101;
        state.D[2] = 0x8000_0000;
        state.D[3] = 0x0123_4567;
        workload.Setup?.Invoke(state);
    }

    private static M68kJitCore CreateJit(BenchmarkBus bus, bool uncached)
    {
        if (!uncached)
            return M68kJitCore.CreateM68040(bus);

        // The uncached mode requires immediate write publication. The
        // direct-map path batches write notifications until the slice exits.
        const string directRam = "COPPER_M68K_JIT_040_DIRECT_RAM";
        var saved = Environment.GetEnvironmentVariable(directRam);
        Environment.SetEnvironmentVariable(directRam, "0");
        try
        {
            return M68kJitCore.CreateM68040(bus, enableUncachedFastRamTraces: true);
        }
        finally
        {
            Environment.SetEnvironmentVariable(directRam, saved);
        }
    }

    private static void Execute(IM68kBatchCore cpu, BenchmarkBus bus, Workload workload, int remaining)
    {
        for (var slice = 0; remaining > 0; slice++)
        {
            var budget = workload.PatchCode ? Math.Min(1023, remaining) : remaining;
            if (workload.PatchCode)
            {
                var cycle = cpu.State.Cycles;
                bus.WriteWord(Entry, (ushort)(0x7001 + (slice & 1)), ref cycle, M68kBusAccessKind.CpuDataWrite);
            }
            var executed = cpu.ExecuteInstructions(budget, long.MaxValue, BenchmarkBoundary.Instance);
            if (executed != budget)
                throw new InvalidOperationException($"{workload.Name} retired {executed} of {budget} instructions.");
            remaining -= executed;
        }
    }

    private static ushort[] ColdRoots()
    {
        // Visit 128 roots separated by 256 bytes. End in a stable branch to self.
        const int stride = 128;
        var words = new ushort[129 * stride];
        for (var i = 0; i < 128; i++)
        {
            words[i * stride] = 0x5280;
            words[i * stride + 1] = 0x6000;
            words[i * stride + 2] = 2 * (stride - 2);
        }
        words[128 * stride] = 0x60FE;
        return words;
    }
}
