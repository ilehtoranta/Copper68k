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
            engine is not ("discover" or "interpreter" or "jit") ||
            !uint.TryParse(repeat, out var iterations) || iterations == 0 ||
            !int.TryParse(count, out var budget) || budget < 0 || budget > MaxInstructions ||
            (budget == 0) != (engine == "discover"))
            throw new ArgumentException("--portable <image> <iterations> <discover|interpreter|jit> <budget (0 to discover)>");

        var bytes = File.ReadAllBytes(file);
        if (bytes.Length is < 14 or > (int)(Results - Entry))
            throw new ArgumentException("Image outside guest address range");
        var bus = new BenchmarkBus(1 << 20);
        var snapshot = bus.CaptureSnapshot();
        bytes.CopyTo(snapshot.Memory, Entry);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(
            snapshot.Memory.AsSpan((int)Iterations), iterations);

        using IM68kCore cpu = engine == "jit" ? M68kJitCore.CreateM68040(bus) :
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

        // Each line requests one measured pass on the same warmed engine.
        for (var warm = 0; warm < 6; warm++)
        {
            Execute();
            CheckExit();
            if (warm >= 1 && (jit == null || jit.AsyncCompilationIdle))
                break;
            Thread.Sleep(20);
            Reset();
        }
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
