#requires -Version 7.3
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$ScratchRoot = $(if ($IsWindows -and (Test-Path -LiteralPath 'D:\Codex')) { 'D:\Codex' } else { [IO.Path]::GetTempPath() })
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$outPath = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $outPath) { throw "Choose a new output directory. Found $outPath" }
$parent = [IO.Directory]::CreateDirectory($ScratchRoot).FullName
$name = 'copper68k-pack-' + [Guid]::NewGuid().ToString('N')
$stage = [IO.Directory]::CreateDirectory((Join-Path $parent $name)).FullName
$source = Join-Path $stage 'Copper68k'
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
try {
    $env:TMP = $env:TEMP = $stage
    $null = [IO.Directory]::CreateDirectory($source)
    Copy-Item -LiteralPath (Join-Path $root 'global.json') -Destination $stage
    # Keep compiler paths and source checksums independent of the checkout.
    $files = Get-ChildItem -LiteralPath (Join-Path $root 'Copper68k') -File
    foreach ($file in $files) {
        $path = Join-Path $source $file.Name
        if ($file.Extension -in '.cs', '.md', '.csproj') {
            $text = [IO.File]::ReadAllText($file.FullName).ReplaceLineEndings([string][char]10)
            [IO.File]::WriteAllText($path, $text, [Text.UTF8Encoding]::new($false))
        } elseif ($file.Name -eq 'copper68k-icon.png') {
            [IO.File]::Copy($file.FullName, $path)
        }
    }

    Push-Location -LiteralPath $stage
    try {
        $sdk = dotnet --version
        if ($sdk -cne '11.0.100') { throw "Use SDK 11.0.100 for this development package. Found $sdk." }
        # MSBuild skips equal-length copies with the same timestamp. Reserve
        # one two-second ZIP timestamp per development revision, starting at
        # this series' fixed epoch. Packing the same revision stays reproducible.
        $project = [xml][IO.File]::ReadAllText((Join-Path $source 'Copper68k.csproj'))
        $version = $project.SelectSingleNode('/Project/PropertyGroup/PackageVersion').InnerText
        if ($version -notmatch '^1\.5\.36-dev\.([0-9]+)$') { throw "Expected a 1.5.36 development version. Found $version." }
        $stamp = 1797084962L + 2L * [long]$Matches[1]
        $properties = @(
            '-p:Deterministic=true', "-p:DeterministicTimestamp=$stamp",
            '-p:EnableSourceLink=false', '-p:EnableSourceControlManagerQueries=false',
            '-p:ContinuousIntegrationBuild=false', '-p:UseSharedCompilation=false',
            "-p:PathMap=$stage=/_/Copper68k"
        )
        dotnet pack Copper68k/Copper68k.csproj -c Release -o $outPath @properties
        if ($LASTEXITCODE) { throw "Copper68k development pack failed with exit $LASTEXITCODE." }
    } finally { Pop-Location }

    Get-ChildItem -LiteralPath $outPath -Filter '*.nupkg' | Get-FileHash -Algorithm SHA256
} finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
    $expected = [IO.Path]::GetFullPath((Join-Path $parent $name))
    if ($stage -ceq $expected -and [IO.Directory]::Exists($stage) -and
        ((Get-Item -LiteralPath $stage).Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
