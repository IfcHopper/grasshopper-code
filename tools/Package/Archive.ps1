# Reproducible archives, dot-sourced by Package.ps1 and Distribute.ps1: entry order and times depend on the
# commit only, so two builds of one commit give identical bytes.

# The commit's time, written to every archive entry. ZIP stores clock time without a zone; UTC keeps it independent
# of the local time zone.
function Get-CommitTime([string]$Root) {
    $seconds = git -C $Root log -1 --format=%ct
    if ($LASTEXITCODE -ne 0 -or -not $seconds) { throw 'Packaging needs Git and a clone of the repository: archive times come from the commit.' }
    if (git -C $Root status --porcelain) {
        Write-Warning 'The working tree has uncommitted changes: this package cannot be reproduced from its commit.'
    }
    [DateTimeOffset]::FromUnixTimeSeconds([long]$seconds)
}

# Packs a folder, including its own name, into a new ZIP. tar.exe is not used because it also records access and
# creation times; Compress-Archive in Windows PowerShell 5.1 writes backslash entry names, which some macOS and Linux
# tools extract as flat file names.
function New-ReproducibleZip([string]$Folder, [string]$Destination, [DateTimeOffset]$Time) {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $Folder = (Resolve-Path -LiteralPath $Folder).ProviderPath
    $prefix = (Split-Path -Parent $Folder).TrimEnd('\').Length + 1
    $files = [IO.Directory]::GetFiles($Folder, '*', [IO.SearchOption]::AllDirectories)
    [Array]::Sort($files, [StringComparer]::Ordinal)
    $archive = [IO.Compression.ZipFile]::Open($Destination, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $files) {
            $entry = $archive.CreateEntry($file.Substring($prefix).Replace('\', '/'), [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = $Time
            $target = $entry.Open()
            try {
                $source = [IO.File]::OpenRead($file)
                try { $source.CopyTo($target) } finally { $source.Dispose() }
            } finally { $target.Dispose() }
        }
    } finally { $archive.Dispose() }
}

# Sets the time of every entry in an existing archive; the contents stay as they are. Yak stamps files with their
# build time and the manifest with the current time.
function Set-ArchiveTime([string]$Path, [DateTimeOffset]$Time) {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::Open($Path, [IO.Compression.ZipArchiveMode]::Update)
    try {
        foreach ($entry in $archive.Entries) { $entry.LastWriteTime = $Time }
    } finally { $archive.Dispose() }
}
