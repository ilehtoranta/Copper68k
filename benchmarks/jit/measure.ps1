param(
    [Parameter(Mandatory)][string]$Baseline,
    [string]$Candidate,
    [Parameter(Mandatory)][string]$Output,
    [ValidateRange(1, 100)][int]$Trials = 7,
    [int]$Instructions = 24000001,
    [int]$Warmup = 10000000,
    [int]$SlowInstructions = 200003,
    [int]$ColdInstructions = 20003,
    [ValidateSet('warm', 'cold', 'all')][string]$Phase = 'all',
    [ValidateSet('jit', 'interpreter')][string]$Backend = 'jit',
    [switch]$AboveNormal,
    [string[]]$Workload
)

$ErrorActionPreference = 'Stop'
$builds = [ordered]@{ baseline = (Resolve-Path -LiteralPath $Baseline).Path }
if ($Candidate) {
    $builds.Add('candidate', (Resolve-Path -LiteralPath $Candidate).Path)
}

$fast = @('register', 'conditional', 'conditional-uncached', 'promoted-loop',
    'read', 'sequential', 'random', 'effective-address', 'mixed')
$slow = @('movem', 'call-return', 'fallback', 'self-modifying')
$groups = @()
if ($Phase -ne 'cold') {
    $groups += @{ phase = 'warm'; count = $Instructions; workloads = $fast }
    $groups += @{ phase = 'warm'; count = $SlowInstructions; workloads = $slow }
}
if ($Phase -ne 'warm') {
    $groups += @{ phase = 'cold'; count = 256; workloads = @('cache-misses') }
    $groups += @{ phase = 'cold'; count = $ColdInstructions; workloads = $fast + $slow }
}
if ($Workload) {
    foreach ($group in $groups) {
        $group.workloads = @($group.workloads | Where-Object { $_ -in $Workload })
    }
    $groups = @($groups | Where-Object { $_.workloads.Count })
    if (!$groups -or @($Workload | Where-Object { $_ -notin $groups.workloads }).Count) {
        throw "The requested workload list contains an unknown workload or phase."
    }
}

function Measure-Workloads($Dll, $Backend, $Group) {
    $arguments = @($Dll, '--jit-study', $Backend, $Group.phase, $Group.count, $Warmup) + $Group.workloads
    if ($AboveNormal) {
        $process = [Diagnostics.Process]::new()
        try {
            $process.StartInfo.FileName = (Get-Command dotnet).Source
            $process.StartInfo.UseShellExecute = $false
            $process.StartInfo.CreateNoWindow = $true
            $process.StartInfo.RedirectStandardOutput = $true
            foreach ($argument in $arguments) { $process.StartInfo.ArgumentList.Add($argument) }
            if (!$process.Start()) { throw "Could not start dotnet." }
            $process.PriorityClass = 'AboveNormal'
            $lines = $process.StandardOutput.ReadToEnd()
            $process.WaitForExit()
            if ($process.ExitCode -ne 0) { throw "Benchmark exited with code $($process.ExitCode)." }
        } finally {
            $process.Dispose()
        }
    } else {
        $lines = & dotnet @arguments
        if ($LASTEXITCODE -ne 0) { throw "Benchmark exited with code $LASTEXITCODE." }
    }
    $rows = @($lines | ConvertFrom-Csv)
    if ($rows.Count -ne $Group.workloads.Count) { throw "Benchmark returned an incomplete group." }
    return $rows
}

if ((Test-Path -LiteralPath $Output) -or (Test-Path -LiteralPath "$Output.json")) {
    throw "Choose a new output path."
}

$cpu = (Get-CimInstance Win32_Processor).Name
$os = Get-CimInstance Win32_OperatingSystem
$hashes = [ordered]@{}
foreach ($build in $builds.Keys) {
    $dll = $builds[$build]
    $hashes[$build] = @{
        benchmark_sha256 = (Get-FileHash -LiteralPath $dll).Hash
        core_sha256 = (Get-FileHash -LiteralPath (Join-Path (Split-Path $dll) 'Copper68k.dll')).Hash
    }
}
$metadata = @{
    cpu = $cpu
    os = "$($os.Caption) $($os.Version)"
    power_plan = (& powercfg /getactivescheme | Out-String).Trim()
    dotnet_sdk = (& dotnet --version).Trim()
    dotnet_core_runtimes = @(& dotnet --list-runtimes | Where-Object { $_ -like 'Microsoft.NETCore.App *' })
    processor_affinity = '0x{0:X}' -f (Get-Process -Id $PID).ProcessorAffinity.ToInt64()
    above_normal_priority = [bool]$AboveNormal
    source_head = (& git rev-parse HEAD).Trim()
    builds = $hashes
    backend = $Backend
    trials = $Trials
    warmup = $Warmup
    groups = $groups
}
$metadata | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath "$Output.json"

foreach ($group in $groups) {
    $expected = @{}
    foreach ($row in (Measure-Workloads $builds.baseline 'interpreter' $group)) {
        $expected.Add($row.workload, $row)
        $row | Select-Object @{n='trial';e={0}}, @{n='build';e={'baseline'}}, * |
            Export-Csv -LiteralPath $Output -Append -NoTypeInformation
    }
    for ($trial = 1; $trial -le $Trials; $trial++) {
        $order = @($builds.Keys)
        if ($trial % 2 -eq 0) { [array]::Reverse($order) }
        foreach ($build in $order) {
            foreach ($row in (Measure-Workloads $builds[$build] $Backend $group)) {
                $reference = $expected[$row.workload]
                if ($row.instructions -ne $reference.instructions -or $row.cycles -ne $reference.cycles -or
                    $row.state_sha256 -ne $reference.state_sha256 -or $row.memory_sha256 -ne $reference.memory_sha256) {
                    throw "Architectural mismatch for $build $($group.phase) $($row.workload) in trial $trial."
                }
                $row | Select-Object @{n='trial';e={$trial}}, @{n='build';e={$build}}, * |
                    Export-Csv -LiteralPath $Output -Append -NoTypeInformation
            }
        }
        Write-Host "$($group.phase) $($group.count) instructions, trial $trial of $Trials"
    }
}
