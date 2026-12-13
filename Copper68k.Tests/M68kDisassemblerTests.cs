namespace Copper68k.Tests;

public sealed class M68kDisassemblerTests
{
    [Theory]
    [InlineData("4e71", "NOP")]
    [InlineData("60fa", "BRA.B $00000FFC")]
    [InlineData("4eb9 00fc 1234", "JSR $00FC1234.L")]
    [InlineData("4eba 0006", "JSR 6(PC)")]
    [InlineData("4e75", "RTS")]
    [InlineData("51c9 fffa", "DBRA D1,$00000FFC")]
    [InlineData("46fc 2700", "MOVE.W #$2700,SR")]
    [InlineData("33fc 0abc 00df f180", "MOVE.W #$0ABC,$00DFF180.L")]
    [InlineData("48e7 fffe", "MOVEM.L D0-D7/A0-A6,-(A7)")]
    [InlineData("4cdf 7fff", "MOVEM.L (A7)+,D0-D7/A0-A6")]
    [InlineData("4e7a 0801", "MOVEC VBR,D0")]
    [InlineData("61ff 0000 0100", "BSR.L $00001102")]
    [InlineData("2430 1d22 0010 0008", "MOVE.L ([16.W,A0,D1.L*4],8.W),D2")]
    [InlineData("f200 0422", "FADD.X FP1,FP0")]
    [InlineData("f620 9000", "MOVE16 (A0)+,(A1)+")]
    public void DecodesOperandAndLength(string bytes, string expected)
    {
        var words = bytes.Split(' ').Select(s => Convert.ToUInt16(s, 16)).ToArray();
        var instruction = M68kDisassembler.Decode(words, 0x1000, M68kCpuModel.M68040);
        Assert.Equal(expected, instruction.ToString());
        Assert.Equal(words.Length * 2, instruction.Length);
        Assert.Equal(expected.StartsWith("BSR") || expected.StartsWith("JSR"), instruction.IsCall);
        if (words.Length > 1)
            Assert.Equal("DC.W", M68kDisassembler.Decode(words.AsSpan(0, words.Length - 1), 0x1000, M68kCpuModel.M68040).Mnemonic);
    }

    [Fact]
    public void DisplacementAndCallAreModelSensitive()
    {
        var branch = M68kDisassembler.Decode([0x61ff], 0x1000, M68kCpuModel.M68000);
        Assert.True(branch.IsCall);
        Assert.Equal(0x1001u, branch.Target);
        Assert.Equal(2, branch.Length);
        Assert.Equal(0x1008u, M68kDisassembler.Decode([0x4eba, 6], 0x1000, M68kCpuModel.M68000).Target);
        Assert.Equal(0xffff8000u, M68kDisassembler.Decode([0x4eb8, 0x8000], 0x1000, M68kCpuModel.M68010).Target);
    }

    [Fact]
    public void EveryOpcodeIsBoundedIncludingUnavailableExtensions()
    {
        var words = new ushort[M68kDisassembler.MaximumWords];
        Array.Fill(words, (ushort)0x0133);
        foreach (var model in Enum.GetValues<M68kCpuModel>())
        for (var opcode = 0; opcode <= ushort.MaxValue; opcode++)
        {
            words[0] = (ushort)opcode;
            var instruction = M68kDisassembler.Decode(words, 0xfffffffe, model);
            Assert.InRange(instruction.Length, 2, 22);
            Assert.Equal(0, instruction.Length & 1);
            Assert.Equal(2, M68kDisassembler.Decode(words.AsSpan(0, 1), 0x1000, model).Length);
        }
    }
}
