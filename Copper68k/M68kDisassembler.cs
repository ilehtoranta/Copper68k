/*
 * Copyright (C) 2026 Ilkka Lehtoranta
 * SPDX-License-Identifier: MIT
 */
using System;
using System.Collections.Generic;

namespace Copper68k;

/// <summary>One instruction decoded from an immutable view of guest memory.</summary>
/// <param name="Address">Logical instruction address.</param>
/// <param name="Length">Number of bytes including extensions.</param>
/// <param name="Mnemonic">Motorola mnemonic and size, or DC.W for unavailable decoding.</param>
/// <param name="Operands">Formatted operands.</param>
/// <param name="Target">Statically known control-flow destination, if any.</param>
/// <param name="IsCall">A subroutine call with a fall-through return address.</param>
public readonly record struct M68kDisassembly(
    uint Address, int Length, string Mnemonic, string Operands, uint? Target, bool IsCall)
{
    /// <inheritdoc />
    public override string ToString() => Operands.Length == 0 ? Mnemonic : $"{Mnemonic} {Operands}";
}

/// <summary>Side-effect-free Motorola syntax for CPU inspection. Never accesses a live CPU or bus.</summary>
public static class M68kDisassembler
{
    /// <summary>Maximum words needed for the opcode and both full indexed operands.</summary>
    public const int MaximumWords = 11;

    /// <summary>Decodes host-order words starting at <paramref name="address"/>.
    /// Unknown, reserved and truncated instructions return a single DC.W.</summary>
    public static M68kDisassembly Decode(ReadOnlySpan<ushort> words, uint address, M68kCpuModel model)
    {
        if (words.IsEmpty) throw new ArgumentException("Supply at least one opcode.", nameof(words));
        var decoder = new Reader(words, address, model);
        var instruction = decoder.Instruction();
        return decoder.Invalid || instruction.Length == 0
            ? new(address, 2, "DC.W", $"${words[0]:X4}", null, false) : instruction;
    }

    private static readonly string[] Conditions =
        ["T", "F", "HI", "LS", "CC", "CS", "NE", "EQ", "VC", "VS", "PL", "MI", "GE", "LT", "GT", "LE"];
    private static readonly string[] BitOps = ["BTST", "BCHG", "BCLR", "BSET"];
    private static readonly string[] FieldOps = ["BFTST", "BFEXTU", "BFCHG", "BFEXTS", "BFCLR", "BFFFO", "BFSET", "BFINS"];
    private static readonly string[] ShiftOps = ["AS", "LS", "ROX", "RO"];
    private static readonly string[] FConditions =
        ["F", "EQ", "OGT", "OGE", "OLT", "OLE", "OGL", "OR", "UN", "UEQ", "UGT", "UGE", "ULT", "ULE", "NE", "T",
         "SF", "SEQ", "GT", "GE", "LT", "LE", "GL", "GLE", "NGLE", "NGL", "NLE", "NLT", "NGE", "NGT", "SNE", "ST"];

    private ref struct Reader(ReadOnlySpan<ushort> input, uint address, M68kCpuModel model)
    {
        private readonly ReadOnlySpan<ushort> words = input;
        private int _position = 1;
        private uint? _target;
        public bool Invalid;
        private bool Extended => model is not (M68kCpuModel.M68000 or M68kCpuModel.M68010);
        private uint Here => unchecked(address + (uint)(_position * 2));
        private int Op => words[0];
        private int X => (Op >> 9) & 7;
        private int Y => Op & 7;
        private int Mode => (Op >> 3) & 7;
        private int Size => (Op >> 6) & 3;
        private int Cc => (Op >> 8) & 15;
        private bool Reverse => (Op & 0x100) != 0;

        private ushort Word()
        {
            if (_position < words.Length) return words[_position++];
            Invalid = true;
            return 0;
        }
        private uint Long() => ((uint)Word() << 16) | Word();
        private string Immediate(int size) => size switch
        {
            0 => $"#${(byte)Word():X2}", 1 => $"#${Word():X4}", 2 => $"#${Long():X8}",
            3 => $"#${Long():X8}{Long():X8}", _ => $"#${Long():X8}{Long():X8}{Long():X8}"
        };
        private static string R(int reg) => reg < 8 ? $"D{reg}" : $"A{reg & 7}";
        private static string Suffix(int size) => size switch { 0 => ".B", 1 => ".W", 2 => ".L", _ => "" };
        private static int Quick(int value) => (value & 7) == 0 ? 8 : value & 7;
        private static string Pair(string a, string b, bool flip) => flip ? $"{b},{a}" : $"{a},{b}";
        private M68kDisassembly Result(string op, string args = "", bool call = false) =>
            new(address, 2 * _position, op, args, _target, call);

        private string Relative(uint start, int displacement)
        {
            _target = unchecked(start + (uint)displacement);
            return $"${_target:X8}";
        }

        private string Operand(int size, bool control = false) => Ea(Mode, Y, size, control);
        private string Ea(int mode, int reg, int size, bool control = false)
        {
            switch (mode)
            {
                case 0: return $"D{reg}";
                case 1: return $"A{reg}";
                case 2: return $"(A{reg})";
                case 3: return $"(A{reg})+";
                case 4: return $"-(A{reg})";
                case 5: return $"{(short)Word()}(A{reg})";
                case 6: return Index($"A{reg}");
                case 7 when reg == 0:
                    var absolute = Word();
                    if (control) _target = unchecked((uint)(short)absolute);
                    return $"${absolute:X4}.W";
                case 7 when reg == 1:
                    var full = Long();
                    if (control) _target = full;
                    return $"${full:X8}.L";
                case 7 when reg == 2:
                    var pc = Here;
                    var displacement = (short)Word();
                    if (control) _target = unchecked(pc + (uint)displacement);
                    return $"{displacement}(PC)";
                case 7 when reg == 3: return Index("PC");
                case 7 when reg == 4 && !control: return Immediate(size);
                default: Invalid = true; return "";
            }
        }

        private string Index(string basis)
        {
            var ext = Word();
            var index = R(ext >> 12) + ((ext & 0x800) != 0 ? ".L" : ".W");
            var scale = Extended ? (ext >> 9) & 3 : 0;
            if (scale > 0) index += $"*{1 << scale}";
            if (!Extended || (ext & 0x100) == 0) return $"{(sbyte)ext}({basis},{index})";
            var bd = (ext >> 4) & 3;
            var indirect = ext & 7;
            if (bd == 0 || indirect == 4 || (ext & 8) != 0) Invalid = true;
            var inner = new List<string>(3);
            var outer = new List<string>(2);
            if (bd >= 2) inner.Add(Displacement(bd));
            if ((ext & 0x80) == 0) inner.Add(basis);
            if ((ext & 0x40) == 0) (indirect >= 5 ? outer : inner).Add(index);
            if ((indirect & 3) >= 2) outer.Add(Displacement(indirect & 3));
            var inside = inner.Count == 0 ? "0" : string.Join(',', inner);
            if (indirect == 0) return $"({inside})";
            outer.Insert(0, $"[{inside}]");
            return $"({string.Join(',', outer)})";
        }
        private string Displacement(int size) => size == 2 ? $"{(short)Word()}.W" : $"{(int)Long()}.L";

        private static string RegisterList(int mask, bool predecrement)
        {
            var registers = new List<string>();
            for (var i = 0; i < 16; i++)
            {
                if ((mask & (1 << (predecrement ? 15 - i : i))) == 0) continue;
                var first = i;
                while ((i & 7) < 7 && (mask & (1 << (predecrement ? 14 - i : i + 1))) != 0) i++;
                registers.Add(i == first ? R(first) : $"{R(first)}-{R(i)}");
            }
            return registers.Count == 0 ? "#0" : string.Join('/', registers);
        }

        public M68kDisassembly Instruction()
        {
            switch (Op >> 12)
            {
                case 0: return ImmediateGroup();
                case 1: case 2: case 3:
                    var size = (Op >> 12) switch { 1 => 0, 2 => 2, _ => 1 };
                    var dest = Size | ((Op >> 6) & 4);
                    if (dest == 1 && size == 0 || dest == 7 && X > 1) return default;
                    return Result((dest == 1 ? "MOVEA" : "MOVE") + Suffix(size),
                        $"{Operand(size)},{Ea(dest, X, size)}");
                case 4: return Miscellaneous();
                case 5:
                    if (Size < 3)
                        return Result((Reverse ? "SUBQ" : "ADDQ") + Suffix(Size), $"#{Quick(X)},{Operand(Size)}");
                    if (Mode == 1)
                        return Result("DB" + (Cc == 1 ? "RA" : Conditions[Cc]), $"D{Y},{Relative(Here, (short)Word())}");
                    if (Extended && Mode == 7 && Y is 2 or 3 or 4)
                        return Result("TRAP" + Conditions[Cc] + (Y == 4 ? "" : Suffix(Y - 1)), Y == 4 ? "" : Immediate(Y - 1));
                    return Result("S" + Conditions[Cc], Operand(0));
                case 6:
                    var branch = Cc switch { 0 => "BRA", 1 => "BSR", _ => "B" + Conditions[Cc] };
                    var start = Here;
                    var width = (byte)Op switch { 0 => 1, 255 when Extended => 2, _ => 0 };
                    var delta = width switch { 1 => (short)Word(), 2 => (int)Long(), _ => (sbyte)Op };
                    return Result(branch + Suffix(width), Relative(start, delta), Cc == 1);
                case 7: return Reverse ? default : Result("MOVEQ", $"#{(sbyte)Op},D{X}");
                case 10: return Result("LINEA", $"${Op:X4}");
                case 14: return Shift();
                case 15: return Extended ? Coprocessor() : Result("LINEF", $"${Op:X4}");
                default: return BinaryGroup();
            }
        }

        private M68kDisassembly ImmediateGroup()
        {
            if ((Op & 0xf138) == 0x0108)
                return Result("MOVEP" + Suffix(1 + (Size & 1)), Pair($"{(short)Word()}(A{Y})", $"D{X}", Size >= 2));
            if (Reverse || Cc == 8)
            {
                var bit = Reverse ? $"D{X}" : $"#{(byte)Word()}";
                return Result(BitOps[Size], $"{bit},{Operand(Mode == 0 ? 2 : 0)}");
            }
            if (Extended && (Op & 0xffc0) == 0x06c0)
                return Mode == 0 ? Result("RTM", $"D{Y}") : Mode == 1 ? Result("RTM", $"A{Y}") :
                    Result("CALLM", $"#{(byte)Word()},{Operand(2, true)}", true);
            if (Extended && (Op & 0xf9c0) == 0x00c0)
            {
                var ext = Word();
                return Result(((ext & 0x800) == 0 ? "CMP2" : "CHK2") + Suffix(X), $"{Operand(X)},{R(ext >> 12)}");
            }
            if (Extended && (Op & 0xf9c0) == 0x08c0)
            {
                var size = X - 5;
                var first = Word();
                if ((Op & 63) == 60)
                {
                    var second = Word();
                    return Result("CAS2" + Suffix(size), $"D{first & 7}:D{second & 7},D{(first >> 6) & 7}:D{(second >> 6) & 7},({R(first >> 12)}):({R(second >> 12)})");
                }
                return Result("CAS" + Suffix(size), $"D{first & 7},D{(first >> 6) & 7},{Operand(size)}");
            }
            if (Size == 3) return default;
            if (model != M68kCpuModel.M68000 && Cc == 14)
            {
                var ext = Word();
                return Result("MOVES" + Suffix(Size), Pair(Operand(Size), R(ext >> 12), (ext & 0x800) != 0));
            }
            var name = Cc switch { 0 => "ORI", 2 => "ANDI", 4 => "SUBI", 6 => "ADDI", 10 => "EORI", 12 => "CMPI", _ => "" };
            if (name.Length == 0) return default;
            var arg = Immediate(Size);
            if ((Op & 63) == 60 && Cc is 0 or 2 or 10 && Size < 2)
                return Result(name + Suffix(Size), arg + (Size == 0 ? ",CCR" : ",SR"));
            return Result(name + Suffix(Size), $"{arg},{Operand(Size)}");
        }

        private M68kDisassembly Miscellaneous()
        {
            var later = model != M68kCpuModel.M68000;
            switch (Op)
            {
                case 0x4afc: return Result("ILLEGAL");
                case 0x4e70: return Result("RESET");
                case 0x4e71: return Result("NOP");
                case 0x4e72: return Result("STOP", Immediate(1));
                case 0x4e73: return Result("RTE");
                case 0x4e74 when later: return Result("RTD", $"#{(short)Word()}");
                case 0x4e75: return Result("RTS");
                case 0x4e76: return Result("TRAPV");
                case 0x4e77: return Result("RTR");
                case 0x4e7a or 0x4e7b when later:
                    var ext = Word();
                    var control = (ext & 4095) switch
                    {
                        0 => "SFC", 1 => "DFC", 2 => "CACR", 3 => "TC", 4 => "ITT0", 5 => "ITT1", 6 => "DTT0", 7 => "DTT1",
                        8 => "BUSCR", 0x800 => "USP", 0x801 => "VBR", 0x802 => "CAAR", 0x803 => "MSP", 0x804 => "ISP",
                        0x805 => "MMUSR", 0x806 => "URP", 0x807 => "SRP", 0x808 => "PCR", _ => $"${ext & 4095:X3}"
                    };
                    return Result("MOVEC", Pair(control, R(ext >> 12), (Op & 1) != 0));
            }
            switch (Op & 0xfff8)
            {
                case 0x4808 when Extended: return Result("LINK.L", $"A{Y},#{(int)Long()}");
                case 0x4840: return Result("SWAP", $"D{Y}");
                case 0x4848 when later: return Result("BKPT", $"#{Y}");
                case 0x4880: return Result("EXT.W", $"D{Y}");
                case 0x48c0: return Result("EXT.L", $"D{Y}");
                case 0x49c0 when Extended: return Result("EXTB.L", $"D{Y}");
                case 0x4e40: case 0x4e48: return Result("TRAP", $"#{Op & 15}");
                case 0x4e50: return Result("LINK.W", $"A{Y},#{(short)Word()}");
                case 0x4e58: return Result("UNLK", $"A{Y}");
                case 0x4e60: case 0x4e68: return Result("MOVE.L", Pair($"A{Y}", "USP", (Op & 8) != 0));
            }
            switch (Op & 0xffc0)
            {
                case 0x40c0: return Result("MOVE.W", $"SR,{Operand(1)}");
                case 0x42c0 when later: return Result("MOVE.W", $"CCR,{Operand(1)}");
                case 0x44c0: return Result("MOVE.W", $"{Operand(1)},CCR");
                case 0x46c0: return Result("MOVE.W", $"{Operand(1)},SR");
                case 0x4800: return Result("NBCD", Operand(0));
                case 0x4840: return Result("PEA", Operand(2));
                case 0x4ac0: return Result("TAS", Operand(0));
                case 0x4e80: return Result("JSR", Operand(2, true), true);
                case 0x4ec0: return Result("JMP", Operand(2, true));
                case 0x4c00 or 0x4c40 when Extended:
                    var ext = Word();
                    var low = (ext >> 12) & 7;
                    var high = ext & 7;
                    var divide = (Op & 64) != 0;
                    var op = (divide ? "DIV" : "MUL") + ((ext & 0x800) != 0 ? "S" : "U");
                    var wide = (ext & 0x400) != 0;
                    if (divide && !wide && high != low) op += "L";
                    var regs = wide || divide && high != low ? $"D{high}:D{low}" : $"D{low}";
                    return Result(op + ".L", $"{Operand(2)},{regs}");
            }
            if ((Op & 0xfb80) == 0x4880)
            {
                var mask = Word();
                var size = Size - 1;
                return Result("MOVEM" + Suffix(size), Pair(RegisterList(mask, Mode == 4), Operand(size), (Op & 0x400) != 0));
            }
            if (Reverse && Size == 3) return Result("LEA", $"{Operand(2)},A{X}");
            if (Reverse && (Size == 2 || Extended && Size == 0))
                return Result(Size == 2 ? "CHK.W" : "CHK.L", $"{Operand(Size == 2 ? 1 : 2)},D{X}");
            if (Size == 3) return default;
            var name = Cc switch { 0 => "NEGX", 2 => "CLR", 4 => "NEG", 6 => "NOT", 10 => "TST", _ => "" };
            return name.Length == 0 ? default : Result(name + Suffix(Size), Operand(Size));
        }

        private M68kDisassembly BinaryGroup()
        {
            var group = Op >> 12;
            var name = group switch { 8 => "OR", 9 => "SUB", 11 => "CMP", 12 => "AND", _ => "ADD" };
            if (Size == 3)
            {
                if (group is 8 or 12)
                    return Result((group == 8 ? "DIV" : "MUL") + (Reverse ? "S.W" : "U.W"), $"{Operand(1)},D{X}");
                var width = Reverse ? 2 : 1;
                return Result(name + "A" + Suffix(width), $"{Operand(width)},A{X}");
            }
            if (Reverse)
            {
                if (group == 12 && (Op & 0x00f8) is 0x40 or 0x48 or 0x88)
                    return Result("EXG", $"{R(X + (Size == 1 && Mode == 1 ? 8 : 0))},{R(Y + (Mode == 1 ? 8 : 0))}");
                if (group == 11)
                {
                    if (Mode == 1) return Result("CMPM" + Suffix(Size), $"(A{Y})+,(A{X})+");
                    name = "EOR";
                }
                else if (Mode < 2)
                {
                    var pair = Mode == 0 ? $"D{Y},D{X}" : $"-(A{Y}),-(A{X})";
                    if (group is 9 or 13) return Result(name + "X" + Suffix(Size), pair);
                    if (Size == 0) return Result(group == 8 ? "SBCD" : "ABCD", pair);
                    if (group == 8 && Extended) return Result(Size == 1 ? "PACK" : "UNPK", $"{pair},{Immediate(1)}");
                    return default;
                }
            }
            return Result(name + Suffix(Size), Pair(Operand(Size), $"D{X}", Reverse));
        }

        private M68kDisassembly Shift()
        {
            if (Size == 3 && X >= 4)
            {
                if (!Extended) return default;
                var ext = Word();
                var start = (ext >> 6) & 31;
                var width = ext & 31;
                var offset = (ext & 0x800) != 0 ? $"D{start & 7}" : start.ToString();
                var length = (ext & 0x20) != 0 ? $"D{width & 7}" : (width == 0 ? 32 : width).ToString();
                var field = Operand(2) + "{" + offset + ":" + length + "}";
                if (Reverse) field = Pair(field, $"D{(ext >> 12) & 7}", Cc == 15);
                return Result(FieldOps[Cc & 7], field);
            }
            var shift = ShiftOps[Size == 3 ? X : Mode & 3] + (Reverse ? "L" : "R");
            if (Size == 3) return Result(shift + ".W", Operand(1));
            return Result(shift + Suffix(Size), (Mode >= 4 ? $"D{X}" : $"#{Quick(X)}") + $",D{Y}");
        }

        private M68kDisassembly Coprocessor()
        {
            if ((Op & 0xff00) == 0xf600)
            {
                if ((Op & 0x38) == 0x20) return Result("MOVE16", $"(A{Y})+,(A{(Word() >> 12) & 7})+");
                if (Mode < 4) return Result("MOVE16", Pair($"(A{Y})" + (Mode < 2 ? "+" : ""), $"${Long():X8}.L", (Mode & 1) != 0));
            }
            if ((Op & 0xff00) == 0xf400)
            {
                var caches = Size switch { 1 => "DC", 2 => "IC", 3 => "BC", _ => "#0" };
                var scope = (Mode & 3) switch { 1 => "L", 2 => "P", _ => "A" };
                return Result((Mode >= 4 ? "CPUSH" : "CINV") + scope, caches + (scope == "A" ? "" : $",(A{Y})"));
            }
            if ((Op & 0xff00) == 0xf500)
            {
                var name = ((Op >> 3) & 31) switch
                {
                    0 => "PFLUSHN", 1 => "PFLUSH", 2 => "PFLUSHAN", 3 => "PFLUSHA",
                    8 => "PTESTW", 12 => "PTESTR", 9 => "PLPAW", 13 => "PLPAR", _ => ""
                };
                if (name.Length != 0) return Result(name, Mode is 2 or 3 ? "" : $"(A{Y})");
            }
            if ((Op & 0xffc0) == 0xf000)
            {
                var ext = Word();
                if (ext == 0x2400) return Result("PFLUSHA");
                var kind = (ext >> 13) switch { 1 => (ext & 0x1c00) == 0 ? "PLOAD" : "PFLUSH", 4 => "PTEST", _ => "PMOVE" };
                return Result(kind, $"${ext:X4},{Operand(2)}");
            }
            if (X != 1) return Result("LINEF", $"${Op:X4}");
            if (Reverse) return Result(Size == 0 ? "FSAVE" : "FRESTORE", Operand(2));
            if (Size >= 2)
            {
                var target = Relative(Here, Size == 2 ? (short)Word() : (int)Long());
                if ((Op & 63) == 0 && Size == 2 && _target == address + 2)
                {
                    _target = null;
                    return Result("FNOP");
                }
                return Result("FB" + FConditions[Op & 31] + Suffix(Size - 1), target);
            }
            var extension = Word();
            if (Size == 1)
            {
                var cond = FConditions[extension & 31];
                if (Mode == 1) return Result("FDB" + cond, $"D{Y},{Relative(Here, (short)Word())}");
                if (Mode == 7 && Y is 2 or 3 or 4) return Result("FTRAP" + cond, Y == 4 ? "" : Immediate(Y - 1));
                return Result("FS" + cond, Operand(0));
            }
            var source = (extension >> 10) & 7;
            var dest = $"FP{(extension >> 7) & 7}";
            var toMemory = (extension & 0x2000) != 0;
            if ((extension & 0xfc00) == 0x5c00) return Result("FMOVECR.X", $"#${extension & 127:X2},{dest}");
            if ((extension & 0x8000) != 0)
            {
                var data = (extension & 0x4000) != 0;
                var registers = new List<string>();
                if (!data)
                {
                    if ((source & 4) != 0) registers.Add("FPCR");
                    if ((source & 2) != 0) registers.Add("FPSR");
                    if ((source & 1) != 0) registers.Add("FPIAR");
                }
                else if ((extension & 0x800) != 0) registers.Add($"D{(extension >> 4) & 7}");
                else for (var i = 0; i < 8; i++)
                    if ((extension & (1 << ((extension & 0x1000) == 0 ? i : 7 - i))) != 0) registers.Add($"FP{i}");
                return Result(data ? "FMOVEM.X" : "FMOVEM.L", Pair(Operand(2), string.Join('/', registers), toMemory));
            }
            var memory = (extension & 0x4000) != 0;
            var suffix = memory ? "." + "LSXPWDBP"[source] : ".X";
            var size = source switch { 6 => 0, 4 => 1, 0 or 1 => 2, 5 => 3, _ => 4 };
            if (toMemory) return Result("FMOVE" + suffix, $"{dest},{Operand(size)}");
            var arg = memory ? Operand(size) : $"FP{source}";
            var fn = (extension & 127) switch
            {
                0 => "MOVE", 1 => "INT", 2 => "SINH", 3 => "INTRZ", 4 => "SQRT", 6 => "LOGNP1", 8 => "ETOXM1",
                9 => "TANH", 10 => "ATAN", 12 => "ASIN", 13 => "ATANH", 14 => "SIN", 15 => "TAN", 16 => "ETOX",
                17 => "TWOTOX", 18 => "TENTOX", 20 => "LOGN", 21 => "LOG10", 22 => "LOG2", 24 => "ABS", 25 => "COSH",
                26 => "NEG", 28 => "ACOS", 29 => "COS", 30 => "GETEXP", 31 => "GETMAN", 32 => "DIV", 33 => "MOD",
                34 => "ADD", 35 => "MUL", 36 => "SGLDIV", 37 => "REM", 38 => "SCALE", 39 => "SGLMUL", 40 => "SUB",
                >= 48 and <= 55 => "SINCOS", 56 => "CMP", 58 => "TST", 64 => "SMOVE", 65 => "SSQRT",
                68 => "DMOVE", 69 => "DSQRT", 88 => "SABS", 90 => "SNEG", 92 => "DABS", 94 => "DNEG",
                96 => "SDIV", 98 => "SADD", 99 => "SMUL", 100 => "DDIV", 102 => "DADD", 103 => "DMUL",
                104 => "SSUB", 108 => "DSUB", _ => ""
            };
            if (fn == "") return default;
            if (fn == "SINCOS") dest = $"FP{extension & 7}:" + dest;
            return Result("F" + fn + suffix, fn == "TST" ? arg : $"{arg},{dest}");
        }
    }
}
