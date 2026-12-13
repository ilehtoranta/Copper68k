/*
 * Copyright (C) 2026 Ilkka Lehtoranta
 * SPDX-License-Identifier: MIT
 */
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CopperFloat;

namespace Copper68k;

/// <summary>Versioned checkpoints at a completed instruction or batch boundary.</summary>
/// <remarks>
/// Pause the execution owner before calling these methods. The bus owner is responsible
/// for memory, peripherals and the machine clock. Restore to a matching CPU and timing
/// profile. Compiled code, profiling counters and bus references are never serialized.
/// </remarks>
public static class M68kCheckpoint
{
    private const int Version = 3;
    private const int MaximumSize = 4 * 1024 * 1024;

    /// <summary>Returns a checksummed CPU image independent of the live processor.</summary>
    public static byte[] Capture(IM68kCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        using var buffer = new MemoryStream();
        buffer.Write("C68K"u8);
        using (var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Version);
            Transfer(core, new CheckpointFields(writer));
        }
        if (buffer.Length > MaximumSize - 32) throw new InvalidDataException("CPU checkpoint is too large.");
        buffer.Write(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
        return buffer.ToArray();
    }

    /// <summary>Restores an image. Invalid or incompatible images leave the processor unchanged.</summary>
    public static void Restore(IM68kCore core, ReadOnlySpan<byte> image)
    {
        ArgumentNullException.ThrowIfNull(core);
        if (image.Length is < 40 or > MaximumSize || !image.StartsWith("C68K"u8) ||
            BinaryPrimitives.ReadInt32LittleEndian(image[4..]) != Version ||
            !CryptographicOperations.FixedTimeEquals(image[^32..], SHA256.HashData(image[..^32])))
            throw new InvalidDataException("Invalid or incompatible Copper68k checkpoint.");
        var rollback = Capture(core);
        try { Apply(core, image); }
        catch
        {
            Apply(core, rollback);
            throw;
        }
    }

    private static void Apply(IM68kCore core, ReadOnlySpan<byte> image)
    {
        using var input = new MemoryStream(image[8..^32].ToArray(), writable: false);
        using var reader = new BinaryReader(input, Encoding.UTF8);
        Transfer(core, new CheckpointFields(reader));
        if (input.Position != input.Length) throw new InvalidDataException("Unexpected trailing CPU checkpoint data.");
    }

    private static void Transfer(IM68kCore core, CheckpointFields fields)
    {
        if (core is not ICheckpointProcessor processor)
            throw new NotSupportedException("This CPU implementation has no checkpoint contract.");
        fields.Require(core.GetType().Name);
        core.State.Transfer(fields);
        processor.TransferPipeline(fields);
    }
}

internal interface ICheckpointProcessor
{
    void TransferPipeline(CheckpointFields fields);
}

// Keep the scalar format little endian and independent of CLR object layout.
// Small immutable value records are encoded by value, including their init-only fields.
internal sealed class CheckpointFields
{
    private readonly BinaryReader? _reader;
    private readonly BinaryWriter? _writer;
    private static readonly JsonSerializerOptions RecordOptions = new()
    {
        IncludeFields = true, IgnoreReadOnlyProperties = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 16
    };

    internal CheckpointFields(BinaryReader reader) => _reader = reader;
    internal CheckpointFields(BinaryWriter writer) => _writer = writer;
    internal bool Loading => _reader != null;

    internal void Require(string value)
    {
        if (_reader == null) _writer!.Write(value);
        else if (_reader.ReadString() != value) throw new InvalidDataException("CPU model or timing profile differs.");
    }

    internal T Record<T>(T value) where T : struct
    {
        if (_reader == null)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, RecordOptions);
            _writer!.Write(bytes.Length);
            _writer.Write(bytes);
            return value;
        }
        var length = _reader.ReadInt32();
        if (length is < 1 or > 65536) throw new InvalidDataException("Invalid CPU record size.");
        var data = new byte[length];
        _reader.BaseStream.ReadExactly(data);
        return JsonSerializer.Deserialize<T>(data, RecordOptions);
    }

    internal bool Field(bool value)
    {
        if (_reader == null) { _writer!.Write(value); return value; }
        return _reader.ReadByte() switch { 0 => false, 1 => true, _ => throw new InvalidDataException("Invalid CPU flag.") };
    }
    internal byte Field(byte value)
    {
        if (_reader == null) { _writer!.Write(value); return value; }
        return _reader.ReadByte();
    }
    internal ushort Field(ushort value)
    {
        if (_reader == null) { _writer!.Write(value); return value; }
        return _reader.ReadUInt16();
    }
    internal int Field(int value)
    {
        if (_reader == null) { _writer!.Write(value); return value; }
        return _reader.ReadInt32();
    }
    internal uint Field(uint value)
    {
        if (_reader == null) { _writer!.Write(value); return value; }
        return _reader.ReadUInt32();
    }
    internal long Field(long value)
    {
        if (_reader == null) { _writer!.Write(value); return value; }
        return _reader.ReadInt64();
    }
    internal ulong Field(ulong value)
    {
        if (_reader == null) { _writer!.Write(value); return value; }
        return _reader.ReadUInt64();
    }
    internal ExtF80 Field(ExtF80 value) => ExtF80.FromBits(Field(value.SignExponent), Field(value.Significand));
}

public sealed partial class M68kCpuState
{
    internal void Transfer(CheckpointFields fields)
    {
        for (var i = 0; i < 8; i++)
        {
            D[i] = fields.Field(D[i]);
            A[i] = fields.Field(A[i]);
        }
        _statusRegister = fields.Field(_statusRegister);
        ProgramCounter = fields.Field(ProgramCounter);
        UserStackPointer = fields.Field(UserStackPointer);
        SupervisorStackPointer = fields.Field(SupervisorStackPointer);
        MasterStackPointer = fields.Field(MasterStackPointer);
        M68020StackModeEnabled = fields.Field(M68020StackModeEnabled);
        M68060StackModeEnabled = fields.Field(M68060StackModeEnabled);
        VectorBaseRegister = fields.Field(VectorBaseRegister);
        SourceFunctionCode = fields.Field(SourceFunctionCode);
        DestinationFunctionCode = fields.Field(DestinationFunctionCode);
        CacheControlRegister = fields.Field(CacheControlRegister);
        CacheAddressRegister = fields.Field(CacheAddressRegister);
        M68060ProcessorConfiguration = fields.Field(M68060ProcessorConfiguration);
        M68060BusControl = fields.Field(M68060BusControl);
        Cycles = fields.Field(Cycles);
        NativeCycles = fields.Field(NativeCycles);
        Halted = fields.Field(Halted);
        Stopped = fields.Field(Stopped);
        LastOpcode = fields.Field(LastOpcode);
        LastInstructionProgramCounter = fields.Field(LastInstructionProgramCounter);
        LastExceptionVector = fields.Field(LastExceptionVector);
        ExceptionSequence = fields.Field(ExceptionSequence);
        FirstExceptionVector = fields.Field(FirstExceptionVector);
        FirstExceptionStackedProgramCounter = fields.Field(FirstExceptionStackedProgramCounter);
        FirstExceptionStatusRegister = fields.Field(FirstExceptionStatusRegister);
        FirstExceptionOpcode = fields.Field(FirstExceptionOpcode);
        FirstExceptionInstructionProgramCounter = fields.Field(FirstExceptionInstructionProgramCounter);
        FirstExceptionD0 = fields.Field(FirstExceptionD0);
        FirstExceptionD1 = fields.Field(FirstExceptionD1);
        FirstExceptionA0 = fields.Field(FirstExceptionA0);
        FirstExceptionA6 = fields.Field(FirstExceptionA6);
        FirstExceptionA7 = fields.Field(FirstExceptionA7);
        LastExceptionStackedProgramCounter = fields.Field(LastExceptionStackedProgramCounter);
        LastExceptionStatusRegister = fields.Field(LastExceptionStatusRegister);
        LastExceptionOpcode = fields.Field(LastExceptionOpcode);
        LastExceptionInstructionProgramCounter = fields.Field(LastExceptionInstructionProgramCounter);
        LastExceptionD0 = fields.Field(LastExceptionD0);
        LastExceptionD1 = fields.Field(LastExceptionD1);
        LastExceptionA0 = fields.Field(LastExceptionA0);
        LastExceptionA6 = fields.Field(LastExceptionA6);
        LastExceptionA7 = fields.Field(LastExceptionA7);
        M68040Fpu.Transfer(fields);
        M68040PendingFpuExceptions.Transfer(fields);
        M68040Mmu.Transfer(fields);
    }
}

internal sealed partial class M68040FpuState
{
    internal void Transfer(CheckpointFields f)
    {
        for (var i = 0; i < FP.Length; i++) FP[i] = f.Field(FP[i]);
        var control = f.Field(Fpcr);
        if (f.Loading) Fpcr = control;
        Fpsr = f.Field(Fpsr);
        Fpiar = f.Field(Fpiar);
        LastStateFrameAddress = f.Field(LastStateFrameAddress);
        LastStateFrameHeader = f.Field(LastStateFrameHeader);
        LastStateFrameSize = f.Field(LastStateFrameSize);
        LastStateFrameRestore = f.Field(LastStateFrameRestore);
        HasExecutedNonConditionalInstruction = f.Field(HasExecutedNonConditionalInstruction);
        StateFrameKind = (M68040FpuFrameKind)f.Field((int)StateFrameKind);
        StateFrameCommand = f.Field(StateFrameCommand);
        StateFrameEffectiveAddress = f.Field(StateFrameEffectiveAddress);
        StateFrameSource = f.Field(StateFrameSource);
        StateFrameDestination = f.Field(StateFrameDestination);
        StateFrameWriteback = f.Field(StateFrameWriteback);
        StateFrameSourceTag = f.Field(StateFrameSourceTag);
        StateFrameDestinationTag = f.Field(StateFrameDestinationTag);
        StateFrameGrs = f.Field(StateFrameGrs);
        StateFrameE1 = f.Field(StateFrameE1);
        StateFrameE3 = f.Field(StateFrameE3);
        StateFrameT = f.Field(StateFrameT);
        StateFrameWritebackExponentBit = f.Field(StateFrameWritebackExponentBit);
    }
}

internal sealed partial class M68040PendingFpuExceptions
{
    internal void Transfer(CheckpointFields f)
    {
        var count = f.Field(_entries?.Count ?? 0);
        if (count is < 0 or > 65536) throw new InvalidDataException("Invalid FPU exception stack.");
        if (f.Loading) _entries = count > 0 ? new(count) : null;
        for (var i = 0; i < count; i++)
        {
            var entry = f.Loading ? null : _entries![i];
            var format = f.Field(entry?.Format ?? 0);
            var vector = f.Field(entry?.Vector ?? 0);
            var pc = f.Field(entry?.ProgramCounter ?? 0u);
            if (f.Loading) _entries!.Add(new(format, vector, pc));
        }
    }
}

internal sealed partial class M68040MmuState
{
    internal void Transfer(CheckpointFields f)
    {
        _tc = f.Field(_tc);
        _srp = f.Field(_srp);
        _urp = f.Field(_urp);
        _itt0 = f.Field(_itt0);
        _itt1 = f.Field(_itt1);
        _dtt0 = f.Field(_dtt0);
        _dtt1 = f.Field(_dtt1);
        Status = f.Field(Status);
        BypassTranslation = f.Field(BypassTranslation);
        Generation = f.Field(Generation);
        foreach (ref var entry in _atc.AsSpan())
        {
            entry.Key = f.Field(entry.Key);
            entry.Descriptor = f.Field(entry.Descriptor);
            entry.Valid = f.Field(entry.Valid);
            entry.UpperWriteProtected = f.Field(entry.UpperWriteProtected);
        }
    }
}
