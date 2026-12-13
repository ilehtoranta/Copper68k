# Dhrystone and CoreMark on the MC68040

These freestanding guests test integer programs, including branches, calls,
linked lists and data movement. The [results](../../docs/JIT_WORKLOADS.md)
also cover the short-loop controls. The
[Amiga replays](../../docs/JIT_AMIGA_WORKLOADS.md) exercise a full machine.
The [fallback study](../../docs/JIT_FALLBACK.md) compares the guarded
baseline with the follow-up MC68040 changes.
The [integer study](../../docs/JIT_INTEGER.md) investigates the 040
CoreMark slowdown and repeats the cross-engine comparisons.

Every engine runs an MC68040. The compiler option selects the instructions
in the image. Use `-m68000` for direct four-engine comparison, since
Unicorn 2.1.4 stops on a wide multiply in the `-m68040` CoreMark image.
Each image is identical across the engines compared in its own row.

## Build the images

The recorded Windows x64 run used the [ddraig68k cross compiler](https://github.com/ddraig68k/m68k-elf-toolchain/releases/tag/2020508)
with GCC 9.3.1, the accompanying binutils and the m68000 multilib.
[Run metadata](results/run.json) includes the archive URL, SHA-256 values
and host details. Supply a local compiler and a fresh artifact directory.
The build script clones pinned upstream revisions into that directory,
checks that the sources are clean and generates a manifest for each image.

```powershell
$gcc = 'C:/tools/m68k-elf/bin/m68k-elf-gcc.exe'
$out = 'artifacts/portable'
uv run --python 3.13 python benchmarks/portable/build.py $gcc $out --target 68000
uv run --python 3.13 python benchmarks/portable/build.py $gcc $out --target 68040
```

* [Dhrystone 2.1](https://github.com/Keith-S-Thompson/dhrystone/tree/66bb9df1a5dea67f33437b856bf68ae52bd5c90f/v2.1)
  retains the upstream loop and procedures. The adapter supplies the run
  count, reserves the two records statically and replaces console I/O and
  guest timing with a checked result block. It verifies 23 words including
  the globals, array values, record links, locals and string comparisons.
* [CoreMark](coremark/README.md) runs the upstream algorithms with the
  standard 2,000-byte workspace for both performance and validation seeds.
  The count is per seed set. The host checks the completion marker, two
  sets of list, matrix and state CRCs and the independently calculated
  final CRCs at the recorded iteration counts.

These are elapsed times for emulating each complete guest, including guest
initialization and result production. No DMIPS or official CoreMark score
is derived. See the [CoreMark run rules](https://github.com/eembc/coremark#run-rules).

## Run the comparison

Use a separate local checkout of the baseline at `892c6cd` and the candidate
source here. Both engine directories need the same benchmark DLL and runtime
files. Only the Copper68k DLL changes. The example uses a previously unused
output directory. Run the affinity and priority options in a dedicated
Windows shell, adjusting the mask for your CPU.

```powershell
dotnet build Copper68k.Benchmarks -c Release -o "$out/new"
dotnet build ../baseline/Copper68k -c Release -f net11.0 -o "$out/old-core"
Copy-Item "$out/new" "$out/base" -Recurse
Copy-Item "$out/old-core/Copper68k.dll" "$out/base/Copper68k.dll" -Force
$base = "$out/base/Copper68k.Benchmarks.dll"
$new = "$out/new/Copper68k.Benchmarks.dll"
(Get-Process -Id $PID).ProcessorAffinity = 0xC00
$env:DOTNET_PROCESSOR_COUNT = '2'
$measure = 'benchmarks/portable/measure.py'
foreach ($i in 1..3) {
    uv run --python 3.13 --with unicorn==2.1.4 python $measure $base $new "$out/68000" "$out/portable-$i.csv" --above-normal --trials 8 --dhrystone 25000 --coremark 16
}
uv run --python 3.13 --with unicorn==2.1.4 python $measure $base $new "$out/68040" "$out/040-dhrystone.csv" --above-normal --trials 9 --dhrystone 25000 --coremark 0 --no-baseline
uv run --python 3.13 --with unicorn==2.1.4 python $measure $base $new "$out/68040" "$out/040-coremark.csv" --above-normal --trials 9 --dhrystone 0 --coremark 20 --copper-only
uv run --python 3.13 --with unicorn==2.1.4 python benchmarks/comparison/jit_pair.py $base $new "$out/loops.csv" --trials 9 --above-normal
uv run --python 3.13 python benchmarks/portable/summarize.py $out
```

Omit the last argument to `summarize.py` to audit the recorded comparisons
without fetching a compiler, Unicorn or guest sources. The two exclusions
are specific to invalid runs documented in the [report](../../docs/JIT_WORKLOADS.md).
Removing the relevant switch reproduces the failure with those builds.

### CoreMark process controls

The optional controls repeat the shared CoreMark image using only the
three Copper68k workers. In these files `baseline` and `candidate` label
the first and second JIT slots. The first loads the guarded build for
every control. The second loads the same guarded DLL for `same` or the
original baseline for `reverse`. Each invocation starts new processes.
Keep the controls separate from the main comparison.

```powershell
New-Item -ItemType Directory "$out/controls"
foreach ($key in 'same-1','reverse-1','reverse-2','same-2') {
    $second = if ($key -like 'same*') { $new } else { $base }
    uv run --python 3.13 --with unicorn==2.1.4 python $measure $new $second "$out/68000" "$out/controls/$key.csv" --above-normal --trials 12 --dhrystone 0 --coremark 16 --copper-only
}
uv run --python 3.13 python benchmarks/portable/summarize.py $out
```

## Repeat the fallback study

Use the same image and binary build steps with baseline `41ec6cb` and
candidate `a1e27a1`. Retain the same harness in both directories. With
the variables and process settings above, use a fresh output directory
under the guest manifests. Both JITs now pass 040 Dhrystone. Reverse
the order of the JIT workers in the middle two series, keeping the
engine labels fixed. The first engine still rotates in every series.

```powershell
$study = "$out/fallback"
New-Item -ItemType Directory $study
foreach ($i in 1..4) {
    $order = @()
    if ($i -in 2,3) { $order = @('--candidate-first') }
    uv run --python 3.13 --with unicorn==2.1.4 python $measure $base $new "$out/68000" "$study/portable-$i.csv" --above-normal --trials 8 --dhrystone 25000 --coremark 16 @order
}
uv run --python 3.13 --with unicorn==2.1.4 python $measure $base $new "$out/68040" "$study/040-dhrystone.csv" --above-normal --trials 8 --dhrystone 25000 --coremark 0
uv run --python 3.13 --with unicorn==2.1.4 python $measure $base $new "$out/68040" "$study/040-coremark.csv" --above-normal --trials 9 --dhrystone 0 --coremark 20 --copper-only
foreach ($i in 2..4) {
    $order = @()
    if ($i -in 2,3) { $order = @('--candidate-first') }
    uv run --python 3.13 --with unicorn==2.1.4 python $measure $base $new "$out/68040" "$study/040-coremark-$i.csv" --above-normal --trials 9 --dhrystone 0 --coremark 20 --copper-only @order
}
uv run --python 3.13 python benchmarks/portable/summarize.py $out --fallback
```

Omit `$out` from the last command to audit the checked-in results.

## Repeat the integer study

Use the image build and binary setup above. For this comparison
`$base` uses core `a1e27a1`, `$new` uses `b215fc8` and `$older` uses
`41ec6cb`. Each points at an identical benchmark DLL in a separate
directory containing the corresponding core. The two controls repeat
the historical comparison. Only the JIT worker launch order changes.
The interpreter uses the second core in each comparison.

```powershell
$study = "$out/integer"
New-Item -ItemType Directory $study
$env:DOTNET_PROCESSOR_COUNT = '2'
$measure = 'benchmarks/portable/measure.py'
(Get-Process -Id $PID).ProcessorAffinity = 0xC00
foreach ($i in 1..4) {
    $order = @()
    if ($i -in 2,3) { $order = @('--candidate-first') }
    uv run --python 3.13 --with unicorn==2.1.4 python $measure $base $new "$out/68000" "$study/portable-$i.csv" --above-normal --trials 16 --dhrystone 25000 --coremark 16 @order
    uv run --python 3.13 --with unicorn==2.1.4 python $measure $base $new "$out/68040" "$study/040-coremark-$i.csv" --above-normal --trials 18 --dhrystone 0 --coremark 20 --copper-only @order
}
uv run --python 3.13 --with unicorn==2.1.4 python $measure $base $new "$out/68040" "$study/040-dhrystone.csv" --above-normal --trials 16 --dhrystone 25000 --coremark 0
(Get-Process -Id $PID).ProcessorAffinity = 0x300
foreach ($i in 1..2) {
    $order = @()
    if ($i -eq 2) { $order = @('--candidate-first') }
    uv run --python 3.13 --with unicorn==2.1.4 python $measure $older $base "$out/68040" "$study/control-$i.csv" --above-normal --trials 18 --dhrystone 0 --coremark 20 --copper-only @order
}
uv run --python 3.13 python benchmarks/portable/summarize.py $out --integer
```

Omit `$out` from the last command to audit the recorded results. The
summary includes every trial and also splits each series into equal
halves to show the impact of compilation during the run.

## Repeat the trace transition study

Use the [integer study](#repeat-the-integer-study) setup with `b215fc8`
as the baseline and `56e71f3` as the candidate. Keep the benchmark DLL
identical in both directories. The shared and 040 Dhrystone series use
32 trials so each half contains a full 16-trial window. Keep all passes,
including those with active translation. The 040 CoreMark image still
requires Copper68k alone because Unicorn 2.1.4 stops on a wide multiply.

```powershell
$study = "$out/transitions"
New-Item -ItemType Directory $study
$env:DOTNET_PROCESSOR_COUNT = '2'
$measure = 'benchmarks/portable/measure.py'
(Get-Process -Id $PID).ProcessorAffinity = 0xC00
foreach ($i in 1..4) {
    $order = @()
    if ($i -in 2,3) { $order = @('--candidate-first') }
    uv run --python 3.13 --with unicorn==2.1.4 python $measure $base $new "$out/68000" "$study/portable-$i.csv" --above-normal --trials 32 --dhrystone 25000 --coremark 16 @order
}
uv run --python 3.13 --with unicorn==2.1.4 python benchmarks/comparison/jit_pair.py $base $new "$study/loops.csv" --above-normal --trials 9
uv run --python 3.13 --with unicorn==2.1.4 python $measure $base $new "$out/68040" "$study/040-dhrystone.csv" --above-normal --trials 32 --dhrystone 25000 --coremark 0
foreach ($i in 1..4) {
    $order = @()
    if ($i -in 2,3) { $order = @('--candidate-first') }
    uv run --python 3.13 --with unicorn==2.1.4 python $measure $base $new "$out/68040" "$study/040-coremark-$i.csv" --above-normal --trials 18 --dhrystone 0 --coremark 20 --copper-only @order
}
uv run --python 3.13 python benchmarks/portable/summarize.py $out --transitions
```

Omit `$out` from the last command to check the stored integer program
results. The [study](../../docs/JIT_TRANSITIONS.md) also uses separate
managed profiles. For these, use dotnet-trace 9.0.661903 on PATH or
set `--tool` to its location. The profiler verifies every pass against
a matching interpreter row. After at least 16 additional runs and two
successive passes without new traces, it attaches for eight seconds.
This keeps startup out of the samples. Profile runs never enter the
timed CSVs.

```powershell
(Get-Process -Id $PID).ProcessorAffinity = 0x300
$captures = @()
foreach ($workload in 'coremark','dhrystone') {
    foreach ($engine in 'baseline','candidate') {
        $dll = if ($engine -eq 'baseline') { $base } else { $new }
        $stem = "$study/$engine-$workload"
        uv run --python 3.13 --with unicorn==2.1.4 python benchmarks/portable/profile_warm.py $dll "$out/68000/$workload.bin" "$study/portable-1.csv" "$stem.nettrace" > "$stem.json"
        $captures += "$stem.speedscope.json"
    }
}
uv run --python 3.13 python benchmarks/jit/summarize_profile.py @captures > "$study/samples.csv"
```

## Execution and validation

The image starts at `$1000` in 1 MiB of flat RAM, loads A7 with `$F0000`
and calls the guest. The caller stops at `$100C`, just after the return.
Results start at `$80000` and the input count is at `$81000`. The interpreter
single-steps once to determine the exact instruction budget. Copper68k
uses that budget in batch mode, with the minimal MC68040 timing profile.
Unicorn runs to the end PC without instruction hooks. The timings exclude
process startup, state reset, hashing and validation.

Each engine remains resident for one series. Copper68k performs two to six
warmup passes, checking for an idle compiler between passes. Unicorn warms
twice. The driver rotates the first engine in each trial and restores the
initial CPU state and writable RAM before each sample. Code stays resident.
All engines must agree on PC, A7 and all 32 result words. Copper68k must
also finish on RTS and reproduce the instruction and cycle counts, register
and control state digest, and SHA-256 of all RAM. The CSV leaves unobserved
Unicorn fields empty. Allocation counts cover only the executing .NET
thread. The `installs` column records traces compiled during a pass. Some
CoreMark passes still compile traces after warmup.

For separate fallback diagnostics use `profile` with the exact budget from
the CSV. This mode warms for up to 16 passes and enables attribution only
for a final untimed execution. The first JSON line reports the end state.
Compare it with the interpreter row before interpreting the second line.

```powershell
dotnet $new --portable "$out/68000/coremark.bin" 16 profile 11630005
dotnet $new --portable "$out/68040/coremark.bin" 20 profile 12143202
dotnet $new --portable "$out/68000/dhrystone.bin" 25000 profile 12001065
dotnet $new --portable "$out/68040/dhrystone.bin" 25000 profile 10951061
```
