using System.Buffers.Binary;
using Copper68k;

namespace Copper68k.Tests;

public sealed class M68040RetainedLoopTests
{
    private const uint Head = 0x1000;
    private const uint Operand = 0x2000;

    [Fact]
    public void ResetClearsBusTimeBetweenFallbackInstructions()
    {
        var bus = new Bus(0);
        // Full indexed MOVE.L and absolute CMPI.B use the integer fallback.
        // Leave a gap between them so the second access has a later bus time.
        ushort[] code = [0x2392, 0x0920, 0x0fb4, .. Enumerable.Repeat((ushort)0x4e71, 64),
            0x0c39, 0x0040, 0, 0x2000];
        for (int i = 0; i < code.Length; ++i)
            BinaryPrimitives.WriteUInt16BigEndian(bus.Bytes.AsSpan((int)Head + 2 * i), code[i]);
        using var cpu = new M68040Interpreter(bus);
        for (int pass = 0; pass < 3; pass++)
        {
            cpu.Reset(Head, 0x3000);
            cpu.State.A[1] = 0x2000;
            cpu.State.A[2] = 0x2000;
            for (int instruction = 0; instruction < 66; instruction++)
                cpu.ExecuteInstruction();
            Assert.Equal(Head + (uint)code.Length * 2, cpu.State.ProgramCounter);
            Assert.Equal(66, cpu.State.Cycles);
            Assert.Equal(261, cpu.State.NativeCycles);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryPrefixMatchesScalarThroughExitAndNextFetch(bool memory)
    {
        for (int count = 1; count <= 22; count++)
        {
            var code = new ushort[] { memory ? (ushort)0x5290 : (ushort)0x5281, 0x5380, 0x66fa, 0x7401 };
            var boundary = Compare(code, count, 7);
            Assert.Equal(Math.Max(0, count / 3 - 1) * 3, boundary.Batched);
            Assert.Equal(memory ? boundary.Batched : 0, boundary.MemoryInstructions);
        }
    }

    [Fact]
    public void VariableQuickOperandsAliasingAndFlagEdges()
    {
        for (int i = 0; i < 8; ++i)
        {
            ushort quick = (ushort)(0x5080 | (i << 9) | i);
            foreach (uint value in new uint[] { 0, 1, 0x80000001, 0x7ffffffd, 0xfffffffe })
            {
                // Both arithmetic operations may target the same register.
                Compare([quick, (ushort)(0x5380 | i), 0x66fa, 0x4e71], 9, value, register: i);
                Compare([quick, 0x66fc, 0x4e71], 8, value, register: i);
            }
        }
        Assert.Equal(6, Compare([0xd280, 0x9082, 0x66fa], 9, 9).Batched);
        Assert.Equal(6, Compare([0x9080, 0x67fc], 8, 1).Batched);
        Assert.Equal(2, Compare([0x5280, 0x67fc, 0x4e71], 4, uint.MaxValue).Batched);
    }

    [Fact]
    public void RegisterSourcesSeeWritesEarlierInTheLapAndAcrossLaps()
    {
        // ADD.L D0,D1 / SUB.L D1,D0. Each result feeds the next instruction.
        Assert.Equal(12, Compare([0xd280, 0x9081, 0x66fa], 15, 9).Batched);
        // ADD.L D0,D0 / SUB.L D2,D0. Both destinations alias the first source.
        Assert.Equal(12, Compare([0xd080, 0x9082, 0x66fa], 15, 9).Batched);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RespectBothCycleLimitsAndDeniedOrShortGrants(bool memory)
    {
        ushort[] code = [memory ? (ushort)0x5290 : (ushort)0x5281, 0x5380, 0x66fa];
        for (int deadline = 1; deadline <= 20; deadline++)
        {
            var boundary = Compare(code, 36, 100, deadline: deadline, quantum: 7);
            Assert.All(boundary.Grants, n => Assert.InRange(n, 3, 6));
            Assert.Equal(deadline, boundary.Batched + boundary.Scalar);
        }
        Assert.Equal(0, Compare(code, 18, 100, quantum: 2).Batched);
        Assert.Equal(0, Compare(code, 18, 100, quantum: 0).Batched);
    }

    [Fact]
    public void IneligibleLoopsRetainScalarVisibility()
    {
        ushort[] code = [0x5290, 0x5380, 0x66fa];
        Assert.Equal(0, Compare(code, 18, 10, start: Head + 2).Batched);
        Assert.Equal(0, Compare(code, 18, 10, operand: Operand + 1).Batched);
        Assert.Equal(0, Compare(code, 18, 10, wait: 2).Batched);
        Assert.Equal(0, Compare(code, 18, 10, frequency: true).Batched);
        Assert.Equal(0, Compare(code, 18, 10, cache: 0x8000).Batched);
        Assert.Equal(0, Compare(code, 18, 10, cache: 0x80000000).Batched);
        Assert.Equal(0, Compare([0x5281, 0x5380, 0x64fa], 18, 10).Batched);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void UncachedCopyAndWordBranchUseOnlyDemandFetches(int wait)
    {
        // Copy a zero-terminated string with MOVE.B (A0)+,D1 / MOVE.B D1,(A1)+
        // and BNE.S, then test the terminator and skip a MOVEQ with BEQ.W.
        ushort[] code = [0x1218, 0x12c1, 0x66fa, 0x0c01, 0, 0x6700, 4, 0x7001, 0x7002];
        for (int count = 1; count <= 18; count++)
        {
            var boundary = Compare(code, count, 0, wait: wait);
            Assert.Equal(count, boundary.Scalar);
        }
    }

    [Fact]
    public void UncachedDispatchPreservesSpecialDecodingAndAddressUpdates()
    {
        Compare([0x20d8, 0x4e71], 2, 0, wait: 2); // MOVE.L (A0)+,(A0)+
        Compare([0x8141, 0x0001, 0x8181, 0x0002], 2, 0); // PACK and UNPK
        Compare([0x06c0], 1, 0); // RTM is illegal on the 040
        Compare([0x4afc], 1, 0); // ILLEGAL
    }

    [Fact]
    public void WritesToTheHeldLongPreservePrefetchedCounterAndPublishEachStore()
    {
        // Increment the long that holds ADDQ and SUBQ. RAM now encodes a
        // different counter, but the first long was fetched before the write.
        Assert.Equal(12, Compare([0x5290, 0x5380, 0x66fa], 15, 5, operand: Head).MemoryInstructions);
    }

    [Fact]
    public void ResolveOnlyAlignedZeroWaitRealFastLongsInsideTheBackingArray()
    {
        byte real = (byte)M68kJitDirectRamBankKind.RealFast;
        var bytes = new byte[16];
        var map = new M68kJitDirectRamMap(
            [real, real, (byte)M68kJitDirectRamBankKind.PseudoFast, real], [8, 8, 0, 16], [], bytes, 3, true);
        Assert.True(map.TryGetZeroWaitLong(4, out var first));
        BinaryPrimitives.WriteUInt32BigEndian(first, 0xfedcba98u);
        Assert.True(map.TryGetZeroWaitLong(12, out var mirror));
        Assert.Equal(0xfedcba98u, BinaryPrimitives.ReadUInt32BigEndian(mirror));
        foreach (var address in new uint[] { 1, 6, 16, 24, 32, uint.MaxValue })
            Assert.False(map.TryGetZeroWaitLong(address, out _));
        Assert.False(default(M68kJitDirectRamMap).TryGetZeroWaitLong(0, out _));
    }

    private static Boundary Compare(ushort[] code, int count, uint initial, int register = 0,
        int deadline = int.MaxValue, int quantum = int.MaxValue, uint start = Head,
        uint operand = Operand, int wait = 0, bool frequency = false, uint cache = 0)
    {
        (M68040Interpreter Cpu, Bus Bus, Boundary Boundary, int Executed) Run(bool fast)
        {
            var bus = new Bus(wait);
            var cpu = new M68040Interpreter(bus, M68020CpuProfile.Ocs68040Accelerator25Mhz,
                new M68kCpuState(), enableAdvancedFastPath: fast);
            for (int i = 0; i < code.Length; i++)
                BinaryPrimitives.WriteUInt16BigEndian(bus.Bytes.AsSpan((int)start + i * 2), code[i]);
            if (operand != start)
                BinaryPrimitives.WriteUInt32BigEndian(bus.Bytes.AsSpan((int)operand), 0xfffffffd);
            cpu.Reset(start, 0x3000);
            cpu.State.A[0] = operand;
            cpu.State.D[1] = 0x7ffffffd;
            cpu.State.D[2] = 3;
            cpu.State.D[register] = initial;
            cpu.InstructionFrequencyEnabled = frequency;
            if (cache != 0) cpu.Timing.ApplyCacheControl(cache, 0);
            var boundary = new Boundary(quantum);
            int executed = cpu.ExecuteInstructions(count, cpu.State.Cycles + deadline, boundary);
            return (cpu, bus, boundary, executed);
        }

        var expected = Run(false);
        var actual = Run(true);
        var a = expected.Cpu.State;
        var b = actual.Cpu.State;
        Assert.Equal(expected.Executed, actual.Executed);
        Assert.Equal(actual.Executed, actual.Boundary.Scalar + actual.Boundary.Batched);
        Assert.Equal(a.D, b.D);
        Assert.Equal(a.A, b.A);
        Assert.Equal(a.StatusRegister, b.StatusRegister);
        Assert.Equal(a.ProgramCounter, b.ProgramCounter);
        Assert.Equal(a.LastOpcode, b.LastOpcode);
        Assert.Equal(a.LastInstructionProgramCounter, b.LastInstructionProgramCounter);
        Assert.Equal(a.NativeCycles, b.NativeCycles);
        Assert.Equal(a.Cycles, b.Cycles);
        Assert.Equal(a.ExceptionSequence, b.ExceptionSequence);
        Assert.Equal(a.Stopped, b.Stopped);
        Assert.Equal(a.Halted, b.Halted);
        Assert.Equal(expected.Cpu.Timing.LastInstructionTiming, actual.Cpu.Timing.LastInstructionTiming);
        Assert.Equal(expected.Cpu.Timing.BusControllerAvailableNativeCycle, actual.Cpu.Timing.BusControllerAvailableNativeCycle);
        Assert.Equal(expected.Bus.Fetches, actual.Bus.Fetches);
        if (cache == 0) Assert.Equal(0, actual.Bus.HostReads);
        Assert.Equal(expected.Bus.Writes, actual.Bus.Writes);
        Assert.Equal(expected.Bus.Bytes, actual.Bus.Bytes);
        return actual.Boundary;
    }

    private sealed class Boundary(int quantum) : IM68kPureCpuTraceBatchBoundary, IM68kBusAccessTraceBatchBoundary
    {
        public int Scalar;
        public int MemoryInstructions;
        public List<int> Grants { get; } = [];
        public int Batched => Grants.Sum();
        public bool BeforeInstruction() => true;
        public void AfterInstruction(long previous, long current) => Scalar++;
        public bool TryBeginPureCpuTraceBatch(M68kCpuState state, long target, out long granted)
        {
            granted = Math.Min(state.Cycles + quantum, target);
            return quantum > 0;
        }
        public void AfterPureCpuTraceBatch(long previous, long current, int count)
        {
            Assert.Equal(count, current - previous);
            Grants.Add(count);
        }
        public bool TryBeginBusAccessTraceBatch(M68kCpuState state, long target, out long granted)
            => TryBeginPureCpuTraceBatch(state, target, out granted);
        public void AfterBusAccessTraceBatch(long previous, long current, int count)
        {
            MemoryInstructions += count;
            AfterPureCpuTraceBatch(previous, current, count);
        }
    }

    private sealed class Bus(int wait) : IM68kBus, IM68kCodeReader, IM68kFixedPhysicalAddressMap, IM68kJitDirectRamBus
    {
        public byte[] Bytes { get; } = new byte[16384];
        public List<uint> Fetches { get; } = [];
        public List<(uint, uint)> Writes { get; } = [];
        public int HostReads { get; private set; }
        public ushort ReadHostWord(uint a)
        {
            HostReads++;
            return BinaryPrimitives.ReadUInt16BigEndian(Bytes.AsSpan((int)a));
        }
        public byte ReadByte(uint a, ref long cycle, M68kBusAccessKind kind)
        {
            cycle += wait;
            return Bytes[a];
        }
        public ushort ReadWord(uint a, ref long cycle, M68kBusAccessKind kind)
            => BinaryPrimitives.ReadUInt16BigEndian(Bytes.AsSpan((int)a));
        public uint ReadLong(uint a, ref long cycle, M68kBusAccessKind kind)
        {
            if (kind == M68kBusAccessKind.CpuInstructionFetch) Fetches.Add(a);
            else cycle += wait;
            return BinaryPrimitives.ReadUInt32BigEndian(Bytes.AsSpan((int)a));
        }
        public void WriteByte(uint a, byte value, ref long cycle, M68kBusAccessKind kind) => Bytes[a] = value;
        public void WriteWord(uint a, ushort value, ref long cycle, M68kBusAccessKind kind)
            => BinaryPrimitives.WriteUInt16BigEndian(Bytes.AsSpan((int)a), value);
        public void WriteLong(uint a, uint value, ref long cycle, M68kBusAccessKind kind)
        {
            BinaryPrimitives.WriteUInt32BigEndian(Bytes.AsSpan((int)a), value);
            Writes.Add((a, value));
        }
        public void ResetExternalDevices(long cycle) { }
        public bool IsCpuPhysicalAddressMapped(uint a, int bytes, M68kBusAccessKind kind) => true;
        public bool TryGetCpuPhysicalAddressMappedRange(M68kBusAccessKind kind, out uint start, out uint end)
        {
            start = 0;
            end = uint.MaxValue;
            return true;
        }
        public bool TryGetJitDirectRamMap(out M68kJitDirectRamMap map)
        {
            map = new([(byte)M68kJitDirectRamBankKind.RealFast], [0], [], Bytes, 14, wait == 0);
            return true;
        }
        public void CompleteJitDirectRamWrite(uint a, int bytes)
        {
            Assert.Equal(4, bytes);
            Writes.Add((a, BinaryPrimitives.ReadUInt32BigEndian(Bytes.AsSpan((int)a))));
        }
        public void ReplayJitPseudoFastAccesses(ref long cycle, int count, ulong bits) => throw new NotSupportedException();
        public long ReplayJitMove16PseudoFastAccesses(long start, ref long end, uint? source, uint? destination)
            => throw new NotSupportedException();
    }
}
