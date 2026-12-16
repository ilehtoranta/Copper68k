# Copper68k — Motorola 68k CPU emulator and JIT compiler

Copper68k is an MIT-licensed, embeddable Motorola 68000-family CPU emulation
library written in C# for .NET 10 and .NET 11. It provides cycle-aware
interpreters and an opt-in MC68040 JIT dynamic recompiler. CopperMod and
CopperScreen use the same `Copper68k` NuGet package.

[Project homepage](https://ilehtoranta.github.io/Copper68k/) · [Application benchmarks](benchmarks/applications/) · [MC68040 benchmark comparisons](benchmarks/comparison/)

This repository preserves the CPU development history from CopperMod. See the
[1.5.36 release notes](docs/RELEASE_1.5.36.md) and the
[first standalone release notes](docs/RELEASE_1.5.34.md).

## Install from NuGet

```sh
dotnet add package Copper68k
```

See the [integration example and bus contract](Copper68k/README.md#quick-start)
and [MC68040 JIT setup](Copper68k/README.md#mc68040-jit). Hosts own memory,
devices, cycle accounting and code invalidation. The core depends on the exact
`CopperFloat` 1.0.0 package; it does not depend on CopperMod or CopperScreen.

| Capability | Scope |
| --- | --- |
| Interpreter models | MC68000, MC68010, 68EC020, MC68020, MC68030, MC68040, MC68060 |
| JIT | Opt-in MC68040; requires `IM68kJitBus` |
| Integration | Host-provided memory bus, interrupt and reset APIs |
| Qualification | Accepted synthetic coverage plus separately gated external reference suites |
| License | MIT; original copyright and third-party notices retained |

Implemented behavior is not a claim of complete hardware qualification. Consult
the [qualification scope](docs/COPPER68K_QUALIFICATION_SCOPE.json) and
[reference qualification record](docs/COPPER68K_REFERENCE_QUALIFICATION.md)
for exclusions and unresolved evidence.

## Build and verify

Install the .NET 11 SDK, then run:

```powershell
dotnet build Copper68k.slnx -c Release
dotnet test Copper68k.Tests/Copper68k.Tests.csproj -c Release
./scripts/test-copper68k-synthetic.ps1
./scripts/nuget/pack-copper68k.ps1 -SkipTests
```

CI builds both library target frameworks, runs CPU/JIT tests, checks accepted
synthetic reports, validates package contents and compares the public API with
published 1.5.33. It uploads validation artifacts and never publishes to NuGet.
Optional reference tests need separately obtained fixtures/tools; skips are
unavailable coverage, not successful qualification.

## Benchmarks

```powershell
dotnet run -c Release --project Copper68k.Benchmarks -- --help
dotnet run -c Release --project Copper68k.Benchmarks -- --backend JitM68040 --workload register-hot-loop --warmup 100000 --instructions 1000000 --repeats 3
```

The harness reports instruction counts, cycles, allocations, checksums and JIT
counters. Record the commit, SDK/runtime, CPU, OS, arguments and raw output for
comparisons. Short smoke runs establish execution only; they are not performance
acceptance results. Historical measurements remain in the
[fast-RAM JIT record](docs/COPPER68K_040_FAST_RAM_JIT_2026-11-21.md).

## Migration and provenance

See [migration stages](docs/STANDALONE_MIGRATION.md), the
[extraction manifest](docs/migration/extraction-origin.json) and commit map.
Historical `copper68k-*` tags retain their names and filtered ancestry; commit
IDs change during path filtering. Empty commits and merge topology are retained
to preserve exact selected-path snapshots at all 45 imported tags. Original tags and releases remain in
[CopperMod](https://github.com/ilehtoranta/CopperMod).

[License](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md)
