using System;

namespace Copper68k
{
    internal sealed partial class M68kJitCore
    {
        private sealed record TimedLoopEntry(uint Entry, CompiledTrace Code, uint? ReadPc, uint LastEntry = 0)
        {
            public bool IsScan => LastEntry != 0;

            public bool Accepts(uint pc, bool forcedExit) => IsScan
                ? !forcedExit && pc >= Entry && pc <= LastEntry
                : pc == Entry;
        }

        private static readonly System.Reflection.MethodInfo ReadFixedWordMethod =
            RequiredV2MemoryHelper(nameof(ReadFixedWord), typeof(long), typeof(uint));

        // Match M68040Interpreter.TryExecuteApproximateInstruction for OR.W (An),Dn.
        // The logical bus completes the transfer at its real slot. The fixed profile
        // retires at instruction start + 1 and returns to the host before more work.
        private uint ReadFixedWord(long requestCycle, uint address)
            => ((M68040Interpreter)_fallback).LogicalBus.ReadWord(
                address, ref requestCycle, M68kBusAccessKind.CpuDataRead);

        // A device edge can split a read-only scan. After a timed load, a
        // separate register continuation can finish with
        // one memory-source OR, but never crosses that read or a posted write.
        private static TimedLoopEntry? CompileTimedContinuation(M68kTraceCompilationPlan plan)
        {
            var graph = plan.V2Trace;
            if (!plan.MinimalCycleTiming || !plan.GuardCodeWrites || !graph.HasInternalLoop ||
                graph.PureCpuBatchEligible || graph.CodeStart != plan.Root)
                return null;

            var code = graph.Instructions;
            if (plan.V2BusGraphEnabled && code.Length >= 5 &&
                code[0].Operation == M68kJitOperation.Movea && code[0].Source.Kind == M68kJitEaKind.DataRegister &&
                code[1].Operation == M68kJitOperation.Cmp && TryGetV2FastReadOnlyMemoryEa(code[1], out _) &&
                code[2].Operation == M68kJitOperation.Bcc && GetBranchTarget(code[2]) > code[4].ProgramCounter &&
                code[3].Operation == M68kJitOperation.Move && TryGetV2FastReadOnlyMemoryEa(code[3], out _) &&
                code[4].Operation == M68kJitOperation.Bcc && GetBranchTarget(code[4]) == plan.Root)
            {
                // A device edge can split a pointer scan after any instruction.
                // Keep the backedge outside the suffix so the normal loop guards
                // run again before the next iteration.
                for (int i = 1; i <= 4; i++)
                    if (code[i].ProgramCounter != GetInstructionFallthrough(code[i - 1]))
                        return null;
                var suffix = code[1..5];
                GetV2RegisterMasks(suffix, out var d, out var a, out var dd, out var da);
                // Reuse the exact-PC entry dispatch and read-only rollback.
                // A zero-wait miss leaves the timed instruction unretired.
                var scan = CompileV2Pure(suffix[0].ProgramCounter, graph.Tier, suffix,
                    graph.CodeStart, graph.ByteLength, true, d, a, dd, da,
                    m68040TranslationChecksEnabled: false, useM68020BriefIndexedAddressing: true,
                    deferM68000CycleFloor: false, preserveM68000Pipeline: false,
                    minimalCycleTiming: true, fastRamFusion: true);
                return new TimedLoopEntry(suffix[0].ProgramCounter, scan, null, suffix[^1].ProgramCounter);
            }

            int load = 0;
            while (load < code.Length && IsV2RegisterRunInstruction(code[load]))
                load++;
            if (load == code.Length || code[load].Operation != M68kJitOperation.Move ||
                code[load].Source.Kind != M68kJitEaKind.AddressIndirect ||
                code[load].Destination.Kind != M68kJitEaKind.DataRegister)
                return null;

            int first = load + 1, end = first;
            while (end < code.Length && code[end].ProgramCounter == GetInstructionFallthrough(code[end - 1]) &&
                   (IsV2RegisterRunInstruction(code[end]) ||
                    code[end].Operation is M68kJitOperation.Bcc or M68kJitOperation.Dbcc))
                end++;
            if (end - first < 2)
                return null;

            uint? readPc = null;
            if (end < code.Length && code[end].ProgramCounter == GetInstructionFallthrough(code[end - 1]) &&
                (code[end].Opcode & 0xF1F8) == 0x8050) // OR.W (An),Dn
                readPc = code[end++].ProgramCounter;

            var body = code[first..end];
            GetV2RegisterMasks(body, out var data, out var address, out var dirtyData, out var dirtyAddress);
            var compiled = readPc.HasValue
                ? CompileV2BusAccessBatch(body[0].ProgramCounter, graph.Tier, body, graph.CodeStart, graph.ByteLength,
                    true, false, data | dirtyData, address | dirtyAddress, dirtyData, dirtyAddress,
                    m68040TranslationChecksEnabled: false, m68040DirectRamEnabled: false,
                    guardCodeWrites: true, minimalCycleTiming: true, terminalFixedWordRead: true)
                : CompileV2Pure(body[0].ProgramCounter, graph.Tier, body, graph.CodeStart, graph.ByteLength,
                    false, data | dirtyData, address | dirtyAddress, dirtyData, dirtyAddress,
                    m68040TranslationChecksEnabled: false, useM68020BriefIndexedAddressing: true,
                    deferM68000CycleFloor: false, preserveM68000Pipeline: false,
                    minimalCycleTiming: true, fastRamFusion: false);
            return new TimedLoopEntry(body[0].ProgramCounter, compiled, readPc);
        }

        private int ResumeTimedLoop(TraceEntry owner, TimedLoopEntry resume, int remaining, long target,
            IM68kBusAccessTraceBatchBoundary boundary, M68040Interpreter cpu)
        {
            var pc = State.ProgramCounter;
            var start = State.Cycles;
            _guardedBatchMustExit = false;
            if (pc - owner.CodeStart >= owner.ByteLength ||
                !boundary.TryBeginBusAccessTraceBatch(State, target, out var deadline) ||
                _guardedBatchMustExit || State.ProgramCounter != pc || State.Halted || State.Stopped ||
                (State.StatusRegister & _architecturalTraceMask) != 0 ||
                cpu.HasPendingM68040MovemContinuation ||
                cpu.Timing.NextBusRequestMachineCycle > State.Cycles ||
                !UsesM68040TranslationDispatch || !CanTraceTransparentFastRam(pc) ||
                !_traces.TryGetValue(owner.Root, out var current) || !ReferenceEquals(current, owner) ||
                !TryValidateTraceGeneration(owner.Root, ref current) ||
                _v2DisabledRoots.Contains(owner.Root) || _instructionFrequency.Enabled)
                return 0;

            // The generated entry checks the exact successor PC. Never carry a
            // branch handoff from this isolated fragment into another batch.
            int count;
            bool fault = false;
            try
            {
                count = resume.Code(this, remaining, Math.Min(target, deadline), boundary);
            }
            catch (M68040MmuFaultException ex) when (ex.CompiledInstructionsBeforeFault >= 0)
            {
                DeliverM68040CompiledMmuFault(ex.Fault, owner.Root);
                count = ex.CompiledInstructionsBeforeFault + 1;
                fault = true;
            }
            ClearPendingV2OutOfBlockBranch();
            if (count > 0)
            {
                _fallbackFetchSynchronized = false;
                cpu.Timing.SynchronizeNativeToMachine();
                boundary.AfterBusAccessTraceBatch(start, State.Cycles, count);
                var retired = fault ? count - 1 : count;
                var reads = resume.IsScan ? retired :
                    !fault && resume.ReadPc == State.LastInstructionProgramCounter ? 1 : 0;
                _counters.DirectIlInstructions += retired;
                _counters.DirectCpuIlInstructions += retired - reads;
                _counters.DirectMemoryIlInstructions += reads;
                _counters.V2BusAccessBatchExecutions++;
                _counters.V2BusAccessBatchInstructions += count;
                _counters.V2BusAccessBatchBoundaryCallsSaved += count - 1;
            }
            return count;
        }
    }
}
