#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Low')]
param(
    [Parameter(Mandatory = $true)][string]$RuntimeDirectory,
    [string]$BackupArchive,
    [string]$ReportPath,
    [switch]$ReportOnly,
    [switch]$VerifyOnly
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($RuntimeDirectory).TrimEnd('\', '/')
$prefix = $root + [IO.Path]::DirectorySeparatorChar
if (-not [IO.File]::Exists((Join-Path $root 'program\soffice.com')) -or
    -not [IO.Directory]::Exists((Join-Path $root 'share\registry'))) {
    throw "Not a LibreOffice runtime directory: $root"
}
function Get-RuntimeFontHash([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($stream)) }
    finally { $sha.Dispose(); $stream.Dispose() }
}
$candidates = [Collections.Generic.List[object]]::new()
foreach ($relative in @('help', 'share\extensions', 'Fonts')) {
    $folder = Join-Path $root $relative
    if (-not [IO.Directory]::Exists($folder)) { continue }
    foreach ($file in Get-ChildItem -LiteralPath $folder -Recurse -File -Force) {
        if ($relative -eq 'Fonts') {
            # Keep the renderer's font copy. Remove the installer copy only if
            # the corresponding runtime font exists and its contents match.
            $fontRelative = $file.FullName.Substring($folder.Length + 1)
            $twin = Join-Path (Join-Path $root 'share\fonts\truetype') $fontRelative
            if (-not [IO.File]::Exists($twin) -or $file.Length -ne ([IO.FileInfo]$twin).Length -or
                (Get-RuntimeFontHash $file.FullName) -ne (Get-RuntimeFontHash $twin)) {
                Write-Verbose "Keeping font without an identical runtime copy: $($file.FullName)"
                continue
            }
        }
        $candidates.Add([pscustomobject]@{Path=$file.FullName;Relative=$file.FullName.Substring($prefix.Length);Group=$relative;Bytes=$file.Length})
    }
}
$report = [pscustomobject]@{
    Runtime=$root;Files=$candidates.Count;Bytes=($candidates|Measure-Object Bytes -Sum).Sum
    Groups=@($candidates|Group-Object Group|ForEach-Object {[pscustomobject]@{Group=$_.Name;Files=$_.Count;Bytes=($_.Group|Measure-Object Bytes -Sum).Sum}})
}
if (-not $ReportOnly -and -not $VerifyOnly) {
    $approved = @($candidates|Where-Object {$PSCmdlet.ShouldProcess($_.Path,'Remove unused Office help, disabled extensions or duplicate font')})
    if ($BackupArchive -and $approved.Count -gt 0) {
        $archivePath=[IO.Path]::GetFullPath($BackupArchive)
        if ($archivePath.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)) {throw 'Backup archive must be outside the runtime.'}
        Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($archivePath))
        $stream=[IO.File]::Open($archivePath,[IO.FileMode]::CreateNew,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
        try {
            $zip=[IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create,$true)
            try {foreach($file in $approved) {[void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file.Path,$file.Relative.Replace('\','/'),[IO.Compression.CompressionLevel]::Fastest)}}
            finally {$zip.Dispose()}
        } finally {$stream.Dispose()}
    }
    $empty=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($file in $approved) {
        if (-not [IO.Path]::GetFullPath($file.Path).StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)) {throw "Removal path escapes the runtime: $($file.Path)"}
        [IO.File]::Delete($file.Path)
        $directory=[IO.Path]::GetDirectoryName($file.Path)
        while($directory -and $directory.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)) {
            [void]$empty.Add($directory)
            $directory=[IO.Path]::GetDirectoryName($directory)
        }
    }
    foreach($directory in @($empty|Sort-Object Length -Descending)) {
        if ([IO.Directory]::Exists($directory) -and [IO.Directory]::GetFileSystemEntries($directory).Length -eq 0) {[IO.Directory]::Delete($directory,$false)}
    }
}
if ($ReportPath -and -not $WhatIfPreference) {$report|ConvertTo-Json -Depth 5|Set-Content -LiteralPath $ReportPath -Encoding UTF8}
if ($VerifyOnly -and $candidates.Count -ne 0) {throw "Found $($candidates.Count) unnecessary Office runtime files."}
Write-Output ('Lean Office runtime: {0} unused files, {1:N1} MB.' -f $candidates.Count,($report.Bytes/1000000))