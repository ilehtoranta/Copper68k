/* Copyright (C) 2026 Ilkka Lehtoranta; SPDX-License-Identifier: MIT */
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Copper68k;

internal static class PortableGuest
{
    private const uint Entry = 0x1000, ReturnPc = 0x100C, Stack = 0xF0000;
    private const uint Results = 0x80000, Iterations = 0x81000;
    private const int MaxInstructions = 500_000_000;

    public static void Run(string[] args)
    {
        if (args is not [var file, var repeat, var engine, var count] ||
            engine is not ("discover" or "interpreter" or "jit" or "profile") ||
            !uint.TryParse(repeat, out var iterations) || iterations == 0 ||
            !int.TryParse(count, out var budget) || budget < 0 || budget > MaxInstructions ||
            (budget == 0) != (engine == "discover"))
            throw new ArgumentException("--portable <image> <iterations> <discover|interpreter|jit|profile> <budget (0 to discover)>");

        var bytes = File.ReadAllBytes(file);
        if (bytes.Length is < 14 or > (int)(Results - Entry))
            throw new ArgumentException("Image outside guest address range");
        var bus = new BenchmarkBus(1 << 20);
        var snapshot = bus.CaptureSnapshot();
        bytes.CopyTo(snapshot.Memory, Entry);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(
            snapshot.Memory.AsSpan((int)Iterations), iterations);

        using IM68kCore cpu = engine is "jit" or "profile" ? M68kJitCore.CreateM68040(bus) :
            new M68040Interpreter(bus, M68020CpuProfile.Ocs68040JitMaxSpeed);
        var jit = cpu as M68kJitCore;
        var state = cpu.State;
        bus.RestoreSnapshot(snapshot);
        cpu.Reset(Entry, Stack);
        state.CacheControlRegister = 1;

        if (engine == "discover")
        {
            while (state.ProgramCounter != ReturnPc && budget < MaxInstructions)
            {
                if (state.Stopped || state.Halted || state.ProgramCounter < Entry ||
                    state.ProgramCounter >= Entry + bytes.Length)
                    throw new InvalidOperationException($"Unexpected PC ${state.ProgramCounter:X} after {budget} instructions, vector {state.LastExceptionVector}");
                cpu.ExecuteInstruction();
                budget++;
            }
            Report(0, 0);
            return;
        }

        // Attribution tables survive ResetForBenchmark. Only enable them for
        // one untimed profile pass so cold misses stay separate.
        var profile = engine == "profile";
        if (jit != null)
            jit.FallbackAttributionEnabled = false;
        var warmups = 0;
        while (true)
        {
            Execute();
            CheckExit();
            warmups++;
            var ready = jit == null || jit.AsyncCompilationIdle &&
                (!profile || jit.GetJitStatistics().CompiledTraces == 0);
            if (warmups >= (profile ? 16 : 6) || warmups >= 2 && ready)
                break;
            Thread.Sleep(20);
            Reset();
        }

        if (profile)
        {
            Reset();
            jit!.FallbackAttributionEnabled = true;
            Execute();
            Report(0, 0);
            var counters = jit.Counters;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                warmups, counters.FallbackReasonTop, counters.FallbackInstructionTop,
                counters.FallbackRootTop
            }));
            return;
        }

        // Each line requests one measured pass on the same warmed engine.
        Console.WriteLine("ready");
        while (Console.ReadLine() == "run")
        {
            Reset();
            var before = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            Execute();
            var elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
            Report(elapsed, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        void Execute()
        {
            var batch = (IM68kBatchCore)cpu;
            for (var left = budget; left > 0;)
            {
                var done = batch.ExecuteInstructions(left, long.MaxValue, BenchmarkBoundary.Instance);
                if (done <= 0 || done > left)
                    throw new InvalidOperationException($"Stopped at ${state.ProgramCounter:X} with {left} remaining");
                left -= done;
            }
        }

        void Reset()
        {
            bus.RestoreSnapshot(snapshot);
            if (jit != null)
                jit.ResetForBenchmark(Entry, Stack);
            else
                cpu.Reset(Entry, Stack);
            state.CacheControlRegister = 1;
        }

        void CheckExit()
        {
            if (state.ProgramCounter != ReturnPc || state.A[7] != Stack || state.Halted || state.Stopped ||
                state.LastOpcode != 0x4E75)
                throw new InvalidOperationException($"Bad guest exit at ${state.ProgramCounter:X}, SP ${state.A[7]:X}, opcode ${state.LastOpcode:X}, vector {state.LastExceptionVector}, budget {budget}, cycles {state.Cycles}, " +
                    $"results {string.Join(',', Enumerable.Range(0, 23).Select(i => bus.ReadLongValue(Results + (uint)(4 * i))))}");
        }

        void Report(double seconds, long allocated)
        {
            CheckExit();
            var stats = jit?.GetJitStatistics() ?? default;
            var registers = state.D.Concat(state.A).Concat(
                [state.ProgramCounter, state.StatusRegister, state.LastOpcode, state.LastInstructionProgramCounter,
                 state.UserStackPointer, state.SupervisorStackPointer, state.MasterStackPointer,
                 unchecked((uint)state.LastExceptionVector)]).ToArray();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                seconds, instructions = budget, allocated, cycles = state.Cycles,
                fallback = stats.FallbackInstructions, installs = stats.CompiledTraces,
                pc = state.ProgramCounter, sp = state.A[7],
                state = Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(registers.AsSpan()))),
                ram = Convert.ToHexString(SHA256.HashData(bus.CaptureSnapshot().Memory)),
                words = Enumerable.Range(0, 32).Select(i => bus.ReadLongValue(Results + (uint)(4 * i))).ToArray()
            }));
        }
    }
}
