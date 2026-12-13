/*
 * Copyright (C) 2026 Ilkka Lehtoranta
 * SPDX-License-Identifier: MIT
 */

using System;
using System.Buffers.Binary;

namespace Copper68k;

// An uncached 040 can retain at most three consecutive instruction words.
// Decode the operands once per batch after a taken back edge. The last arithmetic
// operation writes all five flags, and EQ/NE only consumes its zero result.
internal readonly record struct M68040RetainedLoop(
    M68040RetainedLoop.Arithmetic First, M68040RetainedLoop.Arithmetic Last, bool BranchOnZero)
{
    internal readonly record struct Arithmetic(
        byte Destination, byte Source, byte Immediate, bool Subtract, bool Memory)
    {
        internal static Arithmetic? Decode(in M68kAdvancedHotInstruction instruction)
        {
            var opcode = instruction.Opcode;
            var low = (byte)(opcode & 7);
            var high = (byte)((opcode >> 9) & 7);
            var quick = high == 0 ? (byte)8 : high;
            return instruction.Kind switch
            {
                M68kAdvancedFastKind.AddqLongData => new(low, 0, quick, false, false),
                M68kAdvancedFastKind.SubqLongData => new(low, 0, quick, true, false),
                M68kAdvancedFastKind.AddqLongAddressIndirect => new(low, 0, quick, false, true),
                M68kAdvancedFastKind.AddLongDataToData => new(high, low, 0, false, false),
                M68kAdvancedFastKind.SubLongDataToData => new(high, low, 0, true, false),
                _ => null
            };
        }
    }

    internal static M68040RetainedLoop Decode(ReadOnlySpan<M68kAdvancedHotInstruction> body)
    {
        if (body.Length is not (2 or 3) || (body[0].Address & 7) + body.Length * 2 > 6)
            return default;
        ref readonly var branch = ref body[^1];
        if (branch.Kind != M68kAdvancedFastKind.ByteBranch ||
            (branch.Opcode >> 8) is not (0x66 or 0x67) ||
            unchecked(branch.Address + 2 + (uint)(sbyte)branch.Opcode) != body[0].Address)
            return default;

        var first = body.Length == 3 ? Arithmetic.Decode(in body[0]) : new Arithmetic();
        if (first is null || Arithmetic.Decode(in body[^2]) is not { Memory: false } last)
            return default;

        return new(first.Value, last, (branch.Opcode >> 8) == 0x67) { Enabled = true };
    }

    internal bool Enabled { get; init; }
}

internal partial class M68kAdvancedTimingInterpreter
{
    private bool CanRunRetainedLoop(ReadOnlySpan<M68kAdvancedHotInstruction> body, long before, bool memory)
        => State.Cycles == before && State.ProgramCounter == body[0].Address &&
           !State.Halted && !State.Stopped && (State.StatusRegister & 0xC000) == 0 &&
           !_instructionFrequency.Enabled && _instructionPipe.IsEmpty &&
           _instructionPipe.DeferredFaultAt(State.ProgramCounter) is null && !HasPendingM68040MovemContinuation &&
           State.M68040Mmu.DirectIdentityAccessEnabled && _timing.NextBusRequestMachineCycle <= before &&
           (!memory || _timing.DataCache?.Enabled != true) &&
           _timedBus.RetainsM68040Loop(body);

    private bool TryRunRetainedLoop(IM68kInstructionBoundary boundary, long deadline,
        int remaining, out int executed)
    {
        executed = 0;
        var start = State.ProgramCounter;
        var distance = unchecked(State.LastInstructionProgramCounter - start);
        if (distance is not (2 or 4) || (start & 1) != 0)
            return false;

        // Decode the words held by the CPU, even if a store changed backing
        // RAM during the first lap. CanRunRetainedLoop validates them again
        // after the host grants a batch.
        int count = 1 + (int)(distance / 2);
        if (remaining < count || (start & 7) + count * 2 > 6) return false;
        Span<M68kAdvancedHotInstruction> body = stackalloc M68kAdvancedHotInstruction[count];
        for (int i = 0; i < count; ++i)
        {
            uint pc = start + (uint)(i * 2);
            var opcode = _timedBus.HeldM68040Word(pc);
            body[i] = new(pc, opcode, (M68kAdvancedFastKind)_fastKinds[opcode], 2);
        }
        return TryExecuteRetainedLoop(body, boundary, deadline, remaining, out executed);
    }

    private bool TryExecuteRetainedLoop(ReadOnlySpan<M68kAdvancedHotInstruction> body,
        IM68kInstructionBoundary boundary, long deadline, int remaining, out int executed)
    {
        executed = 0;
        int count = body.Length;
        var loop = M68040RetainedLoop.Decode(body);
        if (!loop.Enabled || body[^1].Opcode != State.LastOpcode) return false;
        var before = State.Cycles;
        if (before < 0 || before > long.MaxValue / 4 - remaining ||
            deadline < before + count || !CanRunRetainedLoop(body, before, loop.First.Memory))
            return false;

        var cpu = boundary as IM68kPureCpuTraceBatchBoundary;
        var bus = boundary as IM68kBusAccessTraceBatchBoundary;
        long granted;
        IM68kJitDirectRamBus? direct = null;
        Span<byte> operand = default;
        uint address = 0;
        if (loop.First.Memory)
        {
            address = State.A[loop.First.Destination];
            if (bus is null || _bus is not M68040LogicalBus logical ||
                !logical.CanUseDirectIdentityAccess(address, 4) ||
                logical.PhysicalBus is not IM68kJitDirectRamBus ram ||
                !ram.TryGetJitDirectRamMap(out var map) ||
                !map.TryGetZeroWaitLong(address, out operand) ||
                !bus.TryBeginBusAccessTraceBatch(State, deadline, out granted))
                return false;
            direct = ram;
        }
        else if (cpu is null || !cpu.TryBeginPureCpuTraceBatch(State, deadline, out granted))
            return false;

        // Only retire complete iterations. The regular interpreter handles
        // a short grant, a partial last lap, or a change at the boundary.
        var end = Math.Min(deadline, granted);
        if (end <= before || !CanRunRetainedLoop(body, before, loop.First.Memory) ||
            (direct != null && State.A[loop.First.Destination] != address))
            return false;
        int limit = (int)Math.Min(end - before, remaining) / count;
        if (limit == 0) return false;

        var registers = State.D;
        int laps = 0;
        uint destination, source, result;
        bool taken;
        // Bind operands once. Register sources stay live across both operations,
        // including aliases of either destination.
        uint firstImmediate = loop.First.Immediate, lastImmediate = loop.Last.Immediate;
        ref uint firstSource = ref (firstImmediate == 0 ? ref registers[loop.First.Source] : ref firstImmediate);
        ref uint lastSource = ref (lastImmediate == 0 ? ref registers[loop.Last.Source] : ref lastImmediate);
        ref uint accumulator = ref registers[loop.First.Destination];
        ref uint counter = ref registers[loop.Last.Destination];
        do
        {
            if (direct != null)
            {
                // Commit each store, including the host's invalidation hook.
                var value = BinaryPrimitives.ReadUInt32BigEndian(operand);
                BinaryPrimitives.WriteUInt32BigEndian(operand, unchecked(value + firstImmediate));
                direct.CompleteJitDirectRamWrite(address, 4);
            }
            else if (count == 3)
                accumulator = unchecked(loop.First.Subtract ? accumulator - firstSource : accumulator + firstSource);

            destination = counter;
            source = lastSource;
            result = counter = unchecked(loop.Last.Subtract ? destination - source : destination + source);
            taken = (result == 0) == loop.BranchOnZero;
            laps++;
        } while (taken && laps < limit);

        if (loop.Last.Subtract) SetFastLongSubtractFlags(destination, source, result);
        else SetFastLongAddFlags(destination, source, result);

        // In the fixed 25 MHz profile each instruction starts on a rounded
        // machine cycle and costs one native tick. The last memory access is
        // at the start of the final lap. Retire the branch with normal timing.
        executed = laps * count;
        if (direct != null) _timing.RecordPostedBusCompletion(before + executed - count);
        State.Cycles = before + executed - 1;
        ref readonly var branch = ref body[^1];
        State.ProgramCounter = branch.Address;
        ExecutionBoundaryProgramCounter = branch.Address;
        ExecutionBoundaryExceptionSequence = State.ExceptionSequence;
        BeginInstruction(branch.Opcode);
        State.ProgramCounter = taken ? body[0].Address : unchecked(branch.Address + 2);
        CompleteFastTiming(taken ? M68kInstructionTimingKey.BranchByteTaken :
            M68kInstructionTimingKey.BranchByteNotTaken);

        if (direct != null) bus!.AfterBusAccessTraceBatch(before, State.Cycles, executed);
        else cpu!.AfterPureCpuTraceBatch(before, State.Cycles, executed);
        return true;
    }
}
