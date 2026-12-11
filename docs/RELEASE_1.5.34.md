# Copper68k 1.5.34

Copper68k 1.5.34 is the first release prepared from the standalone Copper68k
repository. It retains the public API from 1.5.33.
The NuGet package keeps the `Copper68k` ID, MIT license, .NET 10 and .NET 11
targets, and exact `CopperFloat` 1.0.0 dependency. Package repository metadata
and Source Link point to the new repository.

- MC68000 `CHK.W` sets Z from the checked word on both the in-range and
  exception paths.
- Amiga 68020 profiles classify the CIA-B register page as byte-wide.

CopperMod and CopperScreen can adopt 1.5.34 in their normal dependency updates.
Both currently pin 1.5.33. CopperMod still retains the previous CPU source and
the original release history.

The standalone CI checks the CPU and JIT suite, accepted synthetic coverage,
package contents, and API compatibility against published 1.5.33. External
hardware and optional reference fixtures are outside this release's verification.
