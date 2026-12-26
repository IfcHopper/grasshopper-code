# Builds IfcHopper and packs IfcHopper-<version>.zip (an IfcHopper folder with the plugin, its DLLs,
# LICENSE.txt, INSTALL.txt and THIRD-PARTY-NOTICES.txt) into artifacts/. The version comes from IfcHopper.csproj.
# Usage (repository root): powershell -File tools/Package/Package.ps1
param([ValidateSet('Debug', 'Release')][string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Archive.ps1')
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$project = Join-Path $root 'IfcHopper\IfcHopper.csproj'
$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1

$time = Get-CommitTime $root
$artifacts = Join-Path $root 'artifacts'
if ($Configuration -eq 'Debug') { $artifacts = Join-Path $artifacts 'debug' }
$stage = Join-Path $artifacts ('zip-stage-' + [guid]::NewGuid().ToString('N'))
$folder = Join-Path $stage 'IfcHopper'
$zip = Join-Path $artifacts "IfcHopper-$version.zip"
try {
    New-Item -ItemType Directory -Force $folder | Out-Null
    foreach ($framework in @('net8.0', 'net10.0', 'net48')) {
        $target = Join-Path $folder $framework
        dotnet build $project -c $Configuration -f $framework -o $target -v q -nologo
        if ($LASTEXITCODE -ne 0) { throw "Build failed for $framework." }
        if (-not (Test-Path -LiteralPath (Join-Path $target 'IfcHopper.gha'))) { throw "Missing $framework build." }
    }
    # With -o, IfcHopper.Core builds into the same folder and copies its own references there, bypassing
    # ExcludeRhinoProvidedFrameworkAssemblies in IfcHopper.csproj. Remove them again: in .NET Framework mode a
    # second copy of a library Rhino 8 provides breaks type identity (docs/BUILDING.md).
    $provided = ([xml](Get-Content $project)).Project.PropertyGroup.RhinoProvidedFrameworkAssemblies | Where-Object { $_ } | Select-Object -First 1
    if (-not $provided) { throw 'RhinoProvidedFrameworkAssemblies not found in IfcHopper.csproj.' }
    foreach ($name in $provided.Split(';') | ForEach-Object { $_.Trim() } | Where-Object { $_ }) {
        $dll = Join-Path $folder "net48\$name.dll"
        if (Test-Path -LiteralPath $dll) { Remove-Item -LiteralPath $dll }
    }
    Get-ChildItem -LiteralPath $folder -Recurse -File -Filter '*.pdb' | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
    if (Get-ChildItem -LiteralPath $folder -Recurse -File | Where-Object { $_.Name -in @('RhinoCommon.dll', 'Grasshopper.dll', 'GH_IO.dll') }) {
        throw 'Package contains host SDK assemblies; do not distribute.'
    }
    Copy-Item (Join-Path $root 'LICENSE') (Join-Path $folder 'LICENSE.txt')
    Copy-Item (Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.txt') $folder
    [IO.File]::WriteAllText((Join-Path $folder 'INSTALL.txt'), ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'INSTALL.txt')) -replace '\{version\}', $version))

    # Finish the archive before replacing any existing package.
    $stagedZip = Join-Path $stage 'package.zip'
    New-ReproducibleZip $folder $stagedZip $time
    Move-Item -LiteralPath $stagedZip -Destination $zip -Force
} finally {
    if (Test-Path -LiteralPath $stage) {
        $resolvedStage = (Resolve-Path -LiteralPath $stage).Path
        $resolvedArtifacts = (Resolve-Path -LiteralPath $artifacts).Path
        if ((Split-Path -Parent $resolvedStage) -ne $resolvedArtifacts) { throw 'Staging folder is outside artifacts.' }
        Remove-Item -LiteralPath $resolvedStage -Recurse -Force
    }
}
Write-Output $zip
