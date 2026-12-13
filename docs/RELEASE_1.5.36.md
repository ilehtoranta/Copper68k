# Copper68k 1.5.36

- Capture and restore CPU checkpoints at instruction boundaries. Restore memory,
  bus state and machine time separately. See the [API guide](../Copper68k/README.md).
- Decode instructions without reading from the guest bus. Inspect instruction
  lengths, branch targets and calls in a debugger.
- Improve MC68040 interpreter dispatch and retained loops, JIT register loops
  and memory access through mirrored RAM. Fix compiled logical instructions
  that read memory and preserve trace promotion counters across checkpoints.

The package targets .NET 10 and .NET 11 and requires CopperFloat 1.0.0.
