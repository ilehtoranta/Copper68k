using System.Buffers.Binary;
using Copper68k.Tests.Synthetic;

namespace Copper68k.Tests;

public sealed class M68040AcceleratedMovemTests
{
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void MovemStorePublishesOnlyAValidatedPrivateRange(bool privateRam, bool misaligned, bool rejectSecond)
    {
        const uint code = MovemBus.Code;
        const uint destination = WritableMovemBus.Destination;
        const uint handler = 0x1000;
        uint address = destination + (misaligned ? 2u : 0u);
        var bus = new WritableMovemBus { PrivateRam = privateRam };
        bus.Initialize(code, 0x48D0, 2);      // MOVEM.L D0/D2/A0,(A0)
        bus.Initialize(code + 2, 0x0105, 2);
        bus.Initialize(code + 4, 0x60FA, 2);  // BRA.S code
        bus.Initialize(8, handler, 4);
        bus.Initialize(handler, 0x4E73, 2);
        using var jit = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true);
        jit.Reset(code, 0x7800);
        jit.State.CacheControlRegister = 0x8000;
        jit.State.A[0] = destination;
        var boundary = new Boundary();
        Assert.Equal(300, jit.ExecuteInstructions(300, 10000, boundary));
        Assert.True(jit.GetJitStatistics().CompiledInstructions > 0);

        jit.ResetForBenchmark(code, 0x7800);
        jit.State.CacheControlRegister = 0x8000;
        jit.State.StatusRegister = 0x271A;
        jit.State.D[0] = 0x12345678;
        jit.State.D[2] = 0x89ABCDEF;
        jit.State.A[0] = address;
        for (var i = 0u; i < 16; i += 4)
            bus.Initialize(destination + i, 0, 4);
        bus.Publications.Clear();
        bus.Accesses.Clear();
        if (rejectSecond)
            bus.Deny(address + 4, 4, M68kBusAccessKind.CpuDataWrite);

        Assert.Equal(1, jit.ExecuteInstructions(400, 1, boundary));
        Assert.True(jit.Counters.V2TraceHits > 0);
        Assert.Equal(0x12345678u, bus.Peek(address, 4));
        if (rejectSecond)
        {
            Assert.Empty(bus.Publications);
            Assert.Equal(2, jit.State.LastExceptionVector);
            Assert.Equal(handler, jit.State.ProgramCounter);
            Assert.Equal(0u, bus.Peek(address + 4, 4));
            Assert.Equal(0u, bus.Peek(address + 8, 4));
            return;
        }

        Assert.Equal(0x89ABCDEFu, bus.Peek(address + 4, 4));
        Assert.Equal(address, bus.Peek(address + 8, 4));
        Assert.Equal(address, jit.State.A[0]);
        Assert.Equal(code + 4, jit.State.ProgramCounter);
        Assert.Equal(0x271A, jit.State.StatusRegister);
        Assert.Equal(1, jit.State.Cycles);
        if (privateRam && !misaligned)
        {
            Assert.Equal((destination, 12), Assert.Single(bus.Publications));
            Assert.DoesNotContain(bus.Accesses, access => access.Write);
        }
        else
        {
            Assert.Empty(bus.Publications);
            Assert.Contains(bus.Accesses, access => access.Write);
        }
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public void MovemUsesContiguousRangeOrTransfersEachLong(bool postincrement, int rangeMode)
    {
        var bus = new MovemBus(rangeMode);
        bus.Initialize(MovemBus.Code, 0x2045, 2);     // MOVEA.L D5,A0
        bus.Initialize(MovemBus.Code + 2, postincrement ? 0x4CD8u : 0x4CD0u, 2);
        bus.Initialize(MovemBus.Code + 4, 0x8101, 2); // MOVEM.L memory,D0/A0/A7
        bus.Initialize(MovemBus.Code + 6, 0x60F8, 2); // BRA.S Code
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true,
            enableUncachedFastRamTraces: true);
        cpu.Reset(MovemBus.Code, 0x7800);
        cpu.State.D[5] = MovemBus.Source;

        Assert.Equal(300, cpu.ExecuteInstructions(300, 10000, new Boundary()));
        Assert.True(cpu.GetJitStatistics().CompiledInstructions > 0);
        Assert.True(bus.WholeRangeProbes > 0);
        Assert.Equal(MovemBus.Code, cpu.State.ProgramCounter);
        Assert.Equal(0x12345678u, cpu.State.D[0]);
        Assert.Equal(postincrement ? MovemBus.Source + 12 : 0x9ABCDEF0u, cpu.State.A[0]);
        Assert.Equal(0x6800u, cpu.State.A[7]);
        Assert.Equal(300L, cpu.State.Cycles);
        if (rangeMode == 0)
            Assert.True(bus.ScalarReads < bus.WholeRangeProbes * 3);
        else
            Assert.Equal(bus.WholeRangeProbes * 3, bus.ScalarReads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FaultableMovemRangeRejectsTheActualLongword(bool contiguous)
    {
        const uint handler = 0x1000;
        var bus = new FaultMovemBus(contiguous ? 0 : 1);
        bus.Initialize(MovemBus.Code, 0x2045, 2); // MOVEA.L D5,A0
        bus.Initialize(MovemBus.Code + 2, 0x4cd8, 2);
        bus.Initialize(MovemBus.Code + 4, 0x0007, 2); // MOVEM.L (A0)+,D0-D2
        bus.Initialize(MovemBus.Code + 6, 0x60f8, 2);
        bus.Initialize(8, handler, 4);
        bus.Initialize(handler, 0x4e73, 2);
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true, enableUncachedFastRamTraces: true);
        cpu.Reset(MovemBus.Code, 0x7800);
        cpu.State.D[5] = MovemBus.Source;
        Assert.Equal(300, cpu.ExecuteInstructions(300, 10000, new Boundary()));
        Assert.True(cpu.GetJitStatistics().CompiledInstructions > 0);

        cpu.ResetForBenchmark(MovemBus.Code, 0x7800);
        cpu.State.D[0] = 0;
        cpu.State.D[1] = 0xaaaaaaaa;
        cpu.State.D[2] = 0xbbbbbbbb;
        cpu.State.D[5] = MovemBus.Source;
        var scalarReads = bus.ScalarReads;
        var v2Hits = cpu.Counters.V2TraceHits;
        var fallbacks = cpu.Counters.FallbackInstructions;
        bus.RejectAddress = MovemBus.Source + 4;

        Assert.Equal(2, cpu.ExecuteInstructions(2, 10000, new Boundary()));

        Assert.True(cpu.Counters.V2TraceHits > v2Hits);
        Assert.Equal(fallbacks, cpu.Counters.FallbackInstructions);
        Assert.Equal((MovemBus.Source + 4, 4), Assert.Single(bus.Rejected));
        Assert.Equal(handler, cpu.State.ProgramCounter);
        Assert.Equal(2, cpu.State.LastExceptionVector);
        Assert.Equal(scalarReads + 1, bus.ScalarReads);
        Assert.Equal(0x12345678u, cpu.State.D[0]);
        Assert.Equal(0xaaaaaaaau, cpu.State.D[1]);
        Assert.Equal(0xbbbbbbbbu, cpu.State.D[2]);
        Assert.Equal(MovemBus.Source, cpu.State.A[0]);
        var frame = cpu.State.A[7];
        Assert.Equal(0x7008u, bus.Peek(frame + 6, 2));
        Assert.Equal(MovemBus.Code + 2, bus.Peek(frame + 2, 4));
        Assert.Equal(MovemBus.Source, bus.Peek(frame + 8, 4));
        Assert.Equal(0x1105u, bus.Peek(frame + 12, 2));
        Assert.Equal(MovemBus.Source + 4, bus.Peek(frame + 20, 4));
        Assert.Equal(1, cpu.ExecuteInstructions(1, 10000, new Boundary())); // RTE
        Assert.Equal(MovemBus.Code + 2, cpu.State.ProgramCounter);
        Assert.Equal(1, cpu.ExecuteInstructions(1, 10000, new Boundary())); // Continue MOVEM.
        Assert.Equal(0x9abcdef0u, cpu.State.D[1]);
        Assert.Equal(0x6800u, cpu.State.D[2]);
        Assert.Equal(MovemBus.Source + 12, cpu.State.A[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DirectMovemReportsTheRejectedPhysicalTransfer(bool split)
    {
        const uint handler = 0x1000;
        uint operand = MovemBus.Source + (split ? 2u : 0u);
        var bus = new StableMovemBus(operand);
        bus.Initialize(MovemBus.Code, 0x2045, 2); // MOVEA.L D5,A0
        bus.Initialize(MovemBus.Code + 2, 0x4cd8, 2);
        bus.Initialize(MovemBus.Code + 4, 0x0007, 2); // MOVEM.L (A0)+,D0-D2
        bus.Initialize(MovemBus.Code + 6, 0x60f8, 2);
        bus.Initialize(8, handler, 4);
        bus.Initialize(handler, 0x4e73, 2);
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true, enableUncachedFastRamTraces: true);
        cpu.Reset(MovemBus.Code, 0x7800);
        cpu.State.D[5] = operand;
        Assert.Equal(300, cpu.ExecuteInstructions(300, 10000, new Boundary()));
        Assert.True(cpu.GetJitStatistics().CompiledInstructions > 0);

        cpu.ResetForBenchmark(MovemBus.Code, 0x7800);
        cpu.State.D[0] = 0;
        cpu.State.D[1] = 0xaaaaaaaa;
        cpu.State.D[2] = 0xbbbbbbbb;
        cpu.State.D[5] = operand;
        bus.Accesses.Clear();
        var scalarReads = bus.ScalarReads;
        bus.Deny(operand + (split ? 6u : 4u), split ? 2 : 4, M68kBusAccessKind.CpuDataRead);

        Assert.Equal(2, cpu.ExecuteInstructions(2, 10000, new Boundary()));
        Assert.Equal(2, cpu.State.LastExceptionVector);
        Assert.Equal(handler, cpu.State.ProgramCounter);
        Assert.Equal(0x12345678u, cpu.State.D[0]);
        Assert.Equal(0xaaaaaaaau, cpu.State.D[1]);
        Assert.Equal(0xbbbbbbbbu, cpu.State.D[2]);
        Assert.Equal(operand, cpu.State.A[0]);
        Assert.Equal(operand, bus.Peek(cpu.State.A[7] + 8, 4));
        Assert.Equal(operand + 4, bus.Peek(cpu.State.A[7] + 20, 4));
        var reads = bus.Accesses.Where(a => !a.Write && unchecked(a.Address - operand) < 12)
            .Select(a => (a.Address, a.Width));
        if (split)
            Assert.Equal(new[] { (operand, 2), (operand + 2, 2), (operand + 4, 2) }, reads);
        else
            Assert.Equal(1, reads.Count() + bus.ScalarReads - scalarReads);
    }

    [Theory]
    [InlineData(M68kBusAccessKind.CpuDataRead, false)]
    [InlineData(M68kBusAccessKind.CpuDataRead, true)]
    [InlineData(M68kBusAccessKind.CpuDataWrite, false)]
    [InlineData(M68kBusAccessKind.CpuDataWrite, true)]
    public void DirectMove16PreservesABusFaultOnAnIndividualLongword(M68kBusAccessKind kind, bool enableV2)
    {
        const uint handler = 0x1000;
        const uint source = MovemBus.Source;
        const uint destination = Move16Bus.Destination;
        uint[] values = [0x01020304, 0x11223344, 0x55667788, 0x99aabbcc];
        var bus = new Move16Bus();
        ushort[] loop = [0x41f9, (ushort)(source >> 16), 4, 0x43f9, (ushort)(destination >> 16),
            (ushort)((destination & 0xffff) + 8), 0xf620, 0x9000, 0x60ee];
        for (int i = 0; i < loop.Length; i++)
            bus.Initialize(MovemBus.Code + (uint)i * 2, loop[i], 2);
        for (int i = 0; i < values.Length; i++)
            bus.SeedLong(source + (uint)i * 4, values[i]);
        bus.Initialize(8, handler, 4);
        bus.Initialize(handler, 0x4e73, 2);
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2, M68040Move16CopyStrategy.UInt32);
        cpu.Reset(MovemBus.Code, 0x7800);
        cpu.State.CacheControlRegister = 0x8000;
        Assert.Equal(800, cpu.ExecuteInstructions(800, 10000, new Boundary()));
        Assert.True(cpu.Counters.M68040Move16DirectCopies > 0);

        cpu.ResetForBenchmark(MovemBus.Code, 0x7800);
        cpu.State.CacheControlRegister = 0x8000;
        for (uint offset = 0; offset < 16; offset += 4)
            bus.SeedLong(destination + offset, 0);
        bus.Accesses.Clear();
        bool readFault = kind == M68kBusAccessKind.CpuDataRead;
        bus.Deny(readFault ? source + 8 : destination + 12, 4, kind);

        Assert.Equal(3, cpu.ExecuteInstructions(3, 10000, new Boundary()));
        Assert.Equal(2, cpu.State.LastExceptionVector);
        Assert.Equal(handler, cpu.State.ProgramCounter);
        uint frame = cpu.State.A[7];
        Assert.Equal(0x7008u, bus.Peek(frame + 6, 2));
        Assert.Equal(readFault ? source : destination, bus.Peek(frame + 20, 4));
        Assert.Equal(MovemBus.Code + (readFault ? 12 : 16), bus.Peek(frame + 2, 4));
        Assert.Equal(readFault ? source + 4 : source + 20, cpu.State.A[0]);
        Assert.Equal(readFault ? destination + 8 : destination + 24, cpu.State.A[1]);
        var readAddresses = bus.Accesses.Where(a => !a.Write && unchecked(a.Address - source) < 16).Select(a => a.Address);
        Assert.Equal(readFault ? [source + 4] : new[] { source + 4, source + 8, source + 12, source }, readAddresses);
        var writes = bus.Accesses.Where(a => a.Write && unchecked(a.Address - destination) < 16);
        if (readFault)
            Assert.Empty(writes);
        else
        {
            var write = Assert.Single(writes);
            Assert.Equal((destination + 8, 4, values[2]), (write.Address, write.Width, write.Value));
            Assert.Equal(values, Enumerable.Range(0, 4).Select(i => bus.Peek(frame + 44 + (uint)i * 4, 4)));
        }
        Assert.Equal(readFault ? 0u : values[2], bus.Peek(destination + 8, 4));
        Assert.Equal(0u, bus.Peek(destination + 12, 4));
    }

    [Theory]
    [InlineData(0x1FCu, true)]
    [InlineData(0x200u, false)]
    [InlineData(0x10000u, false)]
    public void CompiledDirectLongReadHonorsBankAndBackingBounds(uint offset, bool direct)
    {
        const uint code = MovemBus.Code;
        const uint value = 0xA1B2C3D4;
        var address = MovemBus.Source + offset;
        var bus = new Move16Bus();
        bus.Initialize(code, 0x2010, 2);      // MOVE.L (A0),D0
        bus.Initialize(code + 2, 0x60FC, 2);  // BRA.S code
        if (direct)
            bus.SeedLong(address, value);
        else
            bus.Initialize(address, value, 4);

        using var jit = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true);
        jit.Reset(code, 0x7800);
        jit.State.CacheControlRegister = 0x8000;
        jit.State.A[0] = address;
        var boundary = new Boundary();
        Assert.Equal(300, jit.ExecuteInstructions(300, 10000, boundary));
        jit.ResetForBenchmark(code, 0x7800);
        jit.State.CacheControlRegister = 0x8000;
        jit.State.A[0] = address;
        Assert.Equal(1, jit.ExecuteInstructions(200, 1, boundary));
        Assert.Equal(1, jit.GetJitStatistics().CompiledInstructions);
        Assert.Equal(direct ? 1 : 0, jit.Counters.M68040DirectRealFastReads);
        Assert.Equal(direct ? 0 : 1, jit.Counters.M68040DirectRamReadMisses);
        Assert.Equal(value, jit.State.D[0]);
        Assert.Equal(code + 2, jit.State.ProgramCounter);
        Assert.Equal(1, jit.State.Cycles);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void DirectRamCallAndReturnChainRespectsInstructionCutoffs(bool absolute, bool directStack)
    {
        const uint code = MovemBus.Code;
        uint stack = directStack ? 0x200u : 0x00700000u;
        var jitBus = new Move16Bus(directStack);
        var scalarBus = new Move16Bus(directStack);
        foreach (var bus in new[] { jitBus, scalarBus })
        {
            if (absolute)
            {
                bus.Initialize(code, 0x4EB9, 2); // JSR absolute long
                bus.Initialize(code + 2, code + 0x40, 4);
            }
            else
                bus.Initialize(code, 0x613E, 2); // BSR.S
            var after = absolute ? 6u : 2u;
            bus.Initialize(code + after, 0x5280, 2);
            bus.Initialize(code + after + 2, absolute ? 0x60F6u : 0x60FAu, 2);
            bus.Initialize(code + 0x40, 0x5481, 2);
            bus.Initialize(code + 0x42, 0x4E75, 2);
        }
        using var jit = M68kJitCore.CreateM68040ForTesting(jitBus, enableV2: true);
        var scalar = new M68040Interpreter(scalarBus, M68020CpuProfile.Ocs68040JitMaxSpeed);
        var boundary = new Boundary();
        jit.Reset(code, stack);
        jit.State.CacheControlRegister = 0x8000;
        Assert.Equal(5000, jit.ExecuteInstructions(5000, long.MaxValue, boundary));
        for (var steps = 1; steps <= 5; steps++)
        {
            jit.ResetForBenchmark(code, stack);
            scalar.Reset(code, stack);
            jit.State.CacheControlRegister = scalar.State.CacheControlRegister = 0x8000;
            for (var i = 0; i < steps; i++)
                scalar.ExecuteInstruction();
            Assert.Equal(steps, jit.ExecuteInstructions(steps, long.MaxValue, boundary));
            Assert.Equal(scalar.State.ProgramCounter, jit.State.ProgramCounter);
            Assert.Equal(scalar.State.LastOpcode, jit.State.LastOpcode);
            Assert.Equal(scalar.State.Cycles, jit.State.Cycles);
            Assert.Equal(scalar.State.StatusRegister, jit.State.StatusRegister);
            Assert.Equal(scalar.State.D, jit.State.D);
            Assert.Equal(scalar.State.A, jit.State.A);
            Assert.Equal(scalarBus.ReadHostWord(stack - 4), jitBus.ReadHostWord(stack - 4));
            Assert.Equal(scalarBus.ReadHostWord(stack - 2), jitBus.ReadHostWord(stack - 2));
            Assert.Equal(scalar.State.SupervisorStackPointer, jit.State.SupervisorStackPointer);
            if (steps == 5)
            {
                Assert.True(jit.Counters.V2TraceHandoffExecutions > 0);
                if (directStack)
                {
                    Assert.True(jit.Counters.M68040DirectRealFastReads > 0);
                    Assert.True(jit.Counters.M68040DirectRealFastWrites > 0);
                }
            }
        }

        // A newly compiled caller must not reach the previous callee via
        // an edge cached before the reset.
        jitBus.Initialize(code + 0x40, 0x5681, 2); // ADDQ.L #3,D1
        jit.Reset(code, stack);
        jit.State.CacheControlRegister = 0x8000;
        jit.State.D[1] = 0;
        Assert.Equal(5000, jit.ExecuteInstructions(5000, long.MaxValue, boundary));
        Assert.Equal(3000u, jit.State.D[1]);
    }

    [Theory]
    [InlineData(0x1080, 0x1210, 1)]
    [InlineData(0x3080, 0x3210, 2)]
    [InlineData(0x2080, 0x2210, 4)]
    public void DirectRamTransfersAtBackingStoreLimitMatchInterpreter(int store, int load, int width)
    {
        const uint code = MovemBus.Code, stack = 0x700000;
        var jitBus = new Move16Bus(directStack: true);
        var scalarBus = new Move16Bus(directStack: true);
        foreach (var bus in new[] { jitBus, scalarBus })
        {
            bus.Initialize(code, (uint)store, 2);      // MOVE D0,(A0)
            bus.Initialize(code + 2, (uint)load, 2);   // MOVE (A0),D1
            bus.Initialize(code + 4, 0x60FA, 2);
        }
        using var jit = M68kJitCore.CreateM68040ForTesting(jitBus, enableV2: true);
        var scalar = new M68040Interpreter(scalarBus, M68020CpuProfile.Ocs68040JitMaxSpeed);
        var boundary = new Boundary();
        jit.Reset(code, stack);
        jit.State.CacheControlRegister = 0x8000;
        jit.State.A[0] = 0x100;
        Assert.Equal(3000, jit.ExecuteInstructions(3000, long.MaxValue, boundary));
        foreach (var address in new[] { 0x200u - (uint)width, 0x200u, 0x1FFu })
        {
            jit.ResetForBenchmark(code, stack);
            scalar.Reset(code, stack);
            foreach (var state in new[] { scalar.State, jit.State })
            {
                state.CacheControlRegister = 0x8000;
                state.A[0] = address;
                state.D[0] = 0x89ABCDEF;
                state.D[1] = 0x12345678;
            }
            scalar.ExecuteInstruction();
            scalar.ExecuteInstruction();
            Assert.Equal(2, jit.ExecuteInstructions(10, 2, boundary));
            Assert.Equal(scalar.State.D, jit.State.D);
            Assert.Equal(scalar.State.StatusRegister, jit.State.StatusRegister);
            Assert.Equal(scalar.State.ProgramCounter, jit.State.ProgramCounter);
            Assert.Equal(scalar.State.Cycles, jit.State.Cycles);
            for (uint offset = 0x1FC; offset < 0x204; offset += 2)
                Assert.Equal(scalarBus.ReadHostWord(offset), jitBus.ReadHostWord(offset));
            var fits = address == 0x200u - (uint)width;
            Assert.Equal(fits, jit.Counters.M68040DirectRealFastReads > 0);
            Assert.Equal(fits, jit.Counters.M68040DirectRealFastWrites > 0);
        }
    }

    [Fact]
    public void MirroredBankUsesBackingOffsetButPublishesPhysicalWriteAddress()
    {
        const uint code = MovemBus.Code, stack = 0x700000;
        var bus = new Move16Bus(directStack: true, mirrored: true);
        bus.Initialize(code, 0x2080, 2);      // MOVE.L D0,(A0)
        bus.Initialize(code + 2, 0x2211, 2);  // MOVE.L (A1),D1
        bus.Initialize(code + 4, 0x2412, 2);  // MOVE.L (A2),D2
        bus.Initialize(code + 6, 0x60F8, 2);
        using var jit = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true);
        var boundary = new Boundary();
        jit.Reset(code, stack);
        jit.State.CacheControlRegister = 0x8000;
        Assert.Equal(4000, jit.ExecuteInstructions(4000, long.MaxValue, boundary));
        jit.ResetForBenchmark(code, stack);
        jit.State.CacheControlRegister = 0x8000;
        bus.SeedLong(0x2FC, 0x12345678);
        jit.State.D[0] = 0x89ABCDEF;
        jit.State.A[0] = 0x1FC;
        jit.State.A[1] = 0xFC;
        jit.State.A[2] = 0x2FC;
        Assert.Equal(3, jit.ExecuteInstructions(3, long.MaxValue, boundary));
        Assert.Equal(0x89ABCDEFu, jit.State.D[1]);
        Assert.Equal(0x12345678u, jit.State.D[2]);
        Assert.Equal(0x89AB, bus.ReadHostWord(0x1FC));
        Assert.Equal(0xCDEF, bus.ReadHostWord(0x1FE));
        Assert.Equal(1, jit.Counters.M68040DirectRealFastWrites);
        Assert.Equal(2, jit.Counters.M68040DirectRealFastReads);
    }

    [Theory]
    [InlineData(false, 0x200u, 4)]
    [InlineData(true, 0x200u, 4)]
    // At 0xfc the MOVEM spans two code pages. Only LINK/UNLK can use the window.
    [InlineData(true, 0x114u, 1)]
    public void DirectStackMovemHonorsBaseAliasesAndPublishesTheWholeSave(bool linear, uint stack, int direct)
    {
        const uint code = MovemBus.Code;
        var bus = new Move16Bus(directStack: true, linear: linear);
        // LINK A6,#-8 / MOVEM.L D0/A6/A7,-(A7) / MOVEQ #0,D0 /
        // MOVEM.L (A7)+,D0/A6/A7 / UNLK A6 / BRA.S back
        ushort[] words = [0x4E56, 0xFFF8, 0x48E7, 0x8003, 0x7000, 0x4CDF, 0xC001, 0x4E5E, 0x60EE];
        for (int i = 0; i < words.Length; i++)
            bus.Initialize(code + 2u * (uint)i, words[i], 2);
        using var jit = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true);
        var boundary = new Boundary();
        jit.Reset(code, stack);
        jit.State.CacheControlRegister = 0x8000;
        Assert.Equal(3000, jit.ExecuteInstructions(3000, long.MaxValue, boundary));
        jit.ResetForBenchmark(code, stack);
        jit.State.CacheControlRegister = 0x8000;
        jit.State.D[0] = 0xABCDEF12;
        jit.State.A[6] = 0x12345678;
        Assert.Equal(2, jit.ExecuteInstructions(2, long.MaxValue, boundary));
        Assert.Equal(stack - 24, jit.State.A[7]);
        Assert.Equal(0xABCDEF12u, bus.Peek(stack - 24, 4));
        Assert.Equal(stack - 4, bus.Peek(stack - 20, 4));
        Assert.Equal(stack - 16, bus.Peek(stack - 16, 4));
        Assert.Equal(3, jit.ExecuteInstructions(3, long.MaxValue, boundary));
        Assert.Equal(stack, jit.State.A[7]);
        Assert.Equal(0x12345678u, jit.State.A[6]);
        Assert.Equal(0xABCDEF12u, jit.State.D[0]);
        Assert.Equal(0, jit.GetJitStatistics().FallbackInstructions);
        Assert.Equal(direct, jit.Counters.M68040DirectRealFastWrites);
        Assert.Equal(direct, jit.Counters.M68040DirectRealFastReads);
    }

    private sealed class Boundary : IM68kBusAccessTraceBatchBoundary, IM68kPureCpuTraceBatchBoundary
    {
        public bool BeforeInstruction() => true;
        public void AfterInstruction(long previous, long current) { }

        public bool TryBeginBusAccessTraceBatch(M68kCpuState state, long target, out long batchTarget)
        {
            batchTarget = target;
            return true;
        }

        public void AfterBusAccessTraceBatch(long previous, long current, int count) { }

        public bool TryBeginPureCpuTraceBatch(M68kCpuState state, long target, out long batchTarget)
            => TryBeginBusAccessTraceBatch(state, target, out batchTarget);

        public void AfterPureCpuTraceBatch(long previous, long current, int count) { }
    }

    private class MovemBus : SparseRecordingBus, IM68kCodeReader, IM68kJitBus, IM68kJitFastMemoryBus
    {
        internal const uint Code = 0x00500000;
        internal const uint Source = 0x00600000;
        private readonly int _rangeMode;
        private readonly byte[] _data = new byte[12];

        private readonly uint _operand;

        internal MovemBus(int rangeMode, uint operand = Source)
        {
            _rangeMode = rangeMode;
            _operand = operand;
            BinaryPrimitives.WriteUInt32BigEndian(_data.AsSpan(0, 4), 0x12345678);
            BinaryPrimitives.WriteUInt32BigEndian(_data.AsSpan(4, 4), 0x9ABCDEF0);
            BinaryPrimitives.WriteUInt32BigEndian(_data.AsSpan(8, 4), 0x6800);
            for (int i = 0; i < _data.Length; i++)
                Initialize(_operand + (uint)i, _data[i], 1);
        }

        public int WholeRangeProbes { get; private set; }
        public int ScalarReads { get; private set; }
        public event Action<uint, int>? JitCodeRangeWritten { add { } remove { } }
        public bool IsJitCodeAddress(uint address, int count, M68kBusAccessKind kind)
            => address >= Code && (ulong)address + (uint)count <= Code + 0x100;
        public bool IsJitReadOnlyCodeAddress(uint address, int count, M68kBusAccessKind kind) => false;
        public ushort ReadHostWord(uint address) => (ushort)Peek(address, 2);
        public ushort ReadJitCodeWord(uint address) => ReadHostWord(address);
        public uint GetJitCodePageGeneration(uint address) => 0;
        public bool JitCodeRangeGenerationMatches(uint address, int count, uint first, uint last)
            => first == 0 && last == 0;
        public bool TryCaptureJitCodeSnapshot(uint address, int count, out M68kJitCodeSnapshot snapshot)
        {
            snapshot = default;
            return false;
        }

        public bool TryReadJitZeroWaitMemory(uint address, M68kOperandSize size, out uint value)
        {
            value = 0;
            if (size != M68kOperandSize.Long || address < _operand || address > _operand + 8)
                return false;
            ScalarReads++;
            value = BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan((int)(address - _operand), 4));
            return true;
        }

        public bool TryWriteJitZeroWaitMemory(uint address, uint value, M68kOperandSize size) => false;

        public bool TryGetJitZeroWaitReadMemory(uint address, int count, out byte[] memory, out int offset,
            out M68kJitMemoryKind kind)
        {
            memory = _data;
            offset = _rangeMode == 2 ? 1 : 0;
            kind = M68kJitMemoryKind.FastRam;
            if (address != _operand || count != _data.Length)
                return false;
            WholeRangeProbes++;
            return _rangeMode != 1;
        }

        public bool TryGetJitZeroWaitWriteMemory(uint address, int count, out byte[] memory, out int offset,
            out M68kJitMemoryKind kind)
        {
            memory = [];
            offset = 0;
            kind = M68kJitMemoryKind.FastRam;
            return false;
        }

        public virtual bool TryGetJitUnwatchedFastRam(uint address, int count, out byte[] memory, out int offset)
        {
            memory = [];
            offset = 0;
            return false;
        }

        public virtual void CompleteJitZeroWaitWrite(uint address, int count) { }
    }

    private class StableMovemBus(uint operand = MovemBus.Source) : MovemBus(0, operand), IM68kStablePhysicalAddressMap
    {
        private (uint Address, int Width, M68kBusAccessKind Kind)? _denied;
        public uint CpuPhysicalAddressMapGeneration { get; private set; }

        internal void Deny(uint address, int width, M68kBusAccessKind kind)
        {
            _denied = (address, width, kind);
            CpuPhysicalAddressMapGeneration++;
        }

        public bool IsCpuPhysicalAddressMapped(uint address, int count, M68kBusAccessKind kind)
            => _denied is not { } denied || kind != denied.Kind || unchecked(denied.Address - address) >= (uint)count ||
                (count != denied.Width && count < 256);
    }

    private sealed class WritableMovemBus : StableMovemBus
    {
        internal const uint Destination = Source + 0x100;
        private readonly byte[] _private = new byte[12];
        internal readonly List<(uint Address, int Count)> Publications = [];
        internal bool PrivateRam { get; set; }

        public override bool TryGetJitUnwatchedFastRam(uint address, int count, out byte[] memory, out int offset)
        {
            memory = _private;
            offset = 0;
            return PrivateRam && address == Destination && count == _private.Length;
        }

        public override void CompleteJitZeroWaitWrite(uint address, int count)
        {
            Publications.Add((address, count));
            for (var i = 0; i < count; i++)
                Initialize(address + (uint)i, _private[i], 1);
        }
    }

    private sealed class Move16Bus(bool directStack = false, bool mirrored = false, bool linear = false)
        : StableMovemBus, IM68kBus, IM68kJitDirectRamBus
    {
        internal const uint Destination = Source + 0x100;
        private readonly byte[] _ram = new byte[0x200];
        private readonly uint _ramBase = directStack ? 0 : Source;

        private int Offset(uint address) => mirrored && address >= 0x100
            ? (int)address - 0x100 : unchecked((int)(address - _ramBase));

        internal void SeedLong(uint address, uint value)
        {
            BinaryPrimitives.WriteUInt32BigEndian(_ram.AsSpan(Offset(address), 4), value);
            Initialize(address, value, 4);
        }

        bool IM68kJitDirectRamBus.TryGetJitDirectRamMap(out M68kJitDirectRamMap map)
        {
            if (linear)
            {
                const byte ram = (byte)M68kJitDirectRamBankKind.RealFast;
                map = new([ram, ram], [0, 0x100], [], _ram, 8, realFastIsZeroWait: true);
                return true;
            }
            if (mirrored)
            {
                const byte ram = (byte)M68kJitDirectRamBankKind.RealFast;
                map = new([ram, ram, ram], [0, 0, 0x100], [], _ram, 8, realFastIsZeroWait: true);
                return true;
            }
            const int bankShift = 16;
            int bank = (int)(_ramBase >> bankShift);
            var kinds = new byte[bank + 1];
            kinds[bank] = (byte)M68kJitDirectRamBankKind.RealFast;
            map = new(kinds, new int[kinds.Length], [], _ram, bankShift, realFastIsZeroWait: true);
            return true;
        }

        void IM68kBus.WriteLong(uint address, uint value, ref long cycle, M68kBusAccessKind kind)
        {
            base.WriteLong(address, value, ref cycle, kind);
            if ((uint)Offset(address) <= (uint)_ram.Length - 4)
                BinaryPrimitives.WriteUInt32BigEndian(_ram.AsSpan(Offset(address), 4), value);
        }

        public void CompleteJitDirectRamWrite(uint address, int count)
        {
            for (int i = 0; i < count; i++)
                Initialize(address + (uint)i, _ram[Offset(address + (uint)i)], 1);
        }

        public void ReplayJitPseudoFastAccesses(ref long cycle, int accessCount, ulong longAccessBits)
            => throw new InvalidOperationException("This bus exposes only Real Fast RAM.");

        public long ReplayJitMove16PseudoFastAccesses(long requestCycle, ref long retireCycle,
            uint? sourceAddress, uint? destinationAddress)
            => throw new InvalidOperationException("This bus exposes only Real Fast RAM.");
    }

    private sealed class FaultMovemBus(int rangeMode) : MovemBus(rangeMode), IM68kPhysicalAddressMap
    {
        public uint? RejectAddress { get; set; }
        public List<(uint Address, int Width)> Rejected { get; } = [];

        public bool IsCpuPhysicalAddressMapped(uint address, int count, M68kBusAccessKind kind)
        {
            if (kind != M68kBusAccessKind.CpuDataRead || RejectAddress is not uint rejected ||
                unchecked(rejected - address) >= (uint)count)
                return true;

            RejectAddress = null;
            Rejected.Add((address, count));
            return false;
        }
    }
}
