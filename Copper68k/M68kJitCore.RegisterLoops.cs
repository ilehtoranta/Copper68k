/*
 * Copyright (C) 2026 Ilkka Lehtoranta
 * SPDX-License-Identifier: MIT
 */

using System.Collections.Generic;
using System.Reflection.Emit;

namespace Copper68k
{
    internal sealed partial class M68kJitCore
    {
        private static readonly System.Reflection.MethodInfo RecordRegisterLoopBranchesMethod =
            GetInstanceMethod(nameof(RecordRegisterLoopBranches));

        private void RecordRegisterLoopBranches(int laps) => _counters.V2BranchPendingFlagChecks += laps;

        private readonly record struct RegisterLoopFlags(V2PendingFlags Kind, LocalBuilder Destination,
            LocalBuilder Source, LocalBuilder Result, M68kOperandSize Size, bool SetExtend)
        {
            public void Emit(V2EmitContext context)
            {
                if (Kind == V2PendingFlags.Logic)
                    context.EmitSetPendingLogic(Result, Size);
                else
                    context.EmitSetPendingArithmetic(Kind, Destination, Source, Result, Size, SetExtend);
            }
        }

        // Only entered after the usual batch/trace guards. Leave every original label
        // and scalar path intact for partial laps, other entries and precise cutoffs.
        private static void EmitV2RegisterLoop(
            ILGenerator il, V2EmitContext context, M68kDecodedInstruction[] instructions,
            int start, Label[] labels, Dictionary<uint, int> addressToIndex,
            Label exit, uint root, uint codeStart, int byteLength)
        {
            var head = instructions[start].ProgramCounter;
            var end = start;
            var lastExtend = -1;
            while (end < instructions.Length && IsV2RegisterRunInstruction(instructions[end]))
            {
                if (end - start >= 8 || end + 1 == instructions.Length ||
                    GetInstructionFallthrough(instructions[end]) != instructions[end + 1].ProgramCounter)
                    return;
                if ((WrittenRegisterRunFlags(instructions[end]) & M68kCpuState.Extend) != 0)
                    lastExtend = end;
                end++;
            }

            if (end == start)
                return;
            var branch = instructions[end];
            if (branch.Operation != M68kJitOperation.Bcc || branch.Condition is not (6 or 7) ||
                GetBranchTarget(branch) != head)
                return;

            // These producers write a size-masked result. Address arithmetic does
            // not set flags. CMPA always compares longs, even for word sources.
            var producer = instructions[end - 1];
            if (WrittenRegisterRunFlags(producer) == 0 || producer.Operation is not
                (M68kJitOperation.Addq or M68kJitOperation.Subq or M68kJitOperation.Add or
                 M68kJitOperation.Sub or M68kJitOperation.Addi or M68kJitOperation.Subi or
                 M68kJitOperation.Cmp or M68kJitOperation.Cmpi or M68kJitOperation.Cmpa or
                 M68kJitOperation.Tst))
                return;

            // One cycle per instruction in the 040 minimal timing profile. No
            // memory access, fault, flag consumer or callback inside this body.
            var length = end - start + 1;
            var budget = il.DeclareLocal(typeof(long));
            var limit = il.DeclareLocal(typeof(int));
            var laps = il.DeclareLocal(typeof(int));
            var scalar = il.DefineLabel();
            var loop = il.DefineLabel();
            var retire = il.DefineLabel();
            context.EmitGetRegisterRunBudget(budget);
            il.Emit(OpCodes.Ldloc, budget);
            il.Emit(OpCodes.Ldc_I8, (long)length);
            il.Emit(OpCodes.Blt, scalar);
            il.Emit(OpCodes.Ldloc, budget);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Ldc_I4, length);
            il.Emit(OpCodes.Div);
            il.Emit(OpCodes.Stloc, limit);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, laps);

            // Short-lived IL locals keep the loop's register values independent
            // of spills on the surrounding trace's slow paths.
            var outer = (LocalBuilder[])context.DataRegisters.Clone();
            for (var reg = 0; reg < outer.Length; reg++)
            {
                if ((context.LiveDataRegisters & (1 << reg)) == 0)
                    continue;
                context.DataRegisters[reg] = il.DeclareLocal(typeof(uint));
                il.Emit(OpCodes.Ldloc, outer[reg]);
                il.Emit(OpCodes.Stloc, context.DataRegisters[reg]);
            }
            il.MarkLabel(loop);
            context.EmitRegisterRun = true;
            for (var index = start; index < end; index++)
            {
                context.OmitRegisterRunArithmeticFlags = index != end - 1;
                context.OmitRegisterRunExtend = index != lastExtend;
                context.DeferLoopFlags = index == end - 1;
                EmitV2Instruction(il, context, instructions[index], labels, addressToIndex,
                    exit, root, codeStart, byteLength, recordOutOfBlockSideExit: false);
            }
            context.OmitRegisterRunArithmeticFlags = false;
            context.OmitRegisterRunExtend = false;
            context.DeferLoopFlags = false;
            var flags = context.LoopFlags;
            context.EmitRegisterRun = false;
            il.Emit(OpCodes.Ldloc, laps);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, laps);
            EmitFallthroughTest(retire);
            il.Emit(OpCodes.Ldloc, laps);
            il.Emit(OpCodes.Ldloc, limit);
            il.Emit(OpCodes.Blt, loop);

            il.MarkLabel(retire);
            flags.Emit(context);
            for (var reg = 0; reg < outer.Length; reg++)
            {
                if (outer[reg] == context.DataRegisters[reg])
                    continue;
                il.Emit(OpCodes.Ldloc, context.DataRegisters[reg]);
                il.Emit(OpCodes.Stloc, outer[reg]);
                context.DataRegisters[reg] = outer[reg];
            }
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, laps);
            il.Emit(OpCodes.Call, RecordRegisterLoopBranchesMethod);
            il.Emit(OpCodes.Ldloc, laps);
            il.Emit(OpCodes.Ldc_I4, length);
            il.Emit(OpCodes.Mul);
            il.Emit(OpCodes.Stloc, limit);
            il.Emit(OpCodes.Ldloc, context.Executed);
            il.Emit(OpCodes.Ldloc, limit);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, context.Executed);
            il.Emit(OpCodes.Ldloc, context.Cycles);
            il.Emit(OpCodes.Ldloc, limit);
            il.Emit(OpCodes.Conv_I8);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, context.Cycles);
            EmitLoadUIntConstant(il, branch.ProgramCounter);
            il.Emit(OpCodes.Stloc, context.LastInstructionProgramCounter);
            il.Emit(OpCodes.Ldc_I4, branch.Opcode);
            il.Emit(OpCodes.Stloc, context.LastOpcode);

            var fallthrough = il.DefineLabel();
            EmitFallthroughTest(fallthrough);
            context.EmitSetProgramCounter(head);
            il.Emit(OpCodes.Br, labels[start]);
            il.MarkLabel(fallthrough);
            var next = GetInstructionFallthrough(branch);
            context.EmitSetProgramCounter(next);
            EmitV2BranchToTarget(il, context, next, labels, addressToIndex, exit, root,
                codeStart, byteLength, isFallthrough: true, recordOutOfBlockSideExit: false);
            il.MarkLabel(scalar);

            void EmitFallthroughTest(Label target)
            {
                il.Emit(OpCodes.Ldloc, flags.Result);
                var size = flags.Size;
                if (size != M68kOperandSize.Long)
                {
                    EmitLoadUIntConstant(il, M68kCpuState.Mask(size));
                    il.Emit(OpCodes.And);
                }
                il.Emit(branch.Condition == 6 ? OpCodes.Brfalse : OpCodes.Brtrue, target);
            }
        }
    }
}
