# Copper68k 1.5.38

This release corrects MC68000 JIT timing under bus contention.

- Byte and word MOVE from a postincrement source to a data register now
  complete the required instruction fetch before retirement.
- Register bit operations, quick arithmetic and multiplication retain their
  internal cycles after a delayed refill. Register division performs its
  final fetch after the internal divide.
- Batched CLR with zero-wait code now accounts for the instruction refill
  between the operand read and write.

The package targets .NET 10 and .NET 11 and requires CopperFloat 1.0.0.
