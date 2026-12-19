using System;

namespace Copper68k;

internal sealed partial class M68kJitCore
{
    private int TryFoldTranslatedFastRamPoll(int remaining, long? target,
        IM68kInstructionBoundary boundary)
    {
        // CMP.L d16(An),Dn followed by BEQ.S to the CMP. A retired
        // backedge is a cheap filter; neither PC nor RAM values are title-specific.
        var root = State.ProgramCounter;
        if (State.LastOpcode != 0x67FA || State.LastInstructionProgramCounter != root + 4 ||
            remaining < 6 || !target.HasValue || target.Value - State.Cycles < 6 ||
            !_minimalCycleTiming || !_hasStablePhysicalMapping || !InstructionCacheEnabled ||
            State.M68040Mmu.TranslationControl != 0 || State.NativeCycles != State.Cycles ||
            (State.StatusRegister & 0xC000) != 0 || _instructionFrequency.Enabled || FallbackAttributionEnabled ||
            _fallback is not M68040Interpreter cpu || cpu.HasPendingM68040MovemContinuation ||
            _fastMemoryBus is not { CanBindUnwatchedFastRam: true } ram ||
            boundary is not IM68kUnobservedRamPollBoundary batch)
            return 0;

        var start = State.Cycles;
        if (!batch.TryBeginUnobservedRamPoll(State, target.Value, out long deadline) ||
            State.Cycles != start || State.NativeCycles != start ||
            State.ProgramCounter != root || State.Stopped || State.Halted)
            return 0;

        // Leave the actual operation at the observable boundary to the
        // scalar path. Bound batch sizes for hosts that also pace execution.
        var span = Math.Min(deadline, target.Value) - start;
        if (span < 7)
            return 0;
        var budget = (int)Math.Min(span - 1, Math.Min(remaining, 256));
        var laps = budget / 2;
        if (laps < 3 || (root & 1) != 0 || root >= 0x01000000 - 32 ||
            (root & 0xFFF) > 0xFE0 ||
            !ram.TryGetJitUnwatchedFastRam(root, 32, out var code, out int offset) ||
            !IsM68040PhysicalAddressMapped(root, 32, M68kBusAccessKind.CpuInstructionFetch))
            return 0;

        ushort cmp = (ushort)((code[offset] << 8) | code[offset + 1]);
        if ((cmp & 0xF1F8) != 0xB0A8 || code[offset + 4] != 0x67 || code[offset + 5] != 0xFA)
            return 0;
        var displacement = unchecked((short)((code[offset + 2] << 8) | code[offset + 3]));
        uint data = unchecked(State.A[cmp & 7] + (uint)displacement);
        if ((data & 3) != 0 || data >= 0x01000000 - 3 ||
            !ram.TryGetJitUnwatchedFastRam(data, 4, out _, out _) ||
            !IsM68040PhysicalAddressMapped(data, 4, M68kBusAccessKind.CpuDataRead))
            return 0;

        // Retire one real lap and require its final timing, flags and
        // control flow to match its entry. The bound ranges are private
        // until the host deadline, and this instruction pair writes no RAM.
        // Leave a final real lap to materialize the fetch/last-timing state.
        var pipeline = cpu.Timing.Pipeline;
        long busCycle = pipeline.BusControllerAvailableNativeCycle;
        long instructionCycle = pipeline.InstructionBoundaryNativeCycle;
        int tail = pipeline.PendingTailCycles;
        bool suppress = pipeline.SuppressNextOverlap;
        ushort sr = State.StatusRegister;
        uint exception = State.ExceptionSequence;
        cpu.ExecuteInstruction();
        int retired = 1;
        if (State.ProgramCounter == root + 4 && State.LastOpcode == cmp &&
            State.ExceptionSequence == exception && !State.Halted && !State.Stopped &&
            State.Cycles < deadline)
        {
            cpu.ExecuteInstruction();
            retired++;
            if (State.ProgramCounter == root && State.LastOpcode == 0x67FA &&
                State.ExceptionSequence == exception && !State.Halted && !State.Stopped &&
                State.StatusRegister == sr && State.Cycles == start + 2 && State.NativeCycles == start + 2 &&
                pipeline.BusControllerAvailableNativeCycle == busCycle + 2 &&
                pipeline.InstructionBoundaryNativeCycle == instructionCycle + 2 &&
                pipeline.PendingTailCycles == tail && pipeline.SuppressNextOverlap == suppress)
            {
                int skipped = 2 * (laps - 2);
                State.Cycles += skipped;
                State.NativeCycles += skipped;
                pipeline.InstructionBoundaryNativeCycle += skipped;
                pipeline.BusControllerAvailableNativeCycle += skipped;
                cpu.ExecuteInstruction();
                cpu.ExecuteInstruction();
                retired += skipped + 2;
            }
        }

        _fallbackFetchSynchronized = true;
        _fallbackExpectedProgramCounter = State.ProgramCounter;
        _classicCompiledBusSynchronized = false;
        batch.AfterBusAccessTraceBatch(start, State.Cycles, retired);
        _counters.FallbackInstructions += retired;
        return retired;
    }
}
