#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Low')]
param(
    [Parameter(Mandatory = $true)][ValidateNotNullOrEmpty()][string]$RuntimeDirectory,
    [string]$SourceDirectory,
    [switch]$ReportOnly,
    [switch]$VerifyOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$runtimeRoot = [IO.Path]::GetFullPath($RuntimeDirectory).TrimEnd('\', '/')
$runtimePrefix = $runtimeRoot + [IO.Path]::DirectorySeparatorChar
if (-not [IO.File]::Exists((Join-Path $runtimeRoot 'MultiExplorer.ViewerHost.exe')) -or
    -not [IO.Directory]::Exists((Join-Path $runtimeRoot 'QuickLook.Plugin'))) {
    throw "Not a private viewer runtime directory: $runtimeRoot"
}
$sourceRoot = $null
if ($SourceDirectory) {
    $sourceRoot = [IO.Path]::GetFullPath($SourceDirectory).TrimEnd('\', '/')
    if (-not [IO.File]::Exists((Join-Path $sourceRoot 'MultiExplorer.ViewerHost.exe')) -or
        -not [IO.Directory]::Exists((Join-Path $sourceRoot 'QuickLook.Plugin'))) {
        throw "Not a private viewer source directory: $sourceRoot"
    }
}

$candidates = @(Get-ChildItem -LiteralPath $runtimeRoot -Recurse -File -Force |
    Where-Object {
        $relative = $_.FullName.Substring($runtimePrefix.Length)
        # The host is x64, even on ARM64 Windows. Leave Office's own support
        # libraries and every x64 plug-in/decoder intact.
        $relative -match '^QuickLook\.Plugin\\.*(?:\\(?:x86|arm64|win-x86|win-arm64|LAVFilters-x86|LAVFilters-arm64)\\|-(?:x86|arm64)\.dll$)' -or
        $relative -match '^QuickLook\.Plugin\\[^\\]+\\runtimes\\(?:linux|osx)(?:-[^\\]+)?\\' -or
        $relative -match '^QuickLook\.Plugin\\.*\.pdb$' -or
        $relative -match '^QuickLook(?:\.Common)?\.pdb$' -or
        $relative -eq 'QuickLook.Native32.dll' -or
        $relative -match '^OfficeRenderer\\program\\[^\\]+\.dmp$' -or
        $relative -match '(?:^|\\)__pycache__\\' -or
        $relative -match '^Source\\LibreOffice\\[^\\]+\.tar\.xz$' -or
        ($sourceRoot -and -not [IO.File]::Exists((Join-Path $sourceRoot $relative)))
    })
$bytes = if ($candidates.Count -gt 0) { ($candidates | Measure-Object Length -Sum).Sum } else { 0 }
if ($VerifyOnly -and $candidates.Count -gt 0) {
    throw "Found $($candidates.Count) files excluded from the x64 viewer payload."
}
if (-not $ReportOnly -and -not $VerifyOnly) {
    foreach ($file in $candidates) {
        $fullPath = [IO.Path]::GetFullPath($file.FullName)
        if (-not $fullPath.StartsWith($runtimePrefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Removal path escapes the private viewer runtime: $fullPath"
        }
        if ($PSCmdlet.ShouldProcess($fullPath, 'Remove unused architecture, vendor symbols, generated diagnostics/cache or separate Office source')) {
            [IO.File]::Delete($fullPath)
        }
    }
}
Write-Output ('Lean x64 viewer: {0} excluded files, {1:N1} MiB.' -f $candidates.Count, ($bytes / 1MB))
