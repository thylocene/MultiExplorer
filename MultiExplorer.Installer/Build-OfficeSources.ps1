#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateNotNullOrEmpty()][string]$OutputPath,
    [switch]$VerifyOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$projectRoot = Split-Path -Parent $PSScriptRoot
$officeRoot = Join-Path $projectRoot 'ThirdParty\LibreOffice'
$expectedSources = [ordered]@{
    'libreoffice-26.2.6.3.tar.xz' = '3A2570AA7087BF8E0CBDF49AC5BD0E452C2025274AF99E07882DAA104C5685BD'
    'libreoffice-dictionaries-26.2.6.3.tar.xz' = '5C0B2ACF3D734D2CEDE32E3B37B5FBDD73DDA9A1FBE6B5A00D98F7E234A40C9B'
    'libreoffice-translations-26.2.6.3.tar.xz' = 'ED3575BA14FCD50FD52C61CB8C54ADE2B57567CC916AA5C327B3C631192D345B'
}
$inputs = [ordered]@{}
function Get-SourceHash([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
    finally { $sha.Dispose(); $stream.Dispose() }
}
foreach ($name in $expectedSources.Keys) {
    $inputs['LibreOffice/' + $name] = Join-Path $officeRoot ('Source\' + $name)
}
foreach ($name in @('Provenance.txt', 'Runtime\license.txt', 'Runtime\LICENSE.html', 'Runtime\NOTICE')) {
    $inputs[[IO.Path]::GetFileName($name)] = Join-Path $officeRoot $name
}
foreach ($name in @('SOURCE.txt', 'office_preview.py', 'EnglishRuntime.targets',
        'Set-EnglishRuntime.ps1', 'Optimize-OfficeRuntime.ps1')) {
    $inputs['MultiExplorer.OfficeRenderer/' + $name] = Join-Path $projectRoot ('MultiExplorer.OfficeRenderer\' + $name)
}
$hashes = @{}
foreach ($entry in $inputs.GetEnumerator()) {
    if (-not [IO.File]::Exists($entry.Value)) { throw "Missing Office source input: $($entry.Value)" }
    $hashes[$entry.Key] = Get-SourceHash $entry.Value
}
foreach ($name in $expectedSources.Keys) {
    if ($hashes['LibreOffice/' + $name] -ne $expectedSources[$name]) {
        throw "Office source does not match the pinned vendor SHA-256: $name"
    }
}

function Test-SourceArchive([string]$Path) {
    $archive = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        if ($archive.Entries.Count -ne $inputs.Count) {
            throw [IO.InvalidDataException]::new('Office source companion has an unexpected file count.')
        }
        foreach ($entry in $inputs.GetEnumerator()) {
            $archived = $archive.GetEntry($entry.Key)
            if ($null -eq $archived) {
                throw [IO.InvalidDataException]::new("Office source companion is missing $($entry.Key).")
            }
            $stream = $archived.Open()
            $sha = [Security.Cryptography.SHA256]::Create()
            try { $actual = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
            finally { $sha.Dispose(); $stream.Dispose() }
            if ($actual -ne $hashes[$entry.Key]) {
                throw [IO.InvalidDataException]::new("Office source companion SHA-256 mismatch: $($entry.Key)")
            }
        }
    }
    finally { $archive.Dispose() }
}

$outputFull = [IO.Path]::GetFullPath($OutputPath)
if ([IO.Path]::GetExtension($outputFull) -ne '.zip') { throw 'Office source companion must be a ZIP file.' }
if ($VerifyOnly) {
    Test-SourceArchive $outputFull
}
else {
    $stagingRoot = Join-Path ([IO.Path]::GetTempPath()) ('MultiExplorer.OfficeSources.' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($stagingRoot)
    try {
        $stagedArchive = Join-Path $stagingRoot 'Office-Sources.zip'
        $archive = [IO.Compression.ZipFile]::Open($stagedArchive, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($entry in $inputs.GetEnumerator()) {
                # Vendor archives are already compressed; recompressing wastes time.
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,
                    $entry.Value, $entry.Key, [IO.Compression.CompressionLevel]::NoCompression)
            }
        }
        finally { $archive.Dispose() }
        Test-SourceArchive $stagedArchive
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($outputFull))
        Copy-Item -LiteralPath $stagedArchive -Destination $outputFull -Force
        Test-SourceArchive $outputFull
    }
    finally {
        $temporaryParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/')
        if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($stagingRoot)) -ne $temporaryParent) {
            throw "Refusing to clean unexpected Office-source staging directory: $stagingRoot"
        }
        Remove-Item -LiteralPath $stagingRoot -Recurse -Force
    }
}
Write-Output "Verified Office source companion: $($inputs.Count) matching files; $outputFull"
