/*
 * Copyright (C) 2026 Ilkka Lehtoranta
 * SPDX-License-Identifier: MIT
 */
using System;
using System.IO;
using System.Collections.Generic;

namespace Copper68k;

internal partial class M68kInterpreterCore<TBus, TCpuDataAccess> : ICheckpointProcessor
{
    void ICheckpointProcessor.TransferPipeline(CheckpointFields f)
    {
        var port = (IM68000PipelineStateTransfer)this;
        var pipeline = f.Record(port.ExportM68000PipelineState());
        if (pipeline.PrefetchCount is < 0 or > 2 || !Enum.IsDefined(pipeline.PendingPublicationPhase))
            throw new InvalidDataException("Invalid 68000 prefetch queue.");
        if (f.Loading)
        {
            _instructionFetchWindow = M68kInstructionFetchWindow.Empty;
            if (_fixedPlanRunSlots != null) Array.Clear(_fixedPlanRunSlots);
            port.ImportM68000PipelineState(pipeline);
        }
        _activeInstructionProgramCounter = f.Field(_activeInstructionProgramCounter);
        _instructionTracePending = f.Field(_instructionTracePending);
        _addressErrorDoubleFaultHalted = f.Field(_addressErrorDoubleFaultHalted);
        _stoppedInterruptResumeCycles = f.Field(_stoppedInterruptResumeCycles);
        _instructionInterruptSample = f.Record(_instructionInterruptSample);
        _nextCpuDataAccessDelayCycles = f.Field(_nextCpuDataAccessDelayCycles);
        _deferredCpuBusBatchAdmissionRetryInstructions = f.Field(_deferredCpuBusBatchAdmissionRetryInstructions);
        _instructionEntryBusCycle = f.Field(_instructionEntryBusCycle);
        _instructionEntryPrefetchCount = f.Field(_instructionEntryPrefetchCount);
        _instructionEntryReadyCycle0 = f.Field(_instructionEntryReadyCycle0);
        _instructionEntryReadyCycle1 = f.Field(_instructionEntryReadyCycle1);
        _instructionEntryTimingToken0 = f.Field(_instructionEntryTimingToken0);
        _instructionEntryTimingToken1 = f.Field(_instructionEntryTimingToken1);
        _branchInterruptBoundaryCycle = f.Field(_branchInterruptBoundaryCycle);
        _branchInterruptRequestedCycle = f.Field(_branchInterruptRequestedCycle);
        _branchInterruptRetireCycle = f.Field(_branchInterruptRetireCycle);
        _branchInterruptEntryBusCycle = f.Field(_branchInterruptEntryBusCycle);
        _branchInterruptEntryReadyCycle0 = f.Field(_branchInterruptEntryReadyCycle0);
        _branchInterruptInstructionEntryCycle = f.Field(_branchInterruptInstructionEntryCycle);
        _branchInterruptEntryTimingToken0 = f.Field(_branchInterruptEntryTimingToken0);
        _branchInterruptEntryTimingToken1 = f.Field(_branchInterruptEntryTimingToken1);
        _branchInterruptPredecessorToken = f.Field(_branchInterruptPredecessorToken);
        _branchInterruptRequiresIrcGap = f.Field(_branchInterruptRequiresIrcGap);
        _branchInterruptCapturedDuringDeferredBatch = f.Field(_branchInterruptCapturedDuringDeferredBatch);
        _branchInterruptPendingInternalCycles = f.Field(_branchInterruptPendingInternalCycles);
        if (this is M68010Interpreter later) later.TransferRte(f);
    }
}

internal sealed partial class M68010Interpreter
{
    internal void TransferRte(CheckpointFields f)
    {
        var length = f.Field(_rteInternalWords?.Length ?? 0);
        if (length is < 0 or > 64) throw new InvalidDataException("Invalid 68010 exception frame.");
        if (f.Loading) _rteInternalWords = length == 0 ? null : new ushort[length];
        for (var i = 0; i < length; i++) _rteInternalWords![i] = f.Field(_rteInternalWords[i]);
        _rteFaultAddress = f.Field(_rteFaultAddress);
        _rteSpecialStatus = f.Field(_rteSpecialStatus);
        _rteDataOutput = f.Field(_rteDataOutput);
        _rteDataInput = f.Field(_rteDataInput);
        _rteInstructionInput = f.Field(_rteInstructionInput);
    }
}

internal partial class M68kAdvancedTimingInterpreter : ICheckpointProcessor
{
    void ICheckpointProcessor.TransferPipeline(CheckpointFields f)
    {
        f.Require(_profile.Name);
        if (f.Field(_profile.NativeCyclesPerMachineCycle) != _profile.NativeCyclesPerMachineCycle)
            throw new InvalidDataException("Processor clock ratio differs.");
        _ec020DecodeOverlap = f.Field(_ec020DecodeOverlap);
        _ec020DecodeOverlapPc = f.Field(_ec020DecodeOverlapPc);
        _directHotOpcodeFetched = f.Field(_directHotOpcodeFetched);
        _directHotOpcodeRequiresSynchronization = f.Field(_directHotOpcodeRequiresSynchronization);
        ExecutionBoundaryProgramCounter = f.Field(ExecutionBoundaryProgramCounter);
        ExecutionBoundaryExceptionSequence = f.Field(ExecutionBoundaryExceptionSequence);
        _instructionPipe.Transfer(f);
        _timing.Transfer(f);
        _timedBus.Transfer(f);
        if (this is M68040Interpreter later) later.Transfer040(f);
        if (this is M68060Interpreter last) last.Transfer060(f);
        if (f.Loading)
        {
            if (_hotBlocks != null) Array.Clear(_hotBlocks);
            if (_hotInstructions != null) Array.Clear(_hotInstructions);
        }
    }
}

internal partial class M68040Interpreter
{
    internal void Transfer040(CheckpointFields f)
    {
        _observedPhysicalAddressMapGeneration = f.Field(_observedPhysicalAddressMapGeneration);
        _accessErrorDoubleFaultHalted = f.Field(_accessErrorDoubleFaultHalted);
        ((ICheckpointProcessor)_approximateIntegerFallback).TransferPipeline(f);
    }
}

internal sealed partial class M68060Interpreter
{
    internal void Transfer060(CheckpointFields f)
    {
        _debugInstructionHalted = f.Field(_debugInstructionHalted);
        _pendingFloatingPointException = f.Field(_pendingFloatingPointException);
        _exceptionOperand = f.Field(_exceptionOperand);
    }
}

internal partial struct M68kAdvancedInstructionPipe
{
    internal void Transfer(CheckpointFields f)
    {
        Count = f.Field(Count);
        if (Count is < 0 or > Capacity) throw new InvalidDataException("Invalid instruction pipe length.");
        NextAddress = f.Field(NextAddress);
        _word0 = f.Field(_word0);
        _word1 = f.Field(_word1);
        _word2 = f.Field(_word2);
        _address0 = f.Field(_address0);
        _address1 = f.Field(_address1);
        _address2 = f.Field(_address2);
        _synchronize0 = f.Field(_synchronize0);
        _synchronize1 = f.Field(_synchronize1);
        _synchronize2 = f.Field(_synchronize2);
        if (f.Field(_deferredFault != null))
        {
            var fault = f.Record(_deferredFault?.Fault ?? default);
            if (f.Loading) _deferredFault = new(fault);
        }
        else if (f.Loading) _deferredFault = null;
    }
}

internal sealed partial class M68kTimingEngine
{
    internal void Transfer(CheckpointFields f)
    {
        Pipeline.InstructionBoundaryNativeCycle = f.Field(Pipeline.InstructionBoundaryNativeCycle);
        Pipeline.BusControllerAvailableNativeCycle = f.Field(Pipeline.BusControllerAvailableNativeCycle);
        Pipeline.PendingTailCycles = f.Field(Pipeline.PendingTailCycles);
        Pipeline.SuppressNextOverlap = f.Field(Pipeline.SuppressNextOverlap);
        InstructionCache.Transfer(f);
        DataCache?.Transfer(f);
        _lastInstructionTiming = f.Record(_lastInstructionTiming);
        _lastFlatTimingKey = (M68kInstructionTimingKey)f.Field((int)_lastFlatTimingKey);
        _lastFlatOverlapCycles = f.Field(_lastFlatOverlapCycles);
        _lastFlatStartNativeCycle = f.Field(_lastFlatStartNativeCycle);
        _lastFlatEndNativeCycle = f.Field(_lastFlatEndNativeCycle);
        _lastFlatPendingBusNativeCycle = f.Field(_lastFlatPendingBusNativeCycle);
        _lastTimingIsFlat = f.Field(_lastTimingIsFlat);
    }
}

internal sealed partial class M68kInstructionCache
{
    internal void Transfer(CheckpointFields f)
    {
        Enabled = f.Field(Enabled);
        Frozen = f.Field(Frozen);
        for (var i = 0; i < _tags.Length; i++)
        {
            _tags[i] = f.Field(_tags[i]);
            _valid[i] = f.Field(_valid[i]);
        }
        for (var i = 0; i < _instructionWords.Length; i++) _instructionWords[i] = f.Field(_instructionWords[i]);
    }
}

internal sealed partial class M68kTimedBusAdapter
{
    internal void Transfer(CheckpointFields f)
    {
        _a1200InstructionAddress = f.Field(_a1200InstructionAddress);
        _a1200InstructionLongword = f.Field(_a1200InstructionLongword);
        _fetchHalfLineAddress = f.Field(_fetchHalfLineAddress);
        _fetchFirstLong = f.Field(_fetchFirstLong);
        _fetchSecondLong = f.Field(_fetchSecondLong);
        _fetchValidLongs = f.Field(_fetchValidLongs);
        _fetchMmuGeneration = f.Field(_fetchMmuGeneration);
        _fetchMapGeneration = f.Field(_fetchMapGeneration);
        _fetchSupervisor = f.Field(_fetchSupervisor);
        _exceptionFetchBase = f.Field(_exceptionFetchBase);
        _exceptionFetchNext = f.Field(_exceptionFetchNext);
        _exceptionFetchFirst = f.Field(_exceptionFetchFirst);
        _exceptionFetchSecond = f.Field(_exceptionFetchSecond);
        _exceptionFetchThird = f.Field(_exceptionFetchThird);
        _exceptionFetchFourth = f.Field(_exceptionFetchFourth);
        _exceptionFetchValid = f.Field(_exceptionFetchValid);
    }
}

internal sealed partial class M68kJitCore : ICheckpointProcessor
{
    void ICheckpointProcessor.TransferPipeline(CheckpointFields f)
    {
        f.Require(_cpuModel.ToString());
        if (f.Field(_v2Enabled) != _v2Enabled || f.Field(_uncachedFastRamTraces) != _uncachedFastRamTraces ||
            f.Field(_asyncCompiler is null) != (_asyncCompiler is null))
            throw new InvalidDataException("JIT profile differs.");
        if (_fallback is not ICheckpointProcessor fallback)
            throw new NotSupportedException("The selected JIT fallback has no checkpoint contract.");
        if (f.Loading)
        {
            ClearRuntimeState();
            ResetExecutionStateBookkeeping();
            _instructionFetchWindow = M68kInstructionFetchWindow.Empty;
        }
        fallback.TransferPipeline(f);
        _fallbackFetchSynchronized = f.Field(_fallbackFetchSynchronized);
        _fallbackExpectedProgramCounter = f.Field(_fallbackExpectedProgramCounter);
        _classicCompiledCpuBusCycle = f.Field(_classicCompiledCpuBusCycle);
        _classicCompiledBusSynchronized = f.Field(_classicCompiledBusSynchronized);
        _m68000PipelineStateValid = f.Field(_m68000PipelineStateValid);
        _m68000PipelineState = f.Record(_m68000PipelineState);
        _compiledInstructionPreviousCycle = f.Field(_compiledInstructionPreviousCycle);
        _compiledInstructionCycleFloorActive = f.Field(_compiledInstructionCycleFloorActive);
        _compiledM68040FpuExceptionPending = f.Field(_compiledM68040FpuExceptionPending);

        // A hot trace and the interpreter fallback have distinct timing state.
        // Persist only the dispatch decisions. Re-decode guest memory on the
        // restored bus, without executing instructions or trusting saved IL.
        TransferDispatchMap(f, _hotCounters);
        TransferDispatchMap(f, _blacklist);
        // Keep the checkpoint's root-keyed map even though promotion
        // counters now live on the compiled traces.
        var promotionHits = new Dictionary<uint, int>();
        if (!f.Loading)
            foreach (var trace in _traces.Values)
                if (trace.PromotionHits != 0)
                    promotionHits.Add(trace.Root, trace.PromotionHits);
        TransferDispatchMap(f, promotionHits);
        TransferDispatchMap(f, _v2TraceBranchExits);
        TransferDispatchMap(f, _v2BlockedPromotionTiers);
        var count = f.Field(_traces.Count);
        if (count is < 0 or > 32768) throw new InvalidDataException("Too many JIT roots.");
        if (!f.Loading)
        {
            foreach (var t in _traces.Values)
            {
                f.Field(t.Root);
                f.Field((int)t.V2Tier);
            }
            return;
        }
        for (var i = 0; i < count; i++)
        {
            var root = f.Field(0u);
            var tier = (V2TraceTier)f.Field(0);
            if ((root & 1) != 0 || !Enum.IsDefined(tier) || _traces.ContainsKey(root))
                throw new InvalidDataException("Invalid JIT dispatch root.");
            if (!TryCreateTraceCompilationPlan(root, tier == V2TraceTier.None ? V2TraceTier.Tier0 : tier,
                M68kJitCompileReason.HotRoot, out var plan)) continue;
            var restored = CompileTraceFromPlan(plan);
            if (promotionHits.TryGetValue(root, out var hits))
                restored.PromotionHits = hits;
            AddTrace(restored);
        }
    }

    private static void TransferDispatchMap(CheckpointFields f, Dictionary<uint, int> map)
    {
        var count = f.Field(map.Count);
        if (count is < 0 or > 131072) throw new InvalidDataException("Invalid dispatch table length.");
        if (!f.Loading)
        {
            foreach (var entry in map)
            {
                f.Field(entry.Key);
                f.Field(entry.Value);
            }
            return;
        }
        for (var i = 0; i < count; i++)
            if (!map.TryAdd(f.Field(0u), f.Field(0))) throw new InvalidDataException("Duplicate JIT dispatch entry.");
    }
}
