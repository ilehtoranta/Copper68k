param(
    [Parameter(Mandatory)][string]$RunnerDirectory,
    [Parameter(Mandatory)][string]$BaselineCore,
    [Parameter(Mandatory)][string]$CandidateCore,
    [Parameter(Mandatory)][string]$Rom,
    [string]$SysInfoDisk,
    [string]$ProTrackerDisk,
    [string]$SysInfoInput,
    [ValidatePattern('^sysinfo-[a-z0-9-]+$')][string]$SysInfoScenario = 'sysinfo-startup-input',
    [string]$ProTrackerInput,
    [Parameter(Mandatory)][string]$Output,
    [ValidateSet('all', 'sysinfo', 'protracker')][string]$Workload = 'all',
    [string]$RunnerSourceRoot,
    [ValidateRange(0, 100000)][int]$SysInfoWarmup = 3000,
    [ValidateRange(1, 100000)][int]$SysInfoFrames = 550,
    [ValidateRange(0, 100000)][int]$ProTrackerWarmup = 300,
    [ValidateRange(1, 100000)][int]$ProTrackerFrames = 200,
    [ValidateRange(1, 1000)][int]$StartTrial = 1,
    [ValidateRange(1, 20)][int]$Trials = 3,
    [ValidateRange(1, 1024)][ValidateScript({ ($_ -band ($_ - 1)) -eq 0 })][int]$CpuClockMultiplier = 256,
    [switch]$AboveNormal,
    [long]$AffinityMask = 0,
    [ValidateRange(0, 256)][int]$DotnetProcessorCount = 0
)

$ErrorActionPreference = 'Stop'
$directory = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $directory) { throw 'Choose a new output directory.' }
New-Item -ItemType Directory -Path $directory | Out-Null
$runner = (Resolve-Path -LiteralPath $RunnerDirectory).Path
$cores = [ordered]@{
    baseline = (Resolve-Path -LiteralPath $BaselineCore).Path
    candidate = (Resolve-Path -LiteralPath $CandidateCore).Path
}
$paths = [ordered]@{
    rom = (Resolve-Path -LiteralPath $Rom).Path
}
if ($Workload -ne 'protracker') {
    if (-not $SysInfoDisk -or -not $SysInfoInput) { throw 'SysInfo requires -SysInfoDisk and -SysInfoInput.' }
    $paths.sysinfo = (Resolve-Path -LiteralPath $SysInfoDisk).Path
    $paths.sysinfoInput = (Resolve-Path -LiteralPath $SysInfoInput).Path
}
if ($Workload -ne 'sysinfo') {
    if (-not $ProTrackerDisk) { throw 'ProTracker requires -ProTrackerDisk.' }
    $paths.protracker = (Resolve-Path -LiteralPath $ProTrackerDisk).Path
}
if ($ProTrackerInput) { $paths.protrackerInput = (Resolve-Path -LiteralPath $ProTrackerInput).Path }
$hashes = [ordered]@{}
foreach ($key in $paths.Keys) { $hashes[$key] = (Get-FileHash -LiteralPath $paths[$key]).Hash }
$builds = [ordered]@{}
foreach ($name in $cores.Keys) {
    $target = Join-Path $directory $name
    New-Item -ItemType Directory -Path $target | Out-Null
    Copy-Item -Path (Join-Path $runner '*') -Destination $target -Recurse
    Copy-Item -LiteralPath $cores[$name] -Destination (Join-Path $target 'Copper68k.dll') -Force
    $builds[$name] = [ordered]@{
        runner_sha256 = (Get-FileHash -LiteralPath (Join-Path $target 'CopperMod.Amiga.Lightweight.Runner.dll')).Hash
        engine_sha256 = (Get-FileHash -LiteralPath (Join-Path $target 'CopperMod.Amiga.Lightweight.dll')).Hash
        core_sha256 = (Get-FileHash -LiteralPath (Join-Path $target 'Copper68k.dll')).Hash
    }
}
$scenarios = @(
    @{ name = $SysInfoScenario; disk = $paths.sysinfo; warmup = $SysInfoWarmup; frames = $SysInfoFrames; input = $paths.sysinfoInput },
    @{ name = $(if ($paths.protrackerInput) { 'protracker-edit' } else { 'protracker-startup' }); disk = $paths.protracker; warmup = $ProTrackerWarmup; frames = $ProTrackerFrames; input = $paths.protrackerInput }
)
if ($Workload -ne 'all') {
    $scenarios = @($scenarios | Where-Object { $_.name -like "$Workload-*" })
}
$rows = @()
foreach ($scenario in $scenarios) {
    $scenarioIdentity = $null
    for ($trial = $StartTrial; $trial -lt $StartTrial + $Trials; $trial++) {
        $order = @($cores.Keys)
        if ($trial % 2 -eq 0) { [array]::Reverse($order) }
        $expected = $null
        foreach ($name in $order) {
            $arguments = @('--rom', $paths.rom, '--disk', $scenario.disk,
                '--warmup', $scenario.warmup, '--frames', $scenario.frames,
                '--cpu', '68040', '--jit', '--cpu-clock-multiplier', $CpuClockMultiplier,
                '--fast-ram-kib', '8192', '--agnus', '8371', '--denise', '8362',
                '--chip-ram-kib', '512', '--slow-ram-kib', '512')
            if ($scenario.input) { $arguments += @('--input-script', $scenario.input) }
            $log = Join-Path $directory "$($scenario.name)-$trial-$name.log"
            if ($AboveNormal -or $AffinityMask -ne 0 -or $DotnetProcessorCount -ne 0) {
                $process = [Diagnostics.Process]::new()
                try {
                    $process.StartInfo.FileName = (Get-Command dotnet).Source
                    $process.StartInfo.UseShellExecute = $false
                    $process.StartInfo.CreateNoWindow = $true
                    $process.StartInfo.RedirectStandardOutput = $true
                    $process.StartInfo.RedirectStandardError = $true
                    $process.StartInfo.ArgumentList.Add((Join-Path $directory "$name/CopperMod.Amiga.Lightweight.Runner.dll"))
                    foreach ($argument in $arguments) { $process.StartInfo.ArgumentList.Add([string]$argument) }
                    if ($DotnetProcessorCount -ne 0) {
                        $process.StartInfo.Environment['DOTNET_PROCESSOR_COUNT'] = [string]$DotnetProcessorCount
                    }
                    if (-not $process.Start()) { throw "Could not start $name." }
                    if ($AffinityMask -ne 0) { $process.ProcessorAffinity = [IntPtr]$AffinityMask }
                    if ($AboveNormal) { $process.PriorityClass = 'AboveNormal' }
                    $stderr = $process.StandardError.ReadToEndAsync()
                    $lines = @($process.StandardOutput.ReadToEnd() -split '\r?\n' | Where-Object { $_ -ne '' })
                    $errors = $stderr.GetAwaiter().GetResult()
                    $process.WaitForExit()
                    $exitCode = $process.ExitCode
                }
                finally { $process.Dispose() }
            }
            else {
                $lines = @(& dotnet (Join-Path $directory "$name/CopperMod.Amiga.Lightweight.Runner.dll") @arguments)
                $exitCode = $LASTEXITCODE
                $errors = ''
            }
            $lines | Set-Content -LiteralPath $log
            if ($exitCode -ne 0) {
                $errors | Add-Content -LiteralPath $log
                throw "$($scenario.name) $trial $name failed. Inspect $log."
            }
            $result = @($lines | Where-Object { $_ -like 'engine=*' })
            $jitResult = @($lines | Where-Object { $_ -like 'JIT compiledTraces=*' })
            if ($result.Count -ne 1) { throw "Missing or duplicate result in $log." }
            if ($jitResult.Count -ne 1) { throw "Missing or duplicate JIT counters in $log." }
            $fields = @{}
            foreach ($part in $result[0].Split(' ')) {
                $pair = $part.Split('=', 2)
                if ($pair.Count -eq 2) { $fields[$pair[0]] = $pair[1] }
            }
            $jitFields = @{}
            foreach ($part in $jitResult[0].Split(' ')) {
                $pair = $part.Split('=', 2)
                if ($pair.Count -eq 2) { $jitFields[$pair[0]] = $pair[1] }
            }
            if ($fields.completed -ne [string]($scenario.warmup + $scenario.frames) -or
                $fields.cpuModel -ne 'M68040' -or $fields.executionMode -ne 'Jit' -or
                $fields.pcm -ne 'real' -or $fields.adf -ne 'True' -or $fields.unsupported -ne 'none') {
                throw "Incomplete run or unsupported feature in $log."
            }
            $identityKeys = @('completed','cycle','cpu','hardware','output','pixels','audioSamples','pcm','adf','unsupported')
            foreach ($key in @('fps','allocated') + $identityKeys) {
                if ([string]::IsNullOrWhiteSpace($fields[$key])) { throw "Missing $key in $log." }
            }
            foreach ($key in @('compiledTraces','compiledInstructions','fallbackInstructions','invalidations')) {
                if ([string]::IsNullOrWhiteSpace($jitFields[$key])) { throw "Missing JIT $key in $log." }
            }
            $identity = $identityKeys |
                ForEach-Object { "$_=$($fields[$_])" }
            if ($null -ne $expected -and (Compare-Object $expected $identity)) {
                throw "Baseline/candidate identity mismatch in $($scenario.name) trial $trial."
            }
            if ($null -ne $scenarioIdentity -and (Compare-Object $scenarioIdentity $identity)) {
                throw "Replay identity changed between trials in $($scenario.name)."
            }
            $scenarioIdentity = $identity
            $expected = $identity
            $rows += [pscustomobject]@{
                scenario = $scenario.name; trial = $trial; build = $name
                warmup = $scenario.warmup; frames = $scenario.frames
                fps = $fields.fps.Replace(',', '.'); cpu = $fields.cpu; hardware = $fields.hardware
                output = $fields.output; cycle = $fields.cycle
                allocated = $fields.allocated; log = [IO.Path]::GetFileName($log)
                compiledTraces = $jitFields.compiledTraces
                compiledInstructions = $jitFields.compiledInstructions
                fallbackInstructions = $jitFields.fallbackInstructions
                invalidations = $jitFields.invalidations
            }
            $rows | Export-Csv -LiteralPath (Join-Path $directory 'results.csv') -NoTypeInformation
            Write-Host "$($scenario.name) trial $trial $name $($fields.fps) FPS"
        }
    }
}
foreach ($key in $paths.Keys) {
    if ((Get-FileHash -LiteralPath $paths[$key]).Hash -ne $hashes[$key]) {
        throw "Input $key changed."
    }
}
[ordered]@{
    schema = 1
    os = (Get-CimInstance Win32_OperatingSystem).Caption
    cpu = (Get-CimInstance Win32_Processor).Name
    runtime = @(& dotnet --list-runtimes | Where-Object { $_ -like 'Microsoft.NETCore.App 10.*' } |
        ForEach-Object { ($_ -split ' \[')[0] })
    runner_source = $(if ($RunnerSourceRoot) { git -C $RunnerSourceRoot rev-parse HEAD } else { $null })
    builds = $builds
    inputs = $hashes
    scenarios = @($scenarios | ForEach-Object {
        [ordered]@{
            name = $_.name
            warmup = $_.warmup
            frames = $_.frames
            disk = [IO.Path]::GetFileName($_.disk)
            input = $(if ($_.input) { [IO.Path]::GetFileName($_.input) } else { $null })
        }
    })
    trials = $Trials
    start_trial = $StartTrial
    cpu_clock_multiplier = $CpuClockMultiplier
    above_normal = [bool]$AboveNormal
    affinity_mask = $(if ($AffinityMask) { '0x{0:X}' -f $AffinityMask } else { $null })
    dotnet_processor_count = $DotnetProcessorCount
} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $directory 'metadata.json')
