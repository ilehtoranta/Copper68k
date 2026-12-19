# Copper68k 1.5.37

- Fix posted-write accounting on the A1200 and CD32 EC020 profile. A store can
  overlap internal work with the previous transfer, but cannot retire before
  that transfer finishes. This prevents a cached store loop from driving two
  video fields of bus activity in a single field of CPU time.
- Improve MC68040 JIT cold compilation and promote frequently executed
  shortened traces.

The package targets .NET 10 and .NET 11 and requires CopperFloat 1.0.0.
