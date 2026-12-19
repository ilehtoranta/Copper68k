// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Copper68k;

internal static class ApplicationGuest
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetThreadTimes(nint thread, out long created, out long exited,
        out long kernel, out long user);

    private static long ThreadTicks()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        if (!GetThreadTimes(-2, out _, out _, out var kernel, out var user))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return kernel + user;
    }

    // See benchmarks/applications/guest.h. The guest waits at each phase boundary.
    const int Ram = 1 << 24, Input = 0xb00000, Stack = 0xfff000, Entry = 0x1000;
    public static void Run(string[] args)
    {
        if (args is not [var file, var input, var engine, var count] ||
            engine is not ("jit" or "interpreter") || !int.TryParse(count, out var runs) || runs is < 1 or > 100)
            throw new ArgumentException("--application <image> <input> <jit|interpreter> <runs>");
        var image = File.ReadAllBytes(file);
        var data = File.ReadAllBytes(input);
        if (image.Length is < 8 or > 0x1ff000 || data.Length is < 1 or > 0x410000)
            throw new ArgumentException("Guest image or input is outside the memory map.");
        var bus = new BenchmarkBus(Ram);
        var initial = bus.CaptureSnapshot();
        image.CopyTo(initial.Memory, Entry);
        data.CopyTo(initial.Memory, Input);
        using IM68kCore cpu = engine == "jit" ? M68kJitCore.CreateM68040(bus) :
            new M68040Interpreter(bus, M68020CpuProfile.Ocs68040JitMaxSpeed);
        var jit = cpu as M68kJitCore;
        var batch = (IM68kBatchCore)cpu;
        for (int pass = 0; pass < runs; pass++)
        {
            bus.RestoreSnapshot(initial);
            bus.WriteLongValue(0x800, (uint)data.Length);
            if (jit != null) jit.ResetForBenchmark(Entry, Stack);
            else cpu.Reset(Entry, Stack);
            cpu.State.CacheControlRegister = 1;
            var setup = Until(1);
            var before = jit?.GetJitStatistics() ?? default;
            bus.WriteLongValue(0x808, 1);
            long startCpu = ThreadTicks();
            var work = Until(2);
            double? threadCpuSeconds = OperatingSystem.IsWindows()
                ? (ThreadTicks() - startCpu) / (double)TimeSpan.TicksPerSecond : null;
            var after = jit?.GetJitStatistics() ?? default;
            uint address = bus.ReadLongValue(0x80c), size = bus.ReadLongValue(0x810);
            if (size == 0 || address >= Ram || size > Ram - address)
                throw new InvalidDataException("Invalid guest output range");
            var buffer = bus.CaptureSnapshot().Memory.AsSpan((int)address, (int)size);
            if (!buffer.ContainsAnyExcept((byte)0)) throw new InvalidDataException("Silent or blank guest output");
            Console.WriteLine(JsonSerializer.Serialize(new {
                engine, pass, setupSeconds = setup.Seconds, seconds = work.Seconds,
                threadCpuSeconds,
                instructions = work.Instructions, size,
                sha256 = Convert.ToHexStringLower(SHA256.HashData(buffer)),
                startTic = bus.ReadLongValue(0x814), endTic = bus.ReadLongValue(0x818),
                fallback = after.FallbackInstructions - before.FallbackInstructions,
                compiled = after.CompiledTraces - before.CompiledTraces
            }));
        }

        (double Seconds, long Instructions) Until(uint phase)
        {
            long instructions = 0;
            var start = Stopwatch.GetTimestamp();
            while (true)
            {
                int n = batch.ExecuteInstructions(2048, long.MaxValue, BenchmarkBoundary.Instance);
                instructions += n;
                uint status = bus.ReadLongValue(0x804);
                if (n <= 0 || status > phase || cpu.State.Stopped || cpu.State.Halted ||
                    cpu.State.ProgramCounter < Entry || cpu.State.ProgramCounter >= Entry + image.Length ||
                    instructions > 10_000_000_000L)
                {
                    int log = (int)(bus.ReadLongValue(0x81c) & (Ram-1));
                    var message = Encoding.ASCII.GetString(bus.CaptureSnapshot().Memory, log,
                        Math.Min(120, Ram-log)).Split('\0')[0];
                    throw new InvalidDataException($"Phase {phase}: {status:X}, PC {cpu.State.ProgramCounter:X}, " +
                        $"vector {cpu.State.LastExceptionVector}, after {instructions}, tic {bus.ReadLongValue(0x818)}. {message}");
                }
                if (status == phase) return (Stopwatch.GetElapsedTime(start).TotalSeconds, instructions);
            }
        }
    }
}
