using System.Reflection;
using Copper68k.Tests.Synthetic;

namespace Copper68k.Tests;

public sealed class M68040UncachedJitTests
{
    [Fact]
    public void CheckpointRestoresPromotionHitsOnRecompiledTrace()
    {
        const uint code = 0x00500000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, 0x5280, 2); // ADDQ.L #1,D0
        bus.Initialize(code + 2, 0x60FC, 2); // BRA.S back
        using var source = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true);
        source.Reset(code, 0x00700000);
        source.State.CacheControlRegister = 0x8000;
        Assert.Equal(3000, source.ExecuteInstructions(3000, long.MaxValue, new Boundary()));

        static object Trace(M68kJitCore core, uint root)
        {
            var field = typeof(M68kJitCore).GetField("_traces", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var traces = (System.Collections.IDictionary)field.GetValue(core)!;
            return traces[root]!;
        }

        var original = Trace(source, code);
        var hits = original.GetType().GetProperty("PromotionHits")!;
        hits.SetValue(original, 4095);
        var image = M68kCheckpoint.Capture(source);
        using var target = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true);
        target.Reset(code, 0x00700000);
        M68kCheckpoint.Restore(target, image);
        var restored = Trace(target, code);
        Assert.NotSame(original, restored);
        Assert.Equal(4095, (int)hits.GetValue(restored)!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScalarFaultExitPreservesRetiredPrefixAtEitherMemoryAccess(bool faultOnWrite)
    {
        const uint code = 0x00500000, source = 0x2000, destination = 0x3000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, 0x72ff, 2);      // MOVEQ #-1,D1
        bus.Initialize(code + 2, 0x2018, 2);  // MOVE.L (A0)+,D0
        bus.Initialize(code + 4, 0x2280, 2);  // MOVE.L D0,(A1)
        bus.Initialize(code + 6, 0x7405, 2);  // MOVEQ #5,D2
        bus.Initialize(source, 0, 4);
        bus.Initialize(destination, 0xaaaaaaaa, 4);
        var instructions = new M68kDecodedInstruction[4];
        for (int i = 0; i < instructions.Length; i++)
            Assert.True(M68kDecoder.TryDecode(bus, code + 2u * (uint)i, out instructions[i], out _, M68kJitCpuModel.M68040));
        var trace = CompileV2ForTest(code, instructions, "Tier0", pureCpu: false);
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true, enableUncachedFastRamTraces: true);
        cpu.Reset(code, 0x7800);
        cpu.State.A[0] = source;
        cpu.State.A[1] = destination;
        cpu.State.D[0] = 123;
        cpu.State.StatusRegister = 0x2710;
        var fault = new M68040MmuFaultException(new(faultOnWrite ? destination : source,
            faultOnWrite ? M68kBusAccessKind.CpuDataWrite : M68kBusAccessKind.CpuDataRead, faultOnWrite, 0x400));
        int transfers = 0;
        bus.OnLongTransfer = () =>
        {
            if (++transfers == (faultOnWrite ? 2 : 1))
                throw fault;
        };

        var exception = Assert.Throws<TargetInvocationException>(() => trace.DynamicInvoke(cpu, 4, 1000L, new Boundary()));
        Assert.Same(fault, exception.InnerException);
        Assert.Equal(faultOnWrite ? 2 : 1, fault.CompiledInstructionsBeforeFault);
        Assert.Equal(code + (faultOnWrite ? 4u : 2u), cpu.State.LastInstructionProgramCounter);
        Assert.Equal(faultOnWrite ? 0x2280 : 0x2018, cpu.State.LastOpcode);
        Assert.Equal(source + (faultOnWrite ? 4u : 0u), cpu.State.A[0]);
        Assert.Equal(faultOnWrite ? 0u : 123u, cpu.State.D[0]);
        Assert.Equal(uint.MaxValue, cpu.State.D[1]);
        Assert.Equal(0u, cpu.State.D[2]);
        Assert.Equal(faultOnWrite ? 0x2714 : 0x2718, cpu.State.StatusRegister);
        Assert.Equal(0xaaaaaaaau, bus.Peek(destination, 4));
    }

    [Theory]
    [InlineData(0xc210, 0x80u, 1, 0xaa55f080u, 0)]   // AND.B (A0),D1
    [InlineData(0x8298, 0x01000005u, 4, 0xab55f0f5u, 4)] // OR.L (A0)+,D1
    [InlineData(0xc268, 0x8001u, 2, 0xaa558000u, 0)]  // AND.W 30(A0),D1
    [InlineData(0x8218, 0x0fu, 1, 0xaa55f0ffu, 1)]    // OR.B (A0)+,D1
    [InlineData(0xc290, 0u, 4, 0u, 0)]                // AND.L (A0),D1
    [InlineData(0x8260, 0x070fu, 2, 0xaa55f7ffu, -2)] // OR.W -(A0),D1
    public void LogicalMemorySourceEntersProtectedReadWithEmptyEvaluationStack(
        ushort opcode, uint operand, int size, uint expected, int delta)
    {
        const uint code = 0x00500000, data = 0x00002000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, opcode, 2);
        bus.Initialize(code + 2, 30, 2);
        bus.Initialize(opcode == 0xc268 ? data + 30 : delta < 0 ? data - 2 : data, operand, size);
        Assert.True(M68kDecoder.TryDecode(bus, code, out var decoded, out _, M68kJitCpuModel.M68040));
        var trace = CompileV2ForTest(code, [decoded], "Tier0", pureCpu: false);
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true, enableUncachedFastRamTraces: true);
        cpu.Reset(code, 0x7800);
        cpu.State.D[1] = 0xaa55f0f0;
        cpu.State.A[0] = data;
        cpu.State.StatusRegister = 0x2713;
        Assert.Equal(1, (int)trace.DynamicInvoke(cpu, 1, 1000L, new Boundary())!);
        Assert.Equal(expected, cpu.State.D[1]);
        Assert.Equal((uint)(data + delta), cpu.State.A[0]);
        Assert.Equal(code + (opcode == 0xc268 ? 4u : 2u), cpu.State.ProgramCounter);
        Assert.Equal(expected == 0 ? 0x2714 : 0x2718, cpu.State.StatusRegister);
    }

    [Theory]
    [InlineData(0xD180, 0)] // ADDX.L D0,D0
    [InlineData(0xD181, 0)]
    [InlineData(0x9180, 0)] // SUBX.L D0,D0
    [InlineData(0x9181, 0)]
    [InlineData(0x4A88, 0)] // TST.L A0
    [InlineData(0x4A48, 0)] // TST.W A0
    [InlineData(0x49C0, 0)] // EXTB.L D0
    [InlineData(0xE9C0, 0x1684)] // BFEXTU D0{26:4},D1
    [InlineData(0xE9C0, 0x0507)] // Aliased destination
    [InlineData(0xE9C0, 0x17C2)] // Wrap past bit 31
    [InlineData(0xE9C0, 0x1000)] // Width zero encodes 32
    [InlineData(0xE8C0, 0x0743)] // BFTST D0{29:3}
    [InlineData(0xE8C0, 0x07C2)] // Wrapped field, D0 unchanged
    [InlineData(0xE8C0, 0x0000)] // Entire register
    [InlineData(0x4C01, 0x0800)] // MULS.L D1,D0
    [InlineData(0x4C01, 0x0000)] // MULU.L D1,D0
    [InlineData(0x4C00, 0x0800)] // Square
    [InlineData(0x4C01, 0x0402)] // MULU.L D1,D2:D0
    [InlineData(0x4C01, 0x0C01)] // MULS.L D1,D1:D0
    [InlineData(0x4C01, 0x0400)] // Aliased results
    [InlineData(0x57C0, 0)] // SEQ D0
    [InlineData(0x5DC5, 0)] // SLT D5
    [InlineData(0xE008, 0)] // LSR.B #8,D0
    [InlineData(0xE000, 0)] // ASR.B #8,D0
    [InlineData(0xE248, 0)] // LSR.W #1,D0
    [InlineData(0xE240, 0)] // ASR.W #1,D0
    [InlineData(0xEA88, 0)] // LSR.L #5,D0
    [InlineData(0xEA80, 0)] // ASR.L #5,D0
    public void CompiledIntegerRegisterFormsMatchInterpreter(int opcode, int extension)
    {
        var extended = opcode is 0xE8C0 or 0xE9C0 or 0x4C01 or 0x4C00;
        CheckIntegerBlock(extended ? [(ushort)opcode, (ushort)extension] : [(ushort)opcode], 1);
    }

    [Fact]
    public void ExtendChainsReadPendingXAndCumulativeZeroAtEveryCutoff()
    {
        // ADDQ.L / ADDX.L / SUBX.L / SEQ / SCS
        CheckIntegerBlock([0x5280, 0xD381, 0x9181, 0x57C5, 0x55C5], 5);
        CheckIntegerBlock([0x4281, 0x9181, 0xD380, 0x57C5], 4);
    }

    [Fact]
    public void CarryChainsPreserveStickyZeroAndAliasingAtEveryCutoff()
    {
        CheckIntegerBlock([0xD080, 0xD381, 0xD180, 0xD381, 0x57C5], 5);
        CheckIntegerBlock([0x9181, 0x9380, 0xD180, 0x9381, 0x55C5], 5);
    }

    [Fact]
    public void SpanShiftCountsPreserveFlagsAtEveryCutoff()
    {
        CheckIntegerBlock([0x2001, 0x760A, 0xE6A0, 0x0280, 0, 0x0FC0, 0x8083], 5);
        CheckIntegerBlock([0x721F, 0xE2A8, 0x5280, 0x57C5], 4);
    }

    [Fact]
    public void DirectSpanShiftRetainsExtendWhenLogicReplacesTheOtherFlags()
    {
        const uint code = 0x00500000;
        var bus = new WritableCodeBus();
        // MOVEQ #10,D3 / ASR.L D3,D0 / MOVEQ #0,D3. The last MOVEQ
        // replaces NZVC, leaving X from bit 9 of the original D0.
        ushort[] words = [0x760A, 0xE6A0, 0x7600];
        var instructions = new M68kDecodedInstruction[words.Length];
        for (int i = 0; i < words.Length; i++)
        {
            uint pc = code + (uint)i * 2;
            bus.Initialize(pc, words[i], 2);
            Assert.True(M68kDecoder.TryDecode(bus, pc, out instructions[i], out _, M68kJitCpuModel.M68040));
        }
        var trace = CompileV2ForTest(code, instructions, "Tier3", pureCpu: false, directRam: true);
        using var jit = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true);
        for (int limit = 1; limit <= 3; limit++)
        {
            jit.Reset(code, 0x00700000);
            jit.State.D[0] = 0x80000200;
            Assert.Equal(limit, (int)trace.DynamicInvoke(jit, limit, 10L, new Boundary())!);
            Assert.Equal(limit == 1 ? 0x80000200u : 0xFFE00000u, jit.State.D[0]);
            Assert.Equal(limit == 3 ? 0u : 10u, jit.State.D[3]);
            Assert.Equal(limit switch { 1 => 0, 2 => 0x19, _ => 0x14 }, jit.State.StatusRegister & 31);
            Assert.Equal(code + 2u * (uint)limit, jit.State.ProgramCounter);
            Assert.Equal(words[limit - 1], jit.State.LastOpcode);
            Assert.Equal((long)limit, jit.State.Cycles);
        }
    }

    [Fact]
    public void ImmediateShiftsReplacePendingArithmeticFlagsAtEveryCutoff()
    {
        // ADDQ.L / ASR.L / SEQ / LSR.B / SCS
        CheckIntegerBlock([0x5280, 0xE480, 0x57C5, 0xE008, 0x55C5], 5);
    }

    [Fact]
    public void RegisterConditionsReadPendingFlagsAndPreserveUpperBytes()
    {
        for (var condition = 0; condition < 16; condition++)
            CheckIntegerBlock([0xB081, (ushort)(0x50C5 | condition << 8)], 2); // CMP.L D1,D0 / Scc D5
    }

    [Fact]
    public void IntegerSequenceMatchesAtEveryCutoff()
    {
        // ADDQ.L sets X, BFEXTU sets NZ, MULS.L sets NZV and SLT reads N/V.
        CheckIntegerBlock([0x5280, 0xE9C0, 0x1684, 0xE9C0, 0x0507, 0x4C01, 0x0800,
            0x5DC5, 0x4A88, 0x57C0, 0x49C0], 8);
    }

    [Theory]
    [InlineData(0x0000)]
    [InlineData(0x0802)]
    [InlineData(0x0405)]
    [InlineData(0x0C05)]
    public void CompiledDivideMatchesOverflowRemainderFlagsAndAliases(ushort extension)
        => CheckIntegerBlock([0x7203, 0x4C41, extension, 0x59C2], 3);

    [Fact]
    public void CompiledWideProductAndDividePreserveHighHalfAndExtend()
        => CheckIntegerBlock([0x7203, 0x4C01, 0x0C04, 0x4C41, 0x0C04, 0x57C5], 4);

    [Fact]
    public void CompiledImmediateProductsPreserveFlagsAndInstructionBoundaries()
        => CheckIntegerBlock([0x4C3C, 0x0C02, 0x6666, 0x6667, 0x4C3C, 0, 0xFFFF, 0xFFFF, 0x59C5], 3);

    [Theory]
    [InlineData(0x4C10, 0x0800)] // MULS.L (A0),D0
    [InlineData(0x4C28, 0x0C02)] // MULS.L (d16,A0),D2:D0
    [InlineData(0x4C39, 0x0402)] // MULU.L (xxx).L,D2:D0
    public void CompiledLongMultiplyReadsTheSourceAfterItsCommandWord(ushort opcode, ushort command)
    {
        const uint code = 0x00500000, data = 0x00600000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, opcode, 2);
        bus.Initialize(code + 2, command, 2);
        bus.Initialize(code + 4, opcode == 0x4C28 ? 0xFFFCu : data, opcode == 0x4C28 ? 2 : 4);
        bus.Initialize(data, 0xFFFFFFFD, 4);
        Assert.True(M68kDecoder.TryDecode(bus, code, out var decoded, out _, M68kJitCpuModel.M68040));
        var trace = CompileV2ForTest(code, [decoded], "Tier0", pureCpu: false);
        using var jit = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true);
        var scalar = new M68040Interpreter(bus, M68020CpuProfile.Ocs68040JitMaxSpeed);
        foreach (IM68kCore cpu in new IM68kCore[] { scalar, jit })
        {
            cpu.Reset(code, 0x00700000);
            cpu.State.A[0] = opcode == 0x4C28 ? data + 4 : data;
            cpu.State.D[0] = 0x70000001;
            cpu.State.StatusRegister = 0x271F;
        }
        scalar.ExecuteInstruction();
        Assert.Equal(1, (int)trace.DynamicInvoke(jit, 1, 1000L, new Boundary())!);
        Assert.Equal(scalar.State.ProgramCounter, jit.State.ProgramCounter);
        Assert.Equal(scalar.State.StatusRegister, jit.State.StatusRegister);
        Assert.Equal(scalar.State.D, jit.State.D);
        Assert.Equal(scalar.State.A, jit.State.A);
    }

    [Fact]
    public void CompiledLongDivisionByZeroExitsBeforeTheFollowingInstruction()
    {
        const uint code = 0x00500000, stack = 0x00700000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, 0x4C41, 2);
        bus.Initialize(code + 2, 0x0802, 2);
        bus.Initialize(code + 4, 0x7001, 2);
        bus.Initialize(5 * 4, code + 0x100, 4);
        Assert.True(M68kDecoder.TryDecode(bus, code, out var div, out _, M68kJitCpuModel.M68040));
        Assert.True(M68kDecoder.TryDecode(bus, code + 4, out var next, out _, M68kJitCpuModel.M68040));
        var trace = CompileV2ForTest(code, [div, next], "Tier0", pureCpu: false);
        using var jit = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true);
        jit.Reset(code, stack);
        jit.State.StatusRegister = 0x271F;
        Assert.Equal(1, (int)trace.DynamicInvoke(jit, 2, 1000L, new Boundary())!);
        Assert.Equal(code + 0x100, jit.State.ProgramCounter);
        Assert.Equal(5, jit.State.LastExceptionVector);
        Assert.Equal(code + 4, bus.Peek(jit.State.A[7] + 2, 4));
        Assert.Equal(0u, jit.State.D[0]);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    public void CompiledStackFramePreservesTimedTransfersAndStackAlias(int register)
    {
        const uint code = 0x00500000, stack = 0x00700000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, (uint)(0x4E50 + register), 2);
        bus.Initialize(code + 2, register == 7 ? 0u : 0xFFF0u, 2);
        bus.Initialize(code + 4, (uint)(0x4E58 + register), 2);
        using var jit = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true);
        var scalar = new M68040Interpreter(bus, M68020CpuProfile.Ocs68040JitMaxSpeed);
        scalar.Reset(code, stack);
        jit.Reset(code, stack);
        scalar.State.A[6] = jit.State.A[6] = 0x12345678;
        for (int step = 0; step < 2; step++)
        {
            uint pc = scalar.State.ProgramCounter;
            Assert.True(M68kDecoder.TryDecode(bus, pc, out var decoded, out _, M68kJitCpuModel.M68040));
            var trace = CompileV2ForTest(pc, [decoded], "Tier0", pureCpu: false);
            scalar.ExecuteInstruction();
            if (step == 0)
                bus.Initialize(stack - 4, 0, 4);
            Assert.Equal(1, (int)trace.DynamicInvoke(jit, 1, 1000L, new Boundary())!);
            Assert.Equal(register == 7 ? stack - 4 : 0x12345678u, bus.Peek(stack - 4, 4));
            Assert.Equal(scalar.State.ProgramCounter, jit.State.ProgramCounter);
            Assert.Equal(scalar.State.StatusRegister, jit.State.StatusRegister);
            Assert.Equal(scalar.State.A, jit.State.A);
            Assert.Equal(scalar.State.Cycles, jit.State.Cycles);
        }
    }

    private static void CheckIntegerBlock(ushort[] words, int count)
    {
        const uint code = 0x00500000, stack = 0x00700000;
        var bus = new WritableCodeBus();
        for (var i = 0; i < words.Length; i++)
            bus.Initialize(code + 2u * (uint)i, words[i], 2);
        bus.Initialize(code + 2u * (uint)words.Length, (ushort)(0x6000 | (byte)(-2 * (words.Length + 1))), 2);
        using var jit = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true);
        var scalar = new M68040Interpreter(bus, M68020CpuProfile.Ocs68040JitMaxSpeed);
        var boundary = new Boundary();
        jit.Reset(code, stack);
        jit.State.CacheControlRegister = 0x8000;
        var warm = 256 * (count + 1);
        Assert.Equal(warm, jit.ExecuteInstructions(warm, long.MaxValue, boundary));
        uint[] inputs = [0, 1, 0x80, 0x8000, 0x7FFF_FFFF, 0x8000_0000, 0xFFFF_FFFF, 0x5555_AA95];
        foreach (var value in inputs)
        for (var steps = 1; steps <= count; steps++)
        {
            scalar.Reset(code, stack);
            jit.ResetForBenchmark(code, stack);
            foreach (var state in new[] { scalar.State, jit.State })
            {
                state.CacheControlRegister = 0x8000;
                state.StatusRegister = (ushort)(0x2700 | (value & 31));
                state.D[0] = state.A[0] = value;
                state.D[1] = value == 0x8000_0000 ? uint.MaxValue : 3;
                state.D[5] = 0x1234_5678;
            }
            for (var i = 0; i < steps; i++)
                scalar.ExecuteInstruction();
            Assert.Equal(steps, jit.ExecuteInstructions(count, steps, boundary));
            Assert.Equal(scalar.State.ProgramCounter, jit.State.ProgramCounter);
            Assert.Equal(scalar.State.LastOpcode, jit.State.LastOpcode);
            Assert.Equal(scalar.State.Cycles, jit.State.Cycles);
            Assert.Equal(scalar.State.StatusRegister, jit.State.StatusRegister);
            Assert.Equal(scalar.State.D, jit.State.D);
            Assert.Equal(scalar.State.A, jit.State.A);
            Assert.Equal(0, jit.GetJitStatistics().FallbackInstructions);
        }
    }

    [Theory]
    [InlineData(0xD180)]
    [InlineData(0x9181)]
    [InlineData(0x50D8)]
    [InlineData(0x4A88)]
    [InlineData(0x49C0)]
    [InlineData(0xE9C0)]
    [InlineData(0x4C01)]
    [InlineData(0x4C41)]
    [InlineData(0x4E56)]
    [InlineData(0x4E5E)]
    [InlineData(0x57C0)]
    public void RegisterExtensionsRemainScopedToM68040V2(int opcode)
    {
        const uint code = 0x00500000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, (uint)opcode, 2);
        bus.Initialize(code + 2, 0, 2);
        Assert.False(M68kDecoder.TryDecode(bus, code, out _, out _, M68kJitCpuModel.M68000));
        Assert.False(M68kDecoder.TryDecode(bus, code, out _, out _, M68kJitCpuModel.M68040, enableV2Registers: false));
    }

    [Theory]
    [InlineData(0x4A08, 0)] // No byte TST on An
    [InlineData(0xE9C0, 0x1801)] // Dynamic offset
    [InlineData(0xE9C0, 0x1020)] // Dynamic width
    [InlineData(0xE9C0, 0x8001)] // Reserved
    [InlineData(0xE8C0, 0x1001)] // BFTST reserved destination field
    [InlineData(0xE8C0, 0x0020)] // Dynamic width
    [InlineData(0x4C08, 0x0000)] // Address register source
    [InlineData(0x4C41, 0x0200)] // Reserved
    [InlineData(0x4C01, 0x0008)] // Reserved
    public void IntegerFormsOutsideCompiledSubsetStayOnInterpreter(int opcode, int extension)
    {
        const uint code = 0x00500000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, (uint)opcode, 2);
        bus.Initialize(code + 2, (uint)extension, 2);
        Assert.False(M68kDecoder.TryDecode(bus, code, out _, out _, M68kJitCpuModel.M68040));
    }

    [Fact]
    public void PendingBusTargetKeepsCompiledListReversalLoop()
    {
        const uint code = 0x00500000, node = 0x00600000;
        var bus = new WritableCodeBus();
        // MOVEA.L D1,A2 / MOVE.L (A2),D1 / MOVE.L A0,(A2) /
        // MOVEA.L A2,A0 / TST.L D1 / BNE.S back
        ushort[] words = [0x2441, 0x2212, 0x2488, 0x204A, 0x4A81, 0x66F4];
        for (var i = 0; i < words.Length; i++)
            bus.Initialize(code + (uint)(2 * i), words[i], 2);
        bus.Initialize(code + 0x32, 0x2290, 2); // MOVE.L (A0),(A1)
        bus.Initialize(node, node, 4);
        using var jit = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true);
        jit.Reset(code, 0x00700000);
        jit.State.CacheControlRegister = 0x8000;
        jit.State.D[1] = jit.State.A[0] = node;
        var boundary = new Boundary();
        Assert.Equal(6000, jit.ExecuteInstructions(6000, long.MaxValue, boundary));
        Assert.True(jit.GetJitStatistics().CompiledInstructions > 0);

        // Reproduce repeated exits before the worker installs the target,
        // independent of background compilation speed.
        var record = typeof(M68kJitCore).GetMethod("RecordV2UnsupportedGraphHoleExit",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .CreateDelegate<Action<uint, uint>>(jit);
        for (var i = 0; i < 16; i++)
            record(code, code + 0x32);
        Assert.Equal(0, jit.Counters.V2DisabledGraphHoleRoots);

        var before = jit.GetJitStatistics().FallbackInstructions;
        bus.Initialize(node, node + 4, 4);
        bus.Initialize(node + 4, 0, 4);
        jit.State.A[0] = 0;
        Assert.Equal(12, jit.ExecuteInstructions(12, long.MaxValue, boundary));
        Assert.Equal(before, jit.GetJitStatistics().FallbackInstructions);
        Assert.Equal(code + 12, jit.State.ProgramCounter);
        Assert.Equal(node + 4, jit.State.A[0]);
        Assert.Equal(0u, jit.State.D[1]);
        Assert.Equal(0u, bus.Peek(node, 4));
        Assert.Equal(node, bus.Peek(node + 4, 4));
    }

    [Theory]
    [InlineData(0x2030, 0x9DB0)] // MOVE.L indexed by A1.L*4,D0
    [InlineData(0x2070, 0x0DB0)] // MOVEA.L indexed by D0.L*4,A0
    [InlineData(0xD1F0, 0x0DB0)] // ADDA.L indexed by D0.L*4,A0
    [InlineData(0xD0B0, 0x0DB0)] // ADD.L with destination also acting as index
    [InlineData(0x90B0, 0x0DB0)] // SUB.L with suppressed base
    [InlineData(0x2030, 0x05B0)] // Word index, destination aliases index
    public void DirectFullIndexSuppressesBaseAndConsumesLongDisplacement(ushort opcode, ushort extension)
    {
        const uint code = 0x00500000, data = 0x00600000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, opcode, 2);
        bus.Initialize(code + 2, extension, 2);
        bus.Initialize(code + 4, data + 8, 4);
        bus.Initialize(data, 0x81234567, 4);
        Assert.False(M68kDecoder.TryDecode(bus, code, out _, out _, M68kJitCpuModel.M68040, enableV2Registers: false));
        Assert.True(M68kDecoder.TryDecode(bus, code, out var decoded, out _, M68kJitCpuModel.M68040));
        Assert.Equal(8, decoded.Length);
        var trace = CompileV2ForTest(code, [decoded], "Tier0", pureCpu: false);
        using var jit = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true, enableUncachedFastRamTraces: true);
        var scalar = new M68040Interpreter(bus, M68020CpuProfile.Ocs68040JitMaxSpeed);
        jit.Reset(code, 0x7800);
        scalar.Reset(code, 0x7800);
        foreach (var state in new[] { scalar.State, jit.State })
        {
            state.A[0] = 0x3000;
            state.D[0] = state.A[1] = extension == 0x05B0 ? 0x1234FFFEu : 0xFFFFFFFEu;
            state.StatusRegister = 0x2715;
        }
        scalar.ExecuteInstruction();
        Assert.Equal(1, (int)trace.DynamicInvoke(jit, 1, 1000L, new Boundary())!);
        Assert.Equal(code + 8, jit.State.ProgramCounter);
        Assert.Equal(scalar.State.StatusRegister, jit.State.StatusRegister);
        Assert.Equal(scalar.State.D, jit.State.D);
        Assert.Equal(scalar.State.A, jit.State.A);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public void SetTrueStoresByteAndPreservesFlags(int reg)
    {
        const uint code = 0x00500000, data = 0x00600000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, (uint)(0x50D8 + reg), 2);
        bus.Initialize(data, 0x1234, 2);
        Assert.True(M68kDecoder.TryDecode(bus, code, out var decoded, out _, M68kJitCpuModel.M68040));
        var trace = CompileV2ForTest(code, [decoded], "Tier0", pureCpu: false);
        using var jit = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true, enableUncachedFastRamTraces: true);
        jit.Reset(code, 0x7800);
        jit.State.A[reg] = data;
        jit.State.StatusRegister = 0x271F;
        Assert.Equal(1, (int)trace.DynamicInvoke(jit, 1, 1000L, new Boundary())!);
        Assert.Equal(0xFF34u, bus.Peek(data, 2));
        Assert.Equal(data + (reg == 7 ? 2u : 1u), jit.State.A[reg]);
        Assert.Equal(0x271F, jit.State.StatusRegister);
        Assert.Equal(code + 2, jit.State.ProgramCounter);
    }

    [Theory]
    [InlineData(0x2030, 0x0DB1)] // Indirection
    [InlineData(0x2030, 0x0DF0)] // Index suppressed
    [InlineData(0x2030, 0x0DB8)] // Reserved bit
    [InlineData(0x2392, 0x0922)] // Indirect destination
    [InlineData(0x2030, 0x0900)] // Reserved base displacement
    [InlineData(0x203B, 0x0930)] // MOVE.L with a PC-relative long base displacement
    public void FullIndexExtensionsRequireThe040Interpreter(ushort opcode, ushort extension)
    {
        const uint code = 0x00500000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, opcode, 2);
        bus.Initialize(code + 2, extension, 2);
        bus.Initialize(code + 4, 0x0FB4, 2);
        bus.Initialize(code + 6, 0x7005, 2);
        Assert.False(M68kDecoder.TryDecode(bus, code, out _, out var reason, M68kJitCpuModel.M68040));
        Assert.Equal(M68kJitBailoutReason.UnsupportedEa, reason);

        // The 68000 has only the brief form. On the 040 clearing bit 8
        // makes the extension brief, retaining the scale and displacement.
        Assert.True(M68kDecoder.TryDecode(bus, code, out var classic, out _, M68kJitCpuModel.M68000));
        Assert.Equal(4, classic.Length);
        bus.Initialize(code + 2, (uint)(extension & ~0x0100), 2);
        Assert.True(M68kDecoder.TryDecode(bus, code, out var brief, out _, M68kJitCpuModel.M68040));
        Assert.Equal(4, brief.Length);
    }

    [Theory]
    [InlineData(0x1381, 0x0920, 0xFFFC, 0, 6, 1)] // MOVE.B D1,(-4,A1,D0.L)
    [InlineData(0x31BC, 0xFFFF, 0x1BB0, 0x0060, 10, 2)] // MOVE.W #-1,(disp32,D1.L*2)
    [InlineData(0x2031, 0x0910, 0, 0, 4, 4)] // MOVE.L (A1,D0.L),D0
    public void DirectIndexedMovesRespectScaleDisplacementAndInstructionLength(
        ushort opcode, ushort first, ushort second, ushort third, int length, int size)
    {
        const uint code = 0x00500000, data = 0x00600000;
        var bus = new WritableCodeBus();
        ushort[] words = [opcode, first, second, third, 0];
        for (int i = 0; i < words.Length; i++)
            bus.Initialize(code + 2u * (uint)i, words[i], 2);
        bus.Initialize(data + 8, 0x81234567, 4);
        Assert.True(M68kDecoder.TryDecode(bus, code, out var decoded, out _, M68kJitCpuModel.M68040));
        Assert.Equal(length, decoded.Length);
        var trace = CompileV2ForTest(code, [decoded], "Tier0", pureCpu: false);
        using var jit = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true);
        jit.Reset(code, 0x7800);
        jit.State.A[1] = data;
        jit.State.D[0] = size == 1 ? 12u : 8u;
        jit.State.D[1] = 4;
        Assert.Equal(1, (int)trace.DynamicInvoke(jit, 1, 1000L, new Boundary())!);
        Assert.Equal(code + (uint)length, jit.State.ProgramCounter);
        if (size == 4)
            Assert.Equal(0x81234567u, jit.State.D[0]);
        else
            Assert.Equal(size == 1 ? 4u : 0xFFFFu, bus.Peek(data + 8, size));
    }

    [Fact]
    public void DhrystoneFullIndexStoreDoesNotConsumeFollowingMoveq()
    {
        const uint code = 0x00500000, data = 0x00600000;
        var bus = new WritableCodeBus();
        // MOVEQ #12,D0; MOVE.L (A2),($0FB4,A1,D0.L); MOVEQ #5,D0; BRA.S start
        ushort[] words = [0x700C, 0x2392, 0x0920, 0x0FB4, 0x7005, 0x60F4];
        for (var i = 0; i < words.Length; i++)
            bus.Initialize(code + (uint)(i * 2), words[i], 2);
        bus.Initialize(data, 0x12345678, 4);
        using var jit = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true,
            enableUncachedFastRamTraces: true);
        jit.Reset(code, 0x00700000);
        jit.State.A[1] = data;
        jit.State.A[2] = data;
        var boundary = new Boundary();
        Assert.Equal(4098, jit.ExecuteInstructions(4098, long.MaxValue, boundary));
        Assert.True(jit.Counters.CompiledTraces > 0);
        Assert.Equal(code + 8, jit.State.ProgramCounter);
        Assert.Equal(12u, jit.State.D[0]);
        Assert.Equal(0x12345678u, bus.Peek(data + 0x0FC0, 4));
        Assert.Equal(0u, bus.Peek(data + 0x2C, 4));
        Assert.Equal(1, jit.ExecuteInstructions(1, long.MaxValue, boundary));
        Assert.Equal(5u, jit.State.D[0]);
        Assert.Equal(code + 10, jit.State.ProgramCounter);
        Assert.Equal(0x7005, jit.State.LastOpcode);
    }

    [Fact]
    public void TransparentFastRamFallbackReusesFetchedOpcodeWithoutChangingTimedAccesses()
    {
        const uint code = 0x00500000, stack = 0x00700000;
        const int steps = 128;
        var jitBus = new WritableCodeBus(code);
        var scalarBus = new WritableCodeBus(code);
        foreach (var bus in new[] { jitBus, scalarBus })
        {
            bus.Initialize(code, 0x5280, 2);
            bus.Initialize(code + 2, 0x60FC, 2);
        }
        using var jit = M68kJitCore.CreateM68040ForTesting(jitBus, enableV2: true);
        var scalar = new M68040Interpreter(scalarBus, M68020CpuProfile.Ocs68040JitMaxSpeed);
        foreach (IM68kCore cpu in new IM68kCore[] { jit, scalar })
        {
            cpu.Reset(code, stack);
            cpu.State.CacheControlRegister = 0x80008000;
            cpu.State.M68040Mmu.InstructionTransparentTranslation0 = 0x00FFC000;
            cpu.State.M68040Mmu.DataTransparentTranslation0 = 0x0000C040;
        }
        var peeksBefore = jitBus.HostWordPeeks;
        Assert.Equal(steps, jit.ExecuteInstructions(steps, 100000, new Boundary()));
        for (var step = 0; step < steps; step++)
            scalar.ExecuteInstruction();
        Assert.Equal(scalar.State.ProgramCounter, jit.State.ProgramCounter);
        Assert.Equal(scalar.State.D[0], jit.State.D[0]);
        Assert.Equal(scalar.State.StatusRegister, jit.State.StatusRegister);
        Assert.Equal(scalar.State.Cycles, jit.State.Cycles);
        Assert.Equal(scalarBus.Accesses, jitBus.Accesses);
        Assert.Equal(steps, jit.Counters.FallbackInstructions);
        Assert.Equal(0, jit.Counters.CompiledTraces);
        Assert.Equal(peeksBefore, jitBus.HostWordPeeks);
    }

    [Fact]
    public void TransparentRomFallbackKeepsTimedAccessesWithoutWarmingGeneralTraces()
    {
        const uint code = 0x00F81A00;
        const uint stack = 0x00700000;
        const int steps = 128;
        var jitBus = new WritableCodeBus(code);
        var scalarBus = new WritableCodeBus(code);
        foreach (var bus in new[] { jitBus, scalarBus })
        {
            bus.Initialize(code, 0x5280, 2);     // ADDQ.L #1,D0
            bus.Initialize(code + 2, 0x60FC, 2); // BRA.S code
        }

        using var jit = M68kJitCore.CreateM68040ForTesting(jitBus, enableV2: true);
        var scalar = new M68040Interpreter(scalarBus, M68020CpuProfile.Ocs68040JitMaxSpeed);
        jit.FallbackAttributionEnabled = true;
        foreach (IM68kCore cpu in new IM68kCore[] { jit, scalar })
        {
            cpu.Reset(code, stack);
            cpu.State.CacheControlRegister = 0x8000;
            cpu.State.M68040Mmu.InstructionTransparentTranslation0 = 0x00FFC000;
        }

        Assert.Equal(steps, jit.ExecuteInstructions(steps, 100000, new Boundary()));
        for (var step = 0; step < steps; step++)
            scalar.ExecuteInstruction();

        Assert.Equal(scalar.State.ProgramCounter, jit.State.ProgramCounter);
        Assert.Equal(scalar.State.D[0], jit.State.D[0]);
        Assert.Equal(scalar.State.StatusRegister, jit.State.StatusRegister);
        Assert.Equal(scalar.State.Cycles, jit.State.Cycles);
        Assert.Equal(scalarBus.Accesses, jitBus.Accesses);
        Assert.Equal(steps, jit.Counters.FallbackInstructions);
        Assert.Equal(0, jit.Counters.CompiledTraces);
        Assert.Equal("040-translation:128", jit.Counters.FallbackReasonTop);
    }

    [Fact]
    public void GuardedTierThreeBusTracePreservesAnUntouchedStackPointer()
    {
        const uint code = 0x00500000;
        const uint data = 0x00600000;
        const uint stack = 0x00700000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, 0x2080, 2);     // MOVE.L D0,(A0)
        bus.Initialize(code + 2, 0x60FC, 2); // BRA.S code
        var trace = CompileTierThree(bus, code, pureCpu: false);
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true,
            enableUncachedFastRamTraces: true);
        cpu.Reset(code, stack);
        cpu.State.A[0] = data;
        cpu.State.D[0] = 0x12345678;

        Assert.Equal(1, (int)trace.DynamicInvoke(cpu, 1, 100L, new Boundary())!);
        Assert.Equal(code + 2, cpu.State.ProgramCounter);
        Assert.Equal(stack, cpu.State.A[7]);
        Assert.Equal(stack, cpu.State.InterruptStackPointer);
        Assert.Equal(0x12345678u, bus.Peek(data, 4));
    }

    [Theory]
    [InlineData(0x5280, 0xFFFFFFFFu, 0x7200, true, true)]  // ADDQ.L carry, then MOVEQ
    [InlineData(0x5280, 0u, 0x7200, false, false)]          // ADDQ.L clears X, then MOVEQ
    [InlineData(0x5300, 0xABCD0000u, 0xB281, false, true)]  // SUBQ.B borrow, then CMP.L D1,D1
    [InlineData(0x5340, 0xFFFF0001u, 0xB281, true, false)] // SUBQ.W clears X, then CMP
    public void V2KeepsExtendAcrossInstructionsThatReplaceTheOtherFlags(
        ushort arithmetic, uint initialValue, ushort follower, bool pureCpu, bool expectedExtend)
    {
        const uint code = 0x00500000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, arithmetic, 2);
        bus.Initialize(code + 2, follower, 2);
        var trace = CompileTierThree(bus, code, pureCpu);
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true,
            enableUncachedFastRamTraces: true);
        cpu.Reset(code, 0x00700000);
        cpu.State.D[0] = initialValue;
        cpu.State.StatusRegister = (ushort)(M68kCpuState.Supervisor | (expectedExtend ? 0 : M68kCpuState.Extend));

        Assert.Equal(2, (int)trace.DynamicInvoke(cpu, 2, 100L, new Boundary())!);
        Assert.Equal(code + 4, cpu.State.ProgramCounter);
        Assert.Equal(2L, cpu.State.Cycles);
        Assert.Equal(M68kCpuState.Supervisor | M68kCpuState.Zero | (expectedExtend ? M68kCpuState.Extend : 0),
            cpu.State.StatusRegister);
    }

    [Fact]
    public void TimedTransferFinishesCurrentInstructionBeforeNextCompiledInstruction()
    {
        const uint code = 0x00500000;
        const uint source = 0x00600000;
        const uint destination = source + 0x100;
        var bus = new WritableCodeBus();
        bus.Initialize(code, 0x2290, 2);     // MOVE.L (A0),(A1)
        bus.Initialize(code + 2, 0x5282, 2); // ADDQ.L #1,D2
        bus.Initialize(source, 0xABCD1234, 4);
        var trace = CompileTierThree(bus, code, pureCpu: false);
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true,
            enableUncachedFastRamTraces: true);
        cpu.Reset(code, 0x00700000);
        cpu.State.A[0] = source;
        cpu.State.A[1] = destination;
        bus.OnLongTransfer = cpu.GetTimedBusBoundaryRequest();
        Assert.NotNull(bus.OnLongTransfer);

        Assert.Equal(1, (int)trace.DynamicInvoke(cpu, 2, 100L, new Boundary())!);
        Assert.Equal(code + 2, cpu.State.ProgramCounter);
        Assert.Equal(16L, cpu.State.Cycles);
        Assert.Equal(0u, cpu.State.D[2]);
        Assert.Collection(bus.Accesses,
            read => Assert.Equal(new BusAccess(source, 4, false, 0xABCD1234, M68kBusAccessKind.CpuDataRead), read),
            write => Assert.Equal(new BusAccess(destination, 4, true, 0xABCD1234, M68kBusAccessKind.CpuDataWrite), write));
    }

    [Theory]
    [InlineData(2, 100, 0x4E75, false, false, 2)]
    [InlineData(1, 100, 0x4E75, false, false, 1)]
    [InlineData(2, 1, 0x4E75, false, false, 1)]
    [InlineData(2, 100, 0x7003, false, false, 1)]
    [InlineData(2, 100, 0x4E75, true, false, 1)]
    [InlineData(2, 100, 0x4E75, false, true, 2)]
    public void GuardedLeafReturnHonorsGuestMemoryAndBatchLimits(
        int limit, int targetCycle, ushort liveOpcode, bool instructionCache, bool patchStack, int expectedCount)
    {
        const uint code = 0x00500000;
        const uint leaf = code + 0x80;
        const uint stack = 0x00600800;
        const uint continuation = code + 4;
        var bus = new LeafCallBus(leaf, stack - 4, patchStack ? code + 0x200 : 0u);
        bus.Initialize(code, 0x6100007E, 4); // BSR.W to leaf
        bus.Initialize(leaf, 0x4E75, 2);     // RTS
        var instructions = new M68kDecodedInstruction[1];
        Assert.True(M68kDecoder.TryDecode(bus, code, out instructions[0], out _, M68kJitCpuModel.M68040));
        var trace = CompileV2ForTest(code, instructions, "Tier1", pureCpu: false);
        bus.Initialize(leaf, liveOpcode, 2);
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true,
            enableUncachedFastRamTraces: true);
        cpu.Reset(code, stack);
        cpu.State.StatusRegister = 0x2711;
        if (instructionCache)
            cpu.State.CacheControlRegister = 0x8000;

        Assert.Equal(expectedCount, (int)trace.DynamicInvoke(cpu, limit, (long)targetCycle, new Boundary())!);
        var stackedReturn = patchStack ? code + 0x200 : continuation;
        var expectedStack = expectedCount == 2 ? stack : stack - 4;
        Assert.Equal(expectedCount == 2 ? stackedReturn : leaf, cpu.State.ProgramCounter);
        Assert.Equal(expectedCount == 2 ? leaf : code, cpu.State.LastInstructionProgramCounter);
        Assert.Equal((long)expectedCount, cpu.State.Cycles);
        Assert.Equal(expectedStack, cpu.State.A[7]);
        Assert.Equal(expectedStack, cpu.State.InterruptStackPointer);
        Assert.Equal(0x2711, cpu.State.StatusRegister);
        Assert.Equal(stackedReturn, bus.Peek(stack - 4, 4));
    }

    [Theory]
    [InlineData(1, 10, false, 1, 0x15)]
    [InlineData(4, 1, true, 1, 0x15)]
    [InlineData(2, 10, true, 2, 0x19)]
    [InlineData(4, 2, false, 2, 0)]
    [InlineData(3, 10, false, 3, 0x04)]
    [InlineData(4, 3, true, 3, 0x14)]
    [InlineData(4, 10, false, 4, 0x04)]
    [InlineData(4, 4, true, 4, 0x14)]
    public void GuardedRegisterRunPreservesFlagsAtEachExit(
        int limit, int targetCycle, bool borrow, int expectedCount, int expectedFlags)
    {
        const uint code = 0x00500000;
        var bus = new WritableCodeBus();
        ushort[] opcodes = [0x5280, 0x5381, 0x7400, 0xC744]; // ADDQ, SUBQ, MOVEQ, EXG
        var instructions = new M68kDecodedInstruction[opcodes.Length];
        for (var index = 0; index < opcodes.Length; index++)
        {
            var address = code + (uint)index * 2;
            bus.Initialize(address, opcodes[index], 2);
            Assert.True(M68kDecoder.TryDecode(bus, address, out instructions[index], out _, M68kJitCpuModel.M68040));
        }
        var trace = CompileV2ForTest(code, instructions, "Tier1", pureCpu: false);
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true,
            enableUncachedFastRamTraces: true);
        cpu.Reset(code, 0x00700000);
        cpu.State.D[0] = uint.MaxValue;
        cpu.State.D[1] = borrow ? 0u : 2u;
        cpu.State.D[2] = 0xDEADBEEF;
        cpu.State.D[3] = 0x12345678;
        cpu.State.D[4] = 0x87654321;

        Assert.Equal(expectedCount, (int)trace.DynamicInvoke(cpu, limit, (long)targetCycle, new Boundary())!);
        Assert.Equal((long)expectedCount, cpu.State.Cycles);
        Assert.Equal(code + (uint)expectedCount * 2, cpu.State.ProgramCounter);
        Assert.Equal(expectedFlags, cpu.State.StatusRegister & 0x1F);
        Assert.Equal(0u, cpu.State.D[0]);
        Assert.Equal(expectedCount >= 3 ? 0u : 0xDEADBEEFu, cpu.State.D[2]);
        Assert.Equal(expectedCount == 4 ? 0x87654321u : 0x12345678u, cpu.State.D[3]);
        Assert.Equal(expectedCount == 4 ? 0x12345678u : 0x87654321u, cpu.State.D[4]);
    }

    [Fact]
    public void GuardedRegisterRunStartsAtAnOverlappingInstructionSuccessor()
    {
        const uint code = 0x00500000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, 0x6602, 2);      // BNE.S to the extension word at code + 4
        bus.Initialize(code + 2, 0x203C, 2);  // MOVE.L #$223C1234,D0
        bus.Initialize(code + 4, 0x223C, 2);  // Alternate entry: MOVE.L #$12347001,D1
        bus.Initialize(code + 6, 0x1234, 2);
        bus.Initialize(code + 8, 0x7001, 2);  // MOVEQ #1,D0 on the first path
        bus.Initialize(code + 10, 0x7402, 2);
        bus.Initialize(code + 12, 0x7603, 2);
        bus.Initialize(code + 14, 0x7804, 2);
        uint[] offsets = [0, 2, 4, 8, 10, 12, 14];
        var instructions = new M68kDecodedInstruction[offsets.Length];
        for (var index = 0; index < offsets.Length; index++)
            Assert.True(M68kDecoder.TryDecode(bus, code + offsets[index], out instructions[index],
                out _, M68kJitCpuModel.M68040));
        var trace = CompileV2ForTest(code, instructions, "Tier1", pureCpu: false);
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true,
            enableUncachedFastRamTraces: true);
        cpu.Reset(code, 0x00700000);
        cpu.State.StatusRegister = 0x2710;

        Assert.Equal(5, (int)trace.DynamicInvoke(cpu, 5, 5L, new Boundary())!);
        Assert.Equal(5L, cpu.State.Cycles);
        Assert.Equal(code + 16, cpu.State.ProgramCounter);
        Assert.Equal(new uint[] { 0, 0x12347001, 2, 3, 4 }, cpu.State.D.Take(5));
        Assert.Equal(0x2710, cpu.State.StatusRegister);
    }

    [Theory]
    [InlineData(true, 0x6602, 0x112200FFu, 0x2700)]
    [InlineData(true, 0x6702, 0x112200FFu, 0x2700)]
    [InlineData(false, 0x6602, 0x11220000u, 0x2704)]
    [InlineData(false, 0x6702, 0x11220000u, 0x2700)]
    [InlineData(true, 0x6602, 0x1122007Fu, 0x2704)]
    [InlineData(true, 0x6702, 0x1122007Fu, 0x2704)]
    public void CompiledZeroBranchesPreservePartialResultsAndFlagsAtCycleExits(
        bool pending, ushort branch, uint initialD0, ushort status)
    {
        const uint code = 0x00500000;
        const uint stack = 0x00700000;
        var bus = new WritableCodeBus();
        ushort[] words = [pending ? (ushort)0x5200 : (ushort)0x4E71, branch, 0x7201, 0x7402, 0x4E71];
        var instructions = new M68kDecodedInstruction[words.Length];
        for (var index = 0; index < words.Length; index++)
        {
            var pc = code + (uint)(index * 2);
            bus.Initialize(pc, words[index], 2);
            Assert.True(M68kDecoder.TryDecode(bus, pc, out instructions[index], out _, M68kJitCpuModel.M68040));
        }

        var trace = CompileV2ForTest(code, instructions, "Tier3", pureCpu: true);
        using var compiled = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true);
        using var reference = M68kJitCore.CreateM68040ForTesting(bus, enableV2: false);
        var boundary = new Boundary();
        for (var deadline = 1L; deadline <= 4; deadline++)
        {
            foreach (var cpu in new[] { compiled, reference })
            {
                cpu.Reset(code, stack);
                cpu.State.D[0] = initialD0;
                cpu.State.D[1] = 0x92;
                cpu.State.StatusRegister = status;
            }

            var expected = reference.ExecuteInstructions(8, deadline, boundary);
            Assert.Equal(expected, (int)trace.DynamicInvoke(compiled, 8, deadline, boundary)!);
            Assert.Equal(reference.State.D, compiled.State.D);
            Assert.Equal(reference.State.A, compiled.State.A);
            Assert.Equal(reference.State.StatusRegister, compiled.State.StatusRegister);
            Assert.Equal(reference.State.ProgramCounter, compiled.State.ProgramCounter);
            Assert.Equal(reference.State.LastOpcode, compiled.State.LastOpcode);
            Assert.Equal(reference.State.Cycles, compiled.State.Cycles);
        }
    }

    [Theory]
    [InlineData("Tier1", false, 0xE188, 0u)]  // LSL.L #8,D0
    [InlineData("Tier3", true, 0xE1A8, 0u)]   // LSL.L D0,D0 with zero count
    [InlineData("Tier3", false, 0xE1A8, 40u)]
    public void CompiledRegisterShiftUsesTheM68040CycleFloor(
        string tier, bool pureCpu, ushort opcode, uint value)
    {
        const uint code = 0x00500000;
        const uint stack = 0x00700000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, opcode, 2);
        bus.Initialize(code + 2, 0x4E71, 2); // NOP
        var instructions = new M68kDecodedInstruction[2];
        for (var index = 0; index < instructions.Length; index++)
            Assert.True(M68kDecoder.TryDecode(bus, code + (uint)index * 2, out instructions[index],
                out _, M68kJitCpuModel.M68040));
        var trace = CompileV2ForTest(code, instructions, tier, pureCpu);
        using var compiled = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true,
            enableUncachedFastRamTraces: true);
        using var interpreted = M68kJitCore.CreateM68040ForTesting(bus, enableV2: false);
        compiled.Reset(code, stack);
        interpreted.Reset(code, stack);
        compiled.State.D[0] = interpreted.State.D[0] = value;
        compiled.State.StatusRegister = interpreted.State.StatusRegister = 0x2711;

        Assert.Equal(1, (int)trace.DynamicInvoke(compiled, 2, 1L, new Boundary())!);
        Assert.Equal(1, interpreted.ExecuteInstructions(2, 1L, new Boundary()));
        Assert.Equal(1L, compiled.State.Cycles);
        Assert.Equal(interpreted.State.Cycles, compiled.State.Cycles);
        Assert.Equal(interpreted.State.ProgramCounter, compiled.State.ProgramCounter);
        Assert.Equal(interpreted.State.D[0], compiled.State.D[0]);
        Assert.Equal(interpreted.State.StatusRegister, compiled.State.StatusRegister);
    }

    [Theory]
    [InlineData(0x5281, 0x5380, 0x66FA, 4u, 0xFFFFFFFFu)] // ADDQ.L, SUBQ.L, BNE
    [InlineData(0x5281, 0x5380, 0x66FA, 0u, 0x7FFFFFFFu)] // borrow on the first lap
    [InlineData(0x5281, 0x5380, 0x66FA, 0x80000000u, 0u)] // signed overflow
    [InlineData(0x5281, 0x5300, 0x66FA, 0xABCD0003u, 1u)] // SUBQ.B
    [InlineData(0x5281, 0x5340, 0x66FA, 0xFFFF0001u, 0u)] // SUBQ.W
    [InlineData(0x5281, 0xB081, 0x66FA, 2u, 0xFFFFFFFFu)] // CMP.L preserves ADDQ's X
    [InlineData(0x5281, 0x4A00, 0x67FA, 0x12340000u, 0xFFFFFFFFu)] // TST.B, BEQ
    [InlineData(0x5281, 0x5381, 0x67FA, 1u, 0u)] // same destination
    [InlineData(0x5281, 0x5380, 0x67FA, 1u, 0u)] // BEQ taken once
    [InlineData(0x5281, 0x5388, 0x66FA, 4u, 0xFFFFFFFEu)] // SUBQ.L A0 must preserve Z
    public void ShortRegisterLoopsMatchEveryInstructionAndCycleCutoff(
        ushort first, ushort second, ushort branch, uint d0, uint d1)
        => CheckRegisterLoop([first, second, branch], d0, d1);

    [Fact]
    public void RegisterLoopsPreservePartialLapsAtBothLengthLimits()
    {
        CheckRegisterLoop([0x5380, 0x66FC], 5, 0); // SUBQ.L, BNE
        // MOVEQ, ADD.L, ADDQ.L A0, EOR.L, SWAP, MOVE.L, ADDQ.B, SUBQ.L, BNE
        CheckRegisterLoop([0x7401, 0xD282, 0x5288, 0xB581, 0x4841, 0x2601, 0x5203, 0x5380, 0x66EE],
            3, 0xFFFF0000);
    }

    private static void CheckRegisterLoop(ushort[] loop, uint d0, uint d1)
    {
        const uint code = 0x00500000;
        var bus = new WritableCodeBus();
        ushort[] words = [.. loop, 0x4E71];
        var instructions = new M68kDecodedInstruction[words.Length];
        for (var index = 0; index < words.Length; index++)
        {
            var pc = code + (uint)(index * 2);
            bus.Initialize(pc, words[index], 2);
            Assert.True(M68kDecoder.TryDecode(bus, pc, out instructions[index], out _, M68kJitCpuModel.M68040));
        }

        using var compiled = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true);
        using var reference = M68kJitCore.CreateM68040ForTesting(bus, enableV2: false);
        var boundary = new Boundary();
        foreach (var pure in new[] { false, true })
        {
            var trace = CompileV2ForTest(code, instructions, "Tier1", pure);
            foreach (var cycleLimit in new[] { false, true })
            for (var count = 1; count <= 5 * loop.Length + 2; count++)
            {
                foreach (var cpu in new[] { compiled, reference })
                {
                    cpu.Reset(code, 0x00700000);
                    cpu.State.D[0] = d0;
                    cpu.State.D[1] = d1;
                    cpu.State.A[0] = 8;
                    cpu.State.StatusRegister = 0x271F;
                    cpu.State.Cycles = 71;
                }

                var expected = 0;
                while (expected < count && reference.State.ProgramCounter != code + 2 * words.Length)
                {
                    reference.ExecuteInstruction();
                    expected++;
                }
                var checks = compiled.Counters.V2BranchPendingFlagChecks;
                var actual = (int)trace.DynamicInvoke(compiled, cycleLimit ? int.MaxValue : count,
                    cycleLimit ? 71L + count : long.MaxValue, boundary)!;
                Assert.Equal(expected, actual);
                Assert.Equal(expected / loop.Length, compiled.Counters.V2BranchPendingFlagChecks - checks);
                Assert.Equal(reference.State.D, compiled.State.D);
                Assert.Equal(reference.State.A, compiled.State.A);
                Assert.Equal(reference.State.StatusRegister, compiled.State.StatusRegister);
                Assert.Equal(reference.State.ProgramCounter, compiled.State.ProgramCounter);
                Assert.Equal(reference.State.LastOpcode, compiled.State.LastOpcode);
                Assert.Equal(reference.State.LastInstructionProgramCounter, compiled.State.LastInstructionProgramCounter);
                Assert.Equal(reference.State.Cycles, compiled.State.Cycles);
            }
        }
    }

    private static Delegate CompileTierThree(WritableCodeBus bus, uint code, bool pureCpu)
    {
        var instructions = new M68kDecodedInstruction[2];
        Assert.True(M68kDecoder.TryDecode(bus, code, out instructions[0], out _, M68kJitCpuModel.M68040));
        Assert.True(M68kDecoder.TryDecode(bus, code + 2, out instructions[1], out _, M68kJitCpuModel.M68040));

        return CompileV2ForTest(code, instructions, "Tier3", pureCpu);
    }

    [Fact]
    public void LongMemoryCopyTraceCanAddressLocalsBeyond255()
    {
        const uint code = 0x00500000, source = 0x00600000, destination = 0x00601000;
        var bus = new WritableCodeBus();
        var instructions = new M68kDecodedInstruction[48];
        for (var i = 0; i < instructions.Length; i++)
        {
            var pc = code + (uint)i * 2;
            bus.Initialize(pc, 0x20D9, 2); // MOVE.L (A1)+,(A0)+
            bus.Initialize(source + (uint)i * 4, 0xC0FF0000u + (uint)i, 4);
            Assert.True(M68kDecoder.TryDecode(bus, pc, out instructions[i], out _, M68kJitCpuModel.M68040));
        }
        var trace = CompileV2ForTest(code, instructions, "Tier3", pureCpu: false, directRam: true);
        using var jit = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true);
        jit.Reset(code, 0x00700000);
        jit.State.A[0] = destination;
        jit.State.A[1] = source;
        var count = instructions.Length;
        Assert.Equal(count, (int)trace.DynamicInvoke(jit, count, long.MaxValue, new Boundary())!);
        Assert.Equal(code + 2u * (uint)count, jit.State.ProgramCounter);
        Assert.Equal(destination + 4u * (uint)count, jit.State.A[0]);
        Assert.Equal(source + 4u * (uint)count, jit.State.A[1]);
        for (var i = 0; i < count; i++)
        {
            var address = destination + 4u * (uint)i;
            Assert.Equal(0xC0FF, bus.ReadHostWord(address));
            Assert.Equal(i, bus.ReadHostWord(address + 2));
        }
    }

    private static Delegate CompileV2ForTest(
        uint code, M68kDecodedInstruction[] instructions, string tierName, bool pureCpu, bool directRam = false)
    {
        var compile = typeof(M68kJitCore).GetMethod("CompileV2", BindingFlags.NonPublic | BindingFlags.Static)!;
        var tier = Enum.Parse(compile.GetParameters()[1].ParameterType, tierName);
        return (Delegate)compile.Invoke(null,
            [code, tier, instructions, code, instructions.Sum(instruction => instruction.Length),
                pureCpu, false, true, false, false, directRam, true, true, false])!;
    }

    public enum CodeChange
    {
        BeforeDispatch,
        AtBatchEntry,
        InsideTrace
    }

    [Fact]
    public void InterpreterOnlyRootCanBeCompiledAfterItsOpcodeChanges()
    {
        const uint code = 0x00500000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, 0x4E7A, 2);      // MOVEC CACR,D0
        bus.Initialize(code + 2, 0x0002, 2);
        bus.Initialize(code + 4, 0x60FA, 2);  // BRA.S code
        using var jit = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true,
            enableUncachedFastRamTraces: true);
        jit.Reset(code, 0x7800);
        var boundary = new Boundary();
        Assert.Equal(512, jit.ExecuteInstructions(512, 10000, boundary));
        Assert.True(jit.GetJitStatistics().FallbackInstructions >= 256);
        Assert.Equal(0, jit.Counters.BlacklistCount);

        bus.PatchWord(code, 0x7007);      // MOVEQ #7,D0
        bus.PatchWord(code + 2, 0x4E71);  // NOP
        var before = jit.GetJitStatistics();
        Assert.Equal(300, jit.ExecuteInstructions(300, 10000, boundary));
        Assert.True(jit.GetJitStatistics().CompiledTraces > before.CompiledTraces);
        Assert.Equal(12, jit.ExecuteInstructions(12, jit.State.Cycles + 12, boundary));
        Assert.Equal(7u, jit.State.D[0]);
        Assert.Equal(code, jit.State.ProgramCounter);
        Assert.Equal(824, jit.State.Cycles);
    }

    [Theory]
    [InlineData(CodeChange.BeforeDispatch)]
    [InlineData(CodeChange.AtBatchEntry)]
    [InlineData(CodeChange.InsideTrace)]
    public void UncachedFastRamTraceSeesChangedOpcodeBeforeItExecutes(CodeChange change)
    {
        const uint code = 0x00500000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, 0x3082, 2);     // MOVE.W D2,(A0)
        bus.Initialize(code + 2, 0x7001, 2); // MOVEQ #1,D0
        bus.Initialize(code + 4, 0x60FA, 2); // BRA.S code
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true,
            enableUncachedFastRamTraces: true);
        cpu.Reset(code, 0x6000);
        cpu.State.A[0] = code + 0x100;
        cpu.State.D[2] = 0x7002;
        var boundary = new Boundary();
        Assert.Equal(300, cpu.ExecuteInstructions(300, 10000, boundary));
        Assert.Equal(0u, cpu.State.CacheControlRegister);
        Assert.Equal(code, cpu.State.ProgramCounter);
        Assert.Equal(1u, cpu.State.D[0]);
        Assert.True(cpu.GetJitStatistics().CompiledInstructions > 0);

        var invalidations = cpu.GetJitStatistics().Invalidations;
        var from = cpu.State.Cycles;
        if (change == CodeChange.InsideTrace)
            cpu.State.A[0] = code + 2;
        else if (change == CodeChange.AtBatchEntry)
            boundary.AtBatchEntry = () => bus.PatchWord(code + 2, 0x7002);
        else
            bus.PatchWord(code + 2, 0x7002);

        Assert.Equal(2, cpu.ExecuteInstructions(2, from + 100, boundary));
        Assert.Equal(2u, cpu.State.D[0]);
        Assert.Equal(code + 4, cpu.State.ProgramCounter);
        Assert.Null(boundary.AtBatchEntry);
        Assert.True(cpu.GetJitStatistics().Invalidations > invalidations);
    }

    [Fact]
    public void TimedBsrWritesAnAlignedReturnAddressAsOneLongword()
    {
        const uint code = 0x00500000, stack = 0x00700000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, 0x610e, 2); // BSR.S $500010
        Assert.True(M68kDecoder.TryDecode(bus, code, out var decoded, out _, M68kJitCpuModel.M68040));
        var trace = CompileV2ForTest(code, [decoded], "Tier1", pureCpu: false);
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true, enableUncachedFastRamTraces: true);
        cpu.Reset(code, stack);

        Assert.Equal(1, (int)trace.DynamicInvoke(cpu, 1, 100L, new Boundary())!);
        Assert.Equal(stack - 4, cpu.State.A[7]);
        Assert.Equal(new BusAccess(stack - 4, 4, true, code + 2, M68kBusAccessKind.CpuDataWrite),
            Assert.Single(bus.Accesses.Where(a => a.Write)));
    }

    [Theory]
    [InlineData(0x01002000u)]
    [InlineData(0x0f002000u)]
    [InlineData(0x11002000u)]
    public void WarmCompiledLongwordsRetainTheFullDataAddress(uint source)
    {
        const uint code = 0x00500000;
        var destination = source + 0x100;
        var bus = new WritableCodeBus();
        bus.Initialize(code, 0x20102280, 4); // MOVE.L (A0),D0; MOVE.L D0,(A1)
        bus.Initialize(code + 4, 0x60fa, 2); // BRA.S code
        bus.Initialize(source, 0x12345678, 4);
        bus.Initialize(source & 0xffffff, 0x11223344, 4);
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true, enableUncachedFastRamTraces: true);
        cpu.Reset(code, 0x8000);
        cpu.State.A[0] = source;
        cpu.State.A[1] = destination;

        Assert.Equal(300, cpu.ExecuteInstructions(300, 50000, new Boundary()));
        Assert.True(cpu.GetJitStatistics().CompiledInstructions > 0);
        Assert.All(bus.Accesses.Where(a => a.Kind != M68kBusAccessKind.CpuInstructionFetch),
            a => Assert.Equal(a.Write ? destination : source, a.Address));
        Assert.Equal(0x12345678u, bus.Peek(destination, 4));
        Assert.Equal(0u, bus.Peek(destination & 0xffffff, 4));
    }

    [Fact]
    public void HighCodeAddressDoesNotReuseAWarmedLowAddressTrace()
    {
        const uint code = 0x01500000, alias = 0x00500000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, 0x203c1234, 4); // MOVE.L #$12345678,D0
        bus.Initialize(code + 4, 0x567860f8, 4); // BRA.S back
        bus.Initialize(alias, 0x203cdead, 4); // MOVE.L #$DEADBEEF,D0
        bus.Initialize(alias + 4, 0xbeef60f8, 4);
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true,
            enableUncachedFastRamTraces: true);
        var boundary = new Boundary();
        cpu.Reset(alias, 0x8000);
        Assert.Equal(300, cpu.ExecuteInstructions(300, 50000, boundary));
        Assert.True(cpu.GetJitStatistics().CompiledInstructions > 0);
        Assert.Equal(0xdeadbeefu, cpu.State.D[0]);

        cpu.State.ProgramCounter = code;
        var compiledCount = cpu.GetJitStatistics().CompiledInstructions;
        Assert.Equal(40, cpu.ExecuteInstructions(40, cpu.State.Cycles + 10000, boundary));
        Assert.Equal(0x12345678u, cpu.State.D[0]);
        Assert.Equal(code, cpu.State.ProgramCounter);
        Assert.Equal(compiledCount, cpu.GetJitStatistics().CompiledInstructions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AbsoluteLongJsrUsesTheFullTarget(bool jit)
    {
        const uint code = 0x00500000, target = 0x01500080, alias = 0x00500080;
        var bus = new WritableCodeBus();
        bus.Initialize(code, 0x4eb90150, 4); // JSR $01500080.L
        bus.Initialize(code + 4, 0x008060f8, 4); // BRA.S back
        bus.Initialize(target, 0x203c1234, 4); // MOVE.L #$12345678,D0
        bus.Initialize(target + 4, 0x56784e75, 4); // RTS
        bus.Initialize(alias, 0x203cdead, 4);
        bus.Initialize(alias + 4, 0xbeef4e75, 4);
        using var cpu = jit
            ? M68kJitCore.CreateM68040ForTesting(bus, enableV2: true, enableUncachedFastRamTraces: true)
            : M68kCoreFactory.Default.Create(M68kCpuModel.M68040, bus);
        cpu.Reset(code, 0x8000);
        Assert.Equal(400, ((IM68kBatchCore)cpu).ExecuteInstructions(400, 50000, new Boundary()));
        if (jit) Assert.True(((M68kJitCore)cpu).GetJitStatistics().CompiledInstructions > 0);
        Assert.Equal(0x12345678u, cpu.State.D[0]);
        Assert.Equal(code, cpu.State.ProgramCounter);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MovemWritesTheDecrementedBaseRegister(bool jit)
    {
        const uint code = 0x00500000, data = 0x00600000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, 0x207c0060, 4); // MOVEA.L #$600000,A0
        bus.Initialize(code + 4, 0x000048e0, 4);
        bus.Initialize(code + 8, 0x808060f4, 4); // MOVEM.L A0/D0,-(A0); BRA.S back
        using var cpu = jit
            ? M68kJitCore.CreateM68040ForTesting(bus, enableV2: true, enableUncachedFastRamTraces: true)
            : M68kCoreFactory.Default.Create(M68kCpuModel.M68040, bus);
        cpu.Reset(code, 0x8000);
        cpu.State.D[0] = 0x12345678;
        Assert.Equal(300, ((IM68kBatchCore)cpu).ExecuteInstructions(300, 50000, new Boundary()));
        if (jit) Assert.True(((M68kJitCore)cpu).GetJitStatistics().CompiledInstructions > 0);
        Assert.Equal(data - 8, cpu.State.A[0]);
        Assert.Equal(0x12345678u, bus.Peek(data - 8, 4));
        Assert.Equal(data - 4, bus.Peek(data - 4, 4));
    }

    [Theory]
    [InlineData(0x60ff)]
    [InlineData(0x61ff)]
    [InlineData(0x66ff)]
    public void LongBranchesDecodeBothExtensionWords(int opcode)
    {
        const uint code = 0x00500000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, (uint)opcode, 2);
        bus.Initialize(code + 2, 0xff123456, 4);

        Assert.True(M68kDecoder.TryDecode(bus, code, out var decoded, out _, M68kJitCpuModel.M68040));
        Assert.Equal(code + 2, decoded.BranchBase);
        Assert.Equal(6, decoded.Length);
        Assert.Equal(unchecked((int)0xff123456), decoded.Displacement);

        Assert.True(M68kDecoder.TryDecode(bus, code, out var m68000, out _, M68kJitCpuModel.M68000));
        Assert.Equal(2, m68000.Length);
        Assert.Equal(-1, m68000.Displacement);
    }

    [Fact]
    public void UntakenLongConditionalBranchSkipsItsDisplacement()
    {
        const uint code = 0x00500000;
        var bus = new WritableCodeBus();
        bus.Initialize(code, 0x700066ff, 4);     // MOVEQ #0,D0; BNE.L
        bus.Initialize(code + 4, 0x722a4e71, 4); // Displacement would decode as MOVEQ #42,D1; NOP
        bus.Initialize(code + 8, 0x60f6, 2);     // BRA.S code
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true,
            enableUncachedFastRamTraces: true);
        cpu.Reset(code, 0x8000);
        cpu.State.D[1] = 0x12345678;

        Assert.Equal(600, cpu.ExecuteInstructions(600, 300000, new Boundary()));
        Assert.True(cpu.GetJitStatistics().CompiledInstructions > 0);
        Assert.Equal(0x12345678u, cpu.State.D[1]);
    }

    [Theory]
    [InlineData(0x00500000u, 0x00500040u, true)]
    [InlineData(0x00fff000u, 0x01000020u, false)]
    public void RelativeCallPreservesTargetAndStackLongword(uint code, uint target, bool longDisplacement)
    {
        // Warm a trace before the call so both compiled and interpreter boundaries are exercised.
        const uint stack = 0x8000;
        var bus = new WritableCodeBus(code);
        bus.Initialize(code, 0x74017601, 4);     // MOVEQ #1,D2; MOVEQ #1,D3
        bus.Initialize(code + 4, 0x78017a01, 4); // MOVEQ #1,D4; MOVEQ #1,D5
        uint branch = code + 8;
        uint returnAddress = branch + (longDisplacement ? 6u : 4u);
        bus.Initialize(branch, longDisplacement ? 0x61ffu : 0x6100u, 2);
        bus.Initialize(branch + 2, target - (branch + 2), longDisplacement ? 4 : 2);
        bus.Initialize(returnAddress, longDisplacement ? 0x60f0u : 0x60f2u, 2);
        bus.Initialize(target, 0x702a4e75, 4); // MOVEQ #42,D0; RTS
        if (!longDisplacement)
            bus.Initialize(0x20, 0x70634e75, 4); // Low alias would set D0 to 99.

        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true,
            enableUncachedFastRamTraces: true);
        cpu.Reset(code, stack);
        cpu.State.CacheControlRegister = 0x8000;

        Assert.Equal(560, cpu.ExecuteInstructions(560, 300000, new Boundary()));
        Assert.True(cpu.GetJitStatistics().CompiledInstructions > 0);
        Assert.Equal(42u, cpu.State.D[0]);
        Assert.Equal(stack, cpu.State.A[7]);
        var returnWrites = bus.Accesses.Where(a => a.Write && a.Address == stack - 4 && a.Width == 4);
        Assert.Equal(new[] { returnAddress }, returnWrites.Select(a => a.Value).Distinct());
    }

    [Fact]
    public void ReturnLongwordFaultKeepsTheStackAndRetiredPrefix()
    {
        const uint code = 0x00500000;
        const uint stack = 0x8000;
        const uint handler = 0x1000;
        var bus = new FaultingReturnBus(code + 4, stack);
        bus.Initialize(code, 0x2e45, 2); // MOVEA.L D5,A7
        bus.Initialize(code + 2, 0x72ff, 2); // MOVEQ #-1,D1
        bus.Initialize(code + 4, 0x4e75, 2); // RTS
        bus.Initialize(code + 6, 0x60f8, 2); // BRA.S code
        bus.Initialize(stack, code + 6, 4);
        bus.Initialize(8, handler, 4);
        bus.Initialize(handler, 0x4e73, 2);
        using var cpu = M68kJitCore.CreateM68040ForTesting(bus, enableV2: true, enableUncachedFastRamTraces: true);
        cpu.Reset(code, stack);
        cpu.State.D[5] = stack;
        Assert.Equal(400, cpu.ExecuteInstructions(400, 10000, new Boundary()));
        Assert.True(cpu.GetJitStatistics().CompiledInstructions > 0);

        cpu.ResetForBenchmark(code, stack);
        cpu.State.D[1] = 0;
        cpu.State.D[5] = stack;
        var v2Hits = cpu.Counters.V2TraceHits;
        var fallbacks = cpu.Counters.FallbackInstructions;
        bus.RejectReturnRead = true;

        int executed = cpu.ExecuteInstructions(3, 10000, new Boundary());

        Assert.True(cpu.Counters.V2TraceHits > v2Hits);
        Assert.Equal(fallbacks, cpu.Counters.FallbackInstructions);
        Assert.False(bus.RejectReturnRead);
        Assert.Equal(handler, cpu.State.ProgramCounter);
        Assert.Equal(2, cpu.State.LastExceptionVector);
        Assert.Equal(3, executed);
        Assert.Equal(uint.MaxValue, cpu.State.D[1]);
        uint frame = cpu.State.A[7];
        Assert.Equal(stack - 60, frame);
        Assert.Equal(0x7008u, bus.Peek(frame + 6, 2));
        Assert.Equal(code + 4, bus.Peek(frame + 2, 4));
        Assert.Equal(0x0105u, bus.Peek(frame + 12, 2));
        Assert.Equal(stack, bus.Peek(frame + 20, 4));

        Assert.Equal(1, cpu.ExecuteInstructions(1, 10000, new Boundary())); // RTE
        Assert.Equal(code + 4, cpu.State.ProgramCounter);
        Assert.Equal(stack, cpu.State.A[7]);
        Assert.Equal(1, cpu.ExecuteInstructions(1, 10000, new Boundary())); // Retry RTS.
        Assert.Equal(code + 6, cpu.State.ProgramCounter);
        Assert.Equal(stack + 4, cpu.State.A[7]);
    }

    private sealed class Boundary : IM68kBusAccessTraceBatchBoundary, IM68kPureCpuTraceBatchBoundary
    {
        public Action? AtBatchEntry { get; set; }

        public bool BeforeInstruction() => true;
        public void AfterInstruction(long previous, long current) { }

        public bool TryBeginBusAccessTraceBatch(M68kCpuState state, long target, out long batchTarget)
        {
            var onEntry = AtBatchEntry;
            AtBatchEntry = null;
            onEntry?.Invoke();
            batchTarget = target;
            return true;
        }

        public void AfterBusAccessTraceBatch(long previous, long current, int count) { }

        public bool TryBeginPureCpuTraceBatch(M68kCpuState state, long target, out long batchTarget)
            => TryBeginBusAccessTraceBatch(state, target, out batchTarget);

        public void AfterPureCpuTraceBatch(long previous, long current, int count) { }
    }

    private class LeafCallBus(uint leaf, uint stackAddress, uint patchedReturn)
        : WritableCodeBus, IM68kJitFastMemoryBus
    {
        private readonly byte[] _stack = new byte[4];
        protected uint StackAddress => stackAddress;

        public bool TryReadJitZeroWaitMemory(uint address, M68kOperandSize size, out uint value)
        {
            if ((address == leaf && size == M68kOperandSize.Word) ||
                (address == stackAddress && size == M68kOperandSize.Long))
            {
                value = Peek(address, (int)size);
                return true;
            }

            value = 0;
            return false;
        }

        public bool TryWriteJitZeroWaitMemory(uint address, uint value, M68kOperandSize size) => false;

        public bool TryGetJitZeroWaitReadMemory(
            uint address, int count, out byte[] memory, out int offset, out M68kJitMemoryKind kind)
        {
            memory = _stack;
            offset = 0;
            kind = M68kJitMemoryKind.FastRam;
            return address == stackAddress && count == 4;
        }

        public bool TryGetJitZeroWaitWriteMemory(
            uint address, int count, out byte[] memory, out int offset, out M68kJitMemoryKind kind)
            => TryGetJitZeroWaitReadMemory(address, count, out memory, out offset, out kind);

        public void CompleteJitZeroWaitWrite(uint address, int count)
            => Initialize(address, patchedReturn != 0
                ? patchedReturn
                : System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(_stack), count);
    }

    private sealed class FaultingReturnBus(uint leaf, uint stack) : LeafCallBus(leaf, stack, 0), IM68kPhysicalAddressMap
    {
        public bool RejectReturnRead { get; set; }

        public bool IsCpuPhysicalAddressMapped(uint address, int count, M68kBusAccessKind kind)
        {
            if (kind != M68kBusAccessKind.CpuDataRead || !RejectReturnRead ||
                unchecked(StackAddress - address) >= (uint)count)
                return true;

            RejectReturnRead = false;
            return false;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(0xFFF)]
    public void SerializedTtrPollKeepsTimedFetchAndDataTransfersAcrossABranchExit(int offset)
    {
        const uint code = 0x00500000, stack = 0x00700000;
        uint operand = 0x00502000 + (uint)offset;
        const uint initial = 0x1234ABCD;
        var slowBus = new TimedTtrBus(fixedMap: false);
        var fastBus = new TimedTtrBus(fixedMap: true);
        foreach (var bus in new[] { slowBus, fastBus })
        {
            bus.Initialize(code, 0xB0AD, 2); // CMP.L -134(A5),D0
            bus.Initialize(code + 2, 0xFF7A, 2);
            bus.Initialize(code + 4, 0x67FA, 2); // BEQ.S code
            bus.Initialize(code + 6, 0x4E71, 2);
            bus.Initialize(operand, initial, 4);
        }
        var slow = new M68040Interpreter(slowBus, M68020CpuProfile.Ocs68040JitMaxSpeed);
        using var fast = M68kJitCore.CreateM68040ForTesting(fastBus, enableV2: true);
        foreach (var cpu in new IM68kCore[] { slow, fast })
        {
            cpu.Reset(code, stack);
            cpu.State.A[5] = operand + 134;
            cpu.State.D[0] = initial;
            cpu.State.CacheControlRegister = 0x8000_8000;
            cpu.State.M68040Mmu.InstructionTransparentTranslation0 = 0x00FF_C000;
            cpu.State.M68040Mmu.DataTransparentTranslation0 = 0x0000_C040;
        }
        slowBus.TimedReads.Clear();
        fastBus.TimedReads.Clear();
        Assert.False(slow.LogicalBus.CanUseTimedIdentityRead(code, 2));
        for (var i = 0; i < 98; i++)
        {
            if (i == 96)
            {
                Assert.Equal(code, slow.State.ProgramCounter);
                slowBus.Initialize(operand, initial + 1, 4);
                fastBus.Initialize(operand, initial + 1, 4);
            }
            Assert.Equal(slow.ExecuteInstruction(), fast.ExecuteInstruction());
            Assert.Equal(slow.State.ProgramCounter, fast.State.ProgramCounter);
            Assert.Equal(slow.State.NativeCycles, fast.State.NativeCycles);
            Assert.Equal(slow.State.StatusRegister, fast.State.StatusRegister);
        }
        Assert.Equal(code + 6, fast.State.ProgramCounter);
        Assert.Equal(slowBus.TimedReads, fastBus.TimedReads);
        Assert.Contains(fastBus.TimedReads, x => x.Kind == M68kBusAccessKind.CpuInstructionFetch);
        Assert.Contains(fastBus.TimedReads, x => x.Kind == M68kBusAccessKind.CpuDataRead);
        Assert.Equal(0, fast.GetJitStatistics().CompiledInstructions);
    }

    private sealed class TimedTtrBus(bool fixedMap) : WritableCodeBus, IM68kBus, IM68kFixedPhysicalAddressMap
    {
        public readonly List<(uint Address, int Size, M68kBusAccessKind Kind, long Cycle)> TimedReads = [];

        public bool IsCpuPhysicalAddressMapped(uint address, int bytes, M68kBusAccessKind kind) => true;

        public bool TryGetCpuPhysicalAddressMappedRange(M68kBusAccessKind kind, out uint first, out uint last)
        {
            first = 0;
            last = uint.MaxValue;
            return fixedMap;
        }

        public new byte ReadByte(uint address, ref long cycle, M68kBusAccessKind kind)
        {
            TimedReads.Add((address, 1, kind, cycle));
            cycle += 2;
            return base.ReadByte(address, ref cycle, kind);
        }

        public new ushort ReadWord(uint address, ref long cycle, M68kBusAccessKind kind)
        {
            TimedReads.Add((address, 2, kind, cycle));
            cycle += 4;
            return base.ReadWord(address, ref cycle, kind);
        }

        public new uint ReadLong(uint address, ref long cycle, M68kBusAccessKind kind)
        {
            TimedReads.Add((address, 4, kind, cycle));
            return base.ReadLong(address, ref cycle, kind);
        }
    }

    [Fact]
    public void RejectedAsyncRootRetriesAfterCodeChanges()
    {
        const uint code = 0x00500000;
        var bus = new SnapshotBus();
        bus.Initialize(code, 0xD140, 2); // ADDX.W D0,D0 remains interpreter-only.
        bus.Initialize(code + 2, 0x60FC, 2);
        using var jit = M68kJitCore.CreateM68040(bus);
        jit.Reset(code, 0x00700000);
        jit.State.CacheControlRegister = 0x8000;
        var boundary = new Boundary();
        void ExerciseRoot()
        {
            for (var i = 0; i < 128; i++)
            {
                jit.State.ProgramCounter = code;
                Assert.Equal(1, jit.ExecuteInstructions(1, long.MaxValue, boundary));
                Assert.Equal(code + 2, jit.State.ProgramCounter);
            }
        }
        ExerciseRoot();
        Assert.Equal(1, bus.Captures);
        Assert.Equal(0, jit.Counters.AsyncRequestsQueued);
        bus.PatchWord(code, 0xD180); // Now a supported ADDX.L.
        ExerciseRoot();
        Assert.True(bus.Captures >= 2);
        Assert.True(jit.Counters.AsyncRequestsQueued > 0);
    }

    private static (object Compiler, object Gate) GetCompilerAndGate(M68kJitCore jit)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var compiler = typeof(M68kJitCore).GetField("_asyncCompiler", fields)!.GetValue(jit)!;
        return (compiler, compiler.GetType().GetField("_gate", fields)!.GetValue(compiler)!);
    }

    [Fact]
    public void BackloggedDirectCompilerKeepsExecutingAndLimitsInitialGraphs()
    {
        const uint code = 0x00500000;
        var bus = new DirectSnapshotBus();
        using var jit = M68kJitCore.CreateM68040(bus);
        jit.Reset(code, 0x00700000);
        jit.State.CacheControlRegister = 0x8000;
        var boundary = new Boundary();
        var (_, gate) = GetCompilerAndGate(jit);
        // Keep the worker off the queue until all ten loops are pending.
        // The emulation thread can still reenter the lock and report demand.
        lock (gate)
        {
            for (uint i = 0; i < 10; i++)
            {
                // Separate the entries beyond the sequential sampling window.
                uint pc = code + 24 * i;
                bus.Initialize(pc, 0x5280, 2); // ADDQ.L #1,D0
                bus.Initialize(pc + 2, 0x60FC, 2);
                jit.State.ProgramCounter = pc;
                Assert.Equal(512, jit.ExecuteInstructions(512, long.MaxValue, boundary));
                Assert.Equal(pc, jit.State.ProgramCounter);
                Assert.Equal((i + 1) * 256, jit.State.D[0]);
            }
            Assert.Equal(10, jit.Counters.AsyncRequestsQueued);
            Assert.Equal(10, bus.Captures);
            Assert.True(jit.Counters.AsyncPriorityBumps >= 10);
        }

        Assert.True(SpinWait.SpinUntil(() =>
        {
            jit.ExecuteInstructions(1, long.MaxValue, boundary);
            return jit.AsyncCompilationIdle;
        }, TimeSpan.FromSeconds(10)));
        Assert.Equal(10, jit.Counters.AsyncCompletedInstalled);
        Assert.True(jit.Counters.AsyncTier0Installs > 0);
        Assert.True(jit.Counters.AsyncTier1Installs > 0);
    }

    [Fact]
    public void PendingDirectRootGetsPriorityEvenWhenSequentialSamplingSkipsIt()
    {
        const uint code = 0x00500000;
        const uint target = code + 32;
        var bus = new DirectSnapshotBus();
        bus.Initialize(code, 0x5280, 2);
        bus.Initialize(code + 2, 0x60FC, 2);
        bus.Initialize(target - 2, 0x5280, 2);
        bus.Initialize(target, 0x5280, 2);
        bus.Initialize(target + 2, 0x60FC, 2);
        using var jit = M68kJitCore.CreateM68040(bus);
        jit.Reset(code, 0x00700000);
        jit.State.CacheControlRegister = 0x8000;
        var boundary = new Boundary();
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var (compiler, gate) = GetCompilerAndGate(jit);
        uint NextRoot()
        {
            var index = compiler.GetType().GetMethod("FindOldestHighestPriority", fields)!.Invoke(compiler, null);
            var order = compiler.GetType().GetField("_pendingByPriority", fields)!.GetValue(compiler)!;
            var key = order.GetType().GetMethod("GetValueAtIndex")!.Invoke(order, [index])!;
            return (uint)key.GetType().GetProperty("Root")!.GetValue(key)!;
        }

        lock (gate)
        {
            foreach (var pc in new[] { code, target })
            {
                jit.State.ProgramCounter = pc;
                Assert.Equal(256, jit.ExecuteInstructions(256, long.MaxValue, boundary));
            }
            Assert.Equal(2, jit.Counters.AsyncRequestsQueued);
            Assert.Equal(code, NextRoot()); // Equal priority, oldest first.
            for (int i = 0; i < 32; i++)
            {
                jit.State.ProgramCounter = target - 2;
                Assert.Equal(2, jit.ExecuteInstructions(2, long.MaxValue, boundary));
            }
            Assert.Equal(target, NextRoot());
            Assert.Equal(2, bus.Captures);
            Assert.Equal(2, jit.Counters.AsyncRequestsQueued);
        }
    }

    [Fact]
    public void StaleInitialGraphsUseShortBudgetUnlessDemandReturns()
    {
        const uint code = 0x00500000;
        var bus = new DirectSnapshotBus();
        using var jit = M68kJitCore.CreateM68040(bus);
        jit.Reset(code, 0x00700000);
        jit.State.CacheControlRegister = 0x8000;
        var boundary = new Boundary();
        var (compiler, gate) = GetCompilerAndGate(jit);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        uint NextRoot()
        {
            var index = compiler.GetType().GetMethod("FindOldestHighestPriority", flags)!.Invoke(compiler, null);
            var order = compiler.GetType().GetField("_pendingByPriority", flags)!.GetValue(compiler)!;
            var key = order.GetType().GetMethod("GetValueAtIndex")!.Invoke(order, [index])!;
            return (uint)key.GetType().GetProperty("Root")!.GetValue(key)!;
        }
        void Visit(uint root, int times)
        {
            for (int i = 0; i < times; i++)
            {
                jit.State.ProgramCounter = root;
                jit.ExecuteInstructions(1, long.MaxValue, boundary);
            }
        }

        lock (gate)
        {
            for (uint i = 0; i < 18; i++)
            {
                uint root = code + (i < 2 ? 64 * i : 128 + (i - 2) * 8);
                uint adds = i < 2 ? 23u : 1u;
                for (uint n = 0; n < adds; n++)
                    bus.Initialize(root + 2 * n, 0x5280, 2);
                bus.Initialize(root + 2 * adds, i < 2 ? 0x60D0u : 0x60FCu, 2);
                // The first forward step can be skipped by sequential sampling.
                Visit(root, 129);
            }
            Assert.Equal(18, bus.Captures);
            Assert.Equal(code, NextRoot());
            Visit(code, 32);
            Assert.Equal(code, NextRoot());
            Assert.Equal(18, bus.Captures);
        }
        Assert.True(SpinWait.SpinUntil(() =>
        {
            jit.ExecuteInstructions(0, long.MaxValue, boundary);
            return jit.AsyncCompilationIdle;
        }, TimeSpan.FromSeconds(10)));
        var traces = (System.Collections.IDictionary)typeof(M68kJitCore).GetField("_traces", flags)!.GetValue(jit)!;
        int Size(uint pc) => (int)traces[pc]!.GetType().GetProperty("V2InstructionCount")!.GetValue(traces[pc])!;
        Assert.Equal(24, Size(code));
        Assert.Equal(16, Size(code + 64));
        Assert.Equal(2, Size(code + 128));
    }

    [Fact]
    public void InitialTraceWaitsForAnEmptyQueueBeforeSpeculativeExpansion()
    {
        const uint code = 0x00500000, second = code + 96;
        var bus = new DirectSnapshotBus();
        using var jit = M68kJitCore.CreateM68040(bus);
        jit.Reset(code, 0x00700000);
        jit.State.CacheControlRegister = 0x8000;
        var boundary = new Boundary();
        var (_, gate) = GetCompilerAndGate(jit);
        lock (gate)
        {
            foreach (var root in new[] { code, second })
            {
                for (uint n = 0; n < 39; n++)
                    bus.Initialize(root + 2 * n, 0x5280, 2);
                bus.Initialize(root + 78, 0x60B0, 2);
                for (int i = 0; i < 129; i++)
                {
                    jit.State.ProgramCounter = root;
                    jit.ExecuteInstructions(1, long.MaxValue, boundary);
                }
            }
            Assert.Equal(2, bus.Captures);
        }
        Assert.True(SpinWait.SpinUntil(() =>
        {
            jit.ExecuteInstructions(0, long.MaxValue, boundary);
            return jit.AsyncCompilationIdle;
        }, TimeSpan.FromSeconds(10)));
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var traces = (System.Collections.IDictionary)typeof(M68kJitCore).GetField("_traces", flags)!.GetValue(jit)!;
        int Size(uint pc) => (int)traces[pc]!.GetType().GetProperty("V2InstructionCount")!.GetValue(traces[pc])!;
        Assert.Equal(32, Size(code));
        Assert.Equal(40, Size(second));
        jit.State.ProgramCounter = code;
        uint before = jit.State.D[0];
        Assert.Equal(32, jit.ExecuteInstructions(32, long.MaxValue, boundary));
        Assert.Equal(before + 32, jit.State.D[0]);
        Assert.Equal(code + 64, jit.State.ProgramCounter);
    }

    [Fact]
    public void BacklogShortensOnlyLaterInitialTracesAndPreservesFallthrough()
    {
        const uint code = 0x00500000;
        const uint target = code + 192;
        var bus = new DirectSnapshotBus();
        using var jit = M68kJitCore.CreateM68040(bus);
        jit.Reset(code, 0x00700000);
        jit.State.CacheControlRegister = 0x8000;
        var boundary = new Boundary();
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var (_, gate) = GetCompilerAndGate(jit);
        lock (gate)
        {
            for (uint i = 0; i < 9; i++)
            {
                uint pc = i == 0 ? code : i == 8 ? target : code + 48 + (i - 1) * 20;
                int adds = i is 0 or 8 ? 23 : 1;
                for (uint n = 0; n < adds; n++)
                    bus.Initialize(pc + 2 * n, 0x5280, 2); // ADDQ.L #1,D0
                bus.Initialize(pc + 2u * (uint)adds, adds == 1 ? 0x60FCu : 0x60D0u, 2);
                for (int hit = 0; hit < 128; hit++)
                {
                    jit.State.ProgramCounter = pc;
                    jit.ExecuteInstructions(1, long.MaxValue, boundary);
                }
            }
            Assert.Equal(9, jit.Counters.AsyncRequestsQueued);
        }
        Assert.True(SpinWait.SpinUntil(() =>
        {
            jit.ExecuteInstructions(0, long.MaxValue, boundary);
            return jit.AsyncCompilationIdle;
        }, TimeSpan.FromSeconds(10)));

        var traces = (System.Collections.IDictionary)typeof(M68kJitCore).GetField("_traces", fields)!.GetValue(jit)!;
        int Size(uint pc) => (int)traces[pc]!.GetType().GetProperty("V2InstructionCount")!.GetValue(traces[pc])!;
        Assert.Equal(24, Size(code));
        Assert.Equal(16, Size(target));
        jit.State.ProgramCounter = target;
        uint before = jit.State.D[0];
        long hits = jit.Counters.TraceHits;
        Assert.Equal(24, jit.ExecuteInstructions(24, long.MaxValue, boundary));
        Assert.True(jit.Counters.TraceHits > hits);
        Assert.Equal(target, jit.State.ProgramCounter);
        Assert.Equal(before + 23, jit.State.D[0]);
    }

    [Fact]
    public void EquivalentPromotionsStayReservedUntilDrainAndSkipUnchangedGraphs()
    {
        const uint code = 0x00500000;
        var bus = new DirectSnapshotBus();
        bus.Initialize(code, 0x5280, 2);
        bus.Initialize(code + 2, 0x60FC, 2);
        using var jit = M68kJitCore.CreateM68040(bus);
        jit.Reset(code, 0x00700000);
        jit.State.CacheControlRegister = 0x8000;
        var boundary = new Boundary();
        var (compiler, gate) = GetCompilerAndGate(jit);
        void Drain()
        {
            Assert.True(SpinWait.SpinUntil(() =>
            {
                jit.ExecuteInstructions(0, long.MaxValue, boundary);
                return jit.AsyncCompilationIdle;
            }, TimeSpan.FromSeconds(10)));
        }
        lock (gate)
            Assert.Equal(256, jit.ExecuteInstructions(256, long.MaxValue, boundary));
        Drain();

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var traces = (System.Collections.IDictionary)typeof(M68kJitCore).GetField("_traces", flags)!.GetValue(jit)!;
        var trace = traces[code];
        Assert.NotNull(trace);
        var queue = typeof(M68kJitCore).GetMethod("TryQueueAsyncV2Promotion", flags)!;
        void Request(string tier, bool pressure = false)
        {
            var value = Enum.Parse(queue.GetParameters()[1].ParameterType, tier);
            Assert.True((bool)queue.Invoke(jit, [trace, value, pressure, 100])!);
        }

        long queued = jit.Counters.AsyncRequestsQueued;
        lock (gate)
        {
            Request("Tier2");
            Request("Tier3");
            Assert.Equal(queued + 1, jit.Counters.AsyncRequestsQueued);
        }
        var completed = compiler.GetType().GetProperty("HasCompleted")!;
        Assert.True(SpinWait.SpinUntil(() => (bool)completed.GetValue(compiler)!, TimeSpan.FromSeconds(10)));
        Request("Tier3");
        Assert.Equal(queued + 1, jit.Counters.AsyncRequestsQueued);
        Drain();
        Assert.Equal(1, jit.Counters.AsyncNonExpandingPromotionsSkipped);
        Assert.Same(trace, traces[code]);

        // Branch pressure can install an equal-sized intermediate tier.
        Request("Tier2", pressure: true);
        Drain();
        Assert.NotSame(trace, traces[code]);
        Assert.Equal(1, jit.Counters.V2TierPressurePromotions);
    }

    [Fact]
    public void HotShortTraceWaitsForBacklogThenGrowsWithoutBranchPressure()
    {
        const uint code = 0x00500000;
        const uint target = code + 192;
        var bus = new DirectSnapshotBus();
        for (uint pc = code; pc < target; pc += 12)
        {
            bus.Initialize(pc, 0x5280, 2); // ADDQ.L #1,D0
            bus.Initialize(pc + 2, 0x60FC, 2);
        }
        for (uint n = 0; n < 23; n++)
            bus.Initialize(target + 2 * n, 0x5280, 2);
        bus.Initialize(target + 46, 0x60D0, 2);
        using var jit = M68kJitCore.CreateM68040(bus);
        jit.Reset(code, 0x00700000);
        jit.State.CacheControlRegister = 0x8000;
        var boundary = new Boundary();
        var (_, gate) = GetCompilerAndGate(jit);
        void FillQueue(uint start)
        {
            for (uint i = 0; i < 8; i++)
            {
                jit.State.ProgramCounter = start + i * 24;
                Assert.Equal(256, jit.ExecuteInstructions(256, long.MaxValue, boundary));
            }
        }
        void Drain()
        {
            Assert.True(SpinWait.SpinUntil(() =>
            {
                jit.ExecuteInstructions(0, long.MaxValue, boundary);
                return jit.AsyncCompilationIdle;
            }, TimeSpan.FromSeconds(10)));
        }
        void EnterShortTrace(int times)
        {
            for (int i = 0; i < times; i++)
            {
                jit.State.ProgramCounter = target;
                Assert.Equal(16, jit.ExecuteInstructions(16, long.MaxValue, boundary));
                Assert.Equal(target + 32, jit.State.ProgramCounter);
            }
        }

        lock (gate)
        {
            FillQueue(code);
            for (int i = 0; i < 128; i++)
            {
                jit.State.ProgramCounter = target;
                jit.ExecuteInstructions(1, long.MaxValue, boundary);
            }
            Assert.Equal(9, jit.Counters.AsyncRequestsQueued);
        }
        Drain();
        EnterShortTrace(4095);
        Assert.Equal(9, jit.Counters.AsyncRequestsQueued);
        lock (gate)
        {
            FillQueue(code + 12);
            EnterShortTrace(1);
            Assert.Equal(17, jit.Counters.AsyncRequestsQueued);
        }
        Drain();
        lock (gate)
        {
            EnterShortTrace(1024);
            Assert.Equal(18, jit.Counters.AsyncRequestsQueued);
            Assert.Equal(0, jit.Counters.V2TierPromotions);
        }
        Drain();
        Assert.Equal(1, jit.Counters.V2TierPromotions);
        Assert.Equal(0, jit.Counters.V2TierPressurePromotions);
        long hits = jit.Counters.TraceHits;
        long fallback = jit.Counters.FallbackInstructions;
        uint before = jit.State.D[0];
        jit.State.ProgramCounter = target;
        Assert.Equal(24, jit.ExecuteInstructions(24, long.MaxValue, boundary));
        Assert.Equal(hits + 1, jit.Counters.TraceHits);
        Assert.Equal(fallback, jit.Counters.FallbackInstructions);
        Assert.Equal(target, jit.State.ProgramCounter);
        Assert.Equal(before + 23, jit.State.D[0]);
    }

    private sealed class DirectSnapshotBus : SnapshotBus, IM68kJitDirectRamBus
    {
        public bool TryGetJitDirectRamMap(out M68kJitDirectRamMap map)
        {
            map = new([(byte)M68kJitDirectRamBankKind.RealFast], [0], [], new byte[256], 8, realFastIsZeroWait: true);
            return true;
        }

        public void ReplayJitPseudoFastAccesses(ref long cycle, int count, ulong bits) => throw new NotSupportedException();
        public long ReplayJitMove16PseudoFastAccesses(long start, ref long cycle, uint? source, uint? destination)
            => throw new NotSupportedException();
        public void CompleteJitDirectRamWrite(uint address, int count) => throw new NotSupportedException();
    }

    private class SnapshotBus : WritableCodeBus, IM68kJitBus
    {
        public int Captures { get; private set; }

        public new bool TryCaptureJitCodeSnapshot(uint address, int count, out M68kJitCodeSnapshot snapshot)
        {
            Captures++;
            // This bus exposes one 256-byte code page, including for
            // snapshots requested from the middle of that page.
            count = Math.Min(count, 256 - (int)(address & 255));
            var bytes = new byte[count];
            for (var i = 0; i < count; i++)
                bytes[i] = (byte)Peek(address + (uint)i, 1);
            snapshot = new M68kJitCodeSnapshot(address, bytes,
                new M68kCodeGenerationStamp([address & ~255u], [GetJitCodePageGeneration(address)]), []);
            return true;
        }
    }

    private class WritableCodeBus(uint codeBase = 0x00500000) : SparseRecordingBus, IM68kBus, IM68kCodeReader, IM68kJitBus
    {
        private uint _generation;
        public event Action<uint, int>? JitCodeRangeWritten;

        public Action? OnLongTransfer { get; set; }

        public new uint ReadLong(uint address, ref long cycle, M68kBusAccessKind kind)
        {
            cycle += 8;
            OnLongTransfer?.Invoke();
            return base.ReadLong(address, ref cycle, kind);
        }

        public new void WriteLong(uint address, uint value, ref long cycle, M68kBusAccessKind kind)
        {
            cycle += 8;
            OnLongTransfer?.Invoke();
            base.WriteLong(address, value, ref cycle, kind);
        }

        public void PatchWord(uint address, ushort value)
        {
            Initialize(address, value, 2);
            PublishWrite(address, 2);
        }

        public new void WriteWord(uint address, ushort value, ref long cycle, M68kBusAccessKind kind)
        {
            base.WriteWord(address, value, ref cycle, kind);
            PublishWrite(address, 2);
        }

        private void PublishWrite(uint address, int bytes)
        {
            if (!IsJitCodeAddress(address, bytes, M68kBusAccessKind.CpuInstructionFetch))
                return;
            _generation++;
            JitCodeRangeWritten?.Invoke(address, bytes);
        }

        public bool IsJitCodeAddress(uint address, int count, M68kBusAccessKind kind)
            => address >= codeBase && (ulong)address + (uint)count <= (ulong)codeBase + 0x100;

        public bool IsJitReadOnlyCodeAddress(uint address, int count, M68kBusAccessKind kind) => false;
        public ushort ReadJitCodeWord(uint address) => ReadHostWord(address);
        public int HostWordPeeks { get; private set; }
        public ushort ReadHostWord(uint address) { HostWordPeeks++; return (ushort)Peek(address, 2); }
        public uint GetJitCodePageGeneration(uint address) => _generation;

        public bool JitCodeRangeGenerationMatches(uint address, int count, uint first, uint last)
            => first == _generation && last == _generation;

        public bool TryCaptureJitCodeSnapshot(uint address, int count, out M68kJitCodeSnapshot snapshot)
        {
            snapshot = default;
            return false;
        }
    }
}
