# Creates local plugin ZIP, Rhino 8/9 Yak packages and samples ZIP; never authenticates or publishes.
param(
    [string]$YakPath = 'C:\Program Files\Rhino 9\System\Yak.exe',
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$KeepStage
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $YakPath -PathType Leaf)) { throw 'Set -YakPath to the Rhino 9 Yak executable.' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$project = Join-Path $root 'IfcHopper/IfcHopper.csproj'
$version = ([xml](Get-Content -LiteralPath $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$sdk = @(([xml](Get-Content -LiteralPath $project)).Project.ItemGroup.PackageReference |
    Where-Object { $_.Include -eq 'Grasshopper' })
if ($sdk.Count -ne 1 -or $sdk[0].Version -notmatch '^(\d+)\.(\d+)\.') {
    throw 'Cannot determine the Rhino target from the pinned Grasshopper SDK version.'
}
$rhinoTag = "rh$($Matches[1])_$($Matches[2])"
& (Join-Path $PSScriptRoot 'Package.ps1') -Configuration $Configuration
$artifacts = Join-Path $root 'artifacts'
if ($Configuration -eq 'Debug') { $artifacts = Join-Path $artifacts 'debug' }
$zip = Join-Path $artifacts "IfcHopper-$version.zip"
# Unique staging preserves prior packages and unrelated local artifacts.
$stage = Join-Path $artifacts ('yak-stage-' + [guid]::NewGuid().ToString('N'))
try {
    Expand-Archive -LiteralPath $zip -DestinationPath $stage
    $content = Join-Path $stage 'IfcHopper'
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'manifest.yml') -Destination $content
    Copy-Item -LiteralPath (Join-Path $root 'IfcHopper/Resources/IfcHopper.png') -Destination (Join-Path $content 'icon.png')
    if (Get-ChildItem -LiteralPath $content -Recurse -File | Where-Object { $_.Name -in @('RhinoCommon.dll', 'Grasshopper.dll', 'GH_IO.dll') }) {
        throw 'Package contains host SDK assemblies; do not distribute.'
    }
    Push-Location $content
    try {
        & $YakPath build --platform any --version $version
        if ($LASTEXITCODE -ne 0) { throw 'Yak build failed.' }
    } finally { Pop-Location }
    $packages = @(Get-ChildItem -LiteralPath $content -Filter '*.yak')
    if ($packages.Count -ne 1) { throw 'Expected one Yak package.' }
    if ($packages[0].Name -like '*-any-any.yak') {
        # Yak 0.15.5 can exit successfully after Windows Application Control blocks assembly inspection.
        # In that case use the referenced SDK's minimum host tag, as normal inspection would, rather
        # than offering an unrestricted package. Keep this fallback until Yak reports inspection failure
        # with a failing exit code. This does not establish runtime compatibility or bypass assembly policy.
        $taggedName = $packages[0].Name -replace '-any-any\.yak$', "-$rhinoTag-any.yak"
        $taggedPath = Join-Path $content $taggedName
        Move-Item -LiteralPath $packages[0].FullName -Destination $taggedPath
        Write-Warning "Yak could not infer a Rhino version; tagged from the referenced SDK: $taggedName. Host loading remains unverified."
        $packages = @(Get-Item -LiteralPath $taggedPath)
    }
    if (-not $packages[0].Name.EndsWith("-$rhinoTag-any.yak", [StringComparison]::OrdinalIgnoreCase)) {
        throw "Yak tag differs from the pinned SDK target ($rhinoTag): $($packages[0].Name). Inspect the build references before distributing."
    }
    $rhino8Package = Join-Path $artifacts $packages[0].Name
    $rhino9Package = Join-Path $artifacts ($packages[0].Name -replace "-$rhinoTag-any\.yak$", '-rh9_0-any.yak')
    Copy-Item -LiteralPath $packages[0].FullName -Destination $rhino8Package
    Copy-Item -LiteralPath $packages[0].FullName -Destination $rhino9Package

    $sampleRoot = Join-Path $root 'samples'
    $sampleStage = Join-Path $stage 'IfcHopper samples'
    New-Item -ItemType Directory -Path $sampleStage | Out-Null
    $sampleFiles = Get-ChildItem -LiteralPath $sampleRoot -File |
        Where-Object { $_.Extension -in @('.gh', '.3dm') -or $_.Name -eq 'README.md' }
    foreach ($sample in $sampleFiles) { Copy-Item -LiteralPath $sample.FullName -Destination $sampleStage }
    Copy-Item -LiteralPath (Join-Path $sampleRoot 'ifc') -Destination $sampleStage -Recurse
    $sampleZip = Join-Path $artifacts "ifchopper-samples-$version.zip"
    # Windows PowerShell 5.1's Compress-Archive writes backslash entry names, which some
    # macOS and Linux tools extract as flat file names. tar.exe writes forward slashes,
    # as for the plugin ZIP in Package.ps1.
    $stagedSampleZip = Join-Path $stage 'samples.zip'
    & (Join-Path $env:SystemRoot 'System32\tar.exe') -a -c -f $stagedSampleZip -C $stage 'IfcHopper samples'
    if ($LASTEXITCODE -ne 0) { throw 'Samples zip failed.' }
    Move-Item -LiteralPath $stagedSampleZip -Destination $sampleZip -Force
} finally {
    if (-not $KeepStage -and (Test-Path -LiteralPath $stage)) {
        $resolvedStage = (Resolve-Path -LiteralPath $stage).Path
        $resolvedArtifacts = (Resolve-Path -LiteralPath $artifacts).Path
        if ((Split-Path -Parent $resolvedStage) -ne $resolvedArtifacts) { throw 'Staging folder is outside artifacts.' }
        Remove-Item -LiteralPath $resolvedStage -Recurse -Force
    }
}
Get-FileHash -Algorithm SHA256 -LiteralPath $zip, $rhino8Package, $rhino9Package, $sampleZip |
    ForEach-Object { '{0}  {1}' -f $_.Hash, $_.Path }
