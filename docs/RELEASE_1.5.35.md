# Copper68k 1.5.35

## CPU timing

- On the A1200 68EC020 profile, cached indirect and postincrement
  `CMP.W` and `MOVE.W` to data registers count blocking reads within the
  instruction budget. Longer waits still delay completion.
  [Timing changes and tests](https://github.com/ilehtoranta/Copper68k/commit/e7fe0c79faf22093f5ea192186ef7115b008aab7)

- MC68010 immediate `MOVE.L` through `(An)` or `(An)+` keeps the successor
  opcode queued and refills after both destination writes. [Timing fixes and tests](https://github.com/ilehtoranta/Copper68k/pull/5)
- MC68000 long `MOVE` keeps the operand-phase interrupt poll active through a
  waited low-word store, sampling IPL at the last denied bus slot and preserving
  write order and the successor refill. [Timing fixes and tests](https://github.com/ilehtoranta/Copper68k/pull/5)

## MC68040 interpreter

- Reduce translated dispatch overhead and optimize quick long arithmetic in the
  advanced interpreter. [Interpreter changes and regression coverage](https://github.com/ilehtoranta/Copper68k/pull/4)
- Keep identity-mapped transparent translation reads on the timed bus fast
  path. [Transparent translation changes](https://github.com/ilehtoranta/Copper68k/commit/59bc7d6b)

The release keeps the `Copper68k` package ID, MIT license, .NET 10 and .NET 11
targets, and exact `CopperFloat` 1.0.0 dependency. Source Link points to the
standalone repository. Published 1.5.34 remains the API compatibility baseline
for release review.

Consumers using the local 1.5.35-ec020.1 package can switch to 1.5.35.
