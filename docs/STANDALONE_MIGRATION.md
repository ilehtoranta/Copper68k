# Standalone migration stages

## 1. Extract and verify

The source is CopperMod main at `d9796fad82c6301e67a60cf1a5b5f5d484efdcda`.
The extraction retains CPU, test and benchmark paths, CPU documentation,
qualification scripts, reference patches, license/notices and earlier CPU/test
ancestors. `docs/migration/extraction-origin.json` records exact paths and
original tag targets; `commit-map` records rewritten commits. Main ancestry and
reachable Copper68k tags are included, not unrelated development branches.
Historical pre-split commits are archival and may not build independently.

CPU implementation and friend-assembly declarations are unchanged. Existing
consumer access to internals remains compatible. Benchmark CopperFloat uses the
same exact package as production. Test fixture discovery uses Copper68k.slnx.
Machine-specific tests remain in CopperMod/CopperScreen.

## 2. Establish the consumer boundary

CopperMod gets a separate review branch that replaces consumer CPU project
references with exact Copper68k 1.5.33 package references. CPU source, tests,
benchmarks, release scripts and existing solution entries remain during the
overlap stage. Do not delete the old source or merge a final cutover until the
standalone CI and consumer integration gates pass.

CopperScreen already pins Copper68k 1.5.33 and must keep that package boundary;
its migration is documentation-only. No sibling source reference is needed.

## 3. Approve an independent release

`1.5.34-migration.1` is an unpublished development candidate, not an authorized
release or a reservation of that version. Verify NuGet availability again before
choosing a release version. Keep PackageId Copper68k, MIT licensing, assembly
identity, supported target frameworks and exact CopperFloat 1.0.0 dependency.
Do not overwrite/re-publish 1.5.33 or import old release automation.

NuGet Trusted Publishing currently belongs to the CopperMod workflow. An owner
must explicitly approve publication and configure the new repository/workflow
trust before any release automation is enabled. No credentials are copied.
The inherited trusted-publishing document describes historical CopperMod setup.

## 4. Complete cutover later

After CI, package compatibility and consumer verification pass, review the
consumer PRs, nominate the standalone repository as the CPU source of truth,
and retire old source/release automation in a separate reviewed change. Do not
merge destructive cleanup as part of this preparation. Existing GitHub issues,
stars and release assets remain in CopperMod; filtering does not migrate them.

## Verification limits

CPU/JIT tests and synthetic coverage are independent of ROM/media replays.
External conformance fixtures and native libraries are not bundled; optional
skips remain exclusions. CopperMod integration tests additionally require the
pinned CopperStart firmware source. Historical performance records are retained
as evidence, not revalidated or converted into current benchmark claims.
