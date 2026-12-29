[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Low')]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$RuntimeDirectory,
    [string]$BackupDirectory,
    [string]$ReportPath,
    [switch]$ReportOnly,
    [switch]$VerifyOnly
)

$ErrorActionPreference = 'Stop'
$runtimeRoot = [IO.Path]::GetFullPath($RuntimeDirectory).TrimEnd('\', '/')
$runtimePrefix = $runtimeRoot + [IO.Path]::DirectorySeparatorChar
if (-not [IO.File]::Exists((Join-Path $runtimeRoot 'program\soffice.com')) -or
    -not [IO.Directory]::Exists((Join-Path $runtimeRoot 'share\registry'))) {
    throw "Not a LibreOffice runtime directory: $runtimeRoot"
}

function Test-OtherLanguage([string]$Language) {
    return $Language -match '^[a-z]{2,3}(?:[-_@][a-z0-9]+)*$' -and
        $Language -notmatch '^en(?:[-_]|$)'
}

function Get-LanguageAssetReason([string]$RelativePath) {
    switch -Regex ($RelativePath.Replace('\', '/')) {
        '^program/resource/([^/]+)/' {
            if (Test-OtherLanguage $Matches[1]) { return 'Translated interface resources' }
        }
        '^share/extensions/dict-([^/]+)/' {
            if (Test-OtherLanguage $Matches[1]) { return 'Non-English dictionaries' }
        }
        '^share/extensions/[^/]+/help/([^/]+)/' {
            if (Test-OtherLanguage $Matches[1]) { return 'Translated extension help' }
        }
        '^share/extensions/[^/]+/description-([^/]+)\.txt$' {
            if (Test-OtherLanguage $Matches[1]) { return 'Translated extension descriptions' }
        }
        '^share/extensions/[^/]+/locale/[^/_]+_([^/]+)\.properties$' {
            if (Test-OtherLanguage $Matches[1]) { return 'Translated extension labels' }
        }
        '^share/registry/Langpack-([^/]+)\.xcd$' {
            if (Test-OtherLanguage $Matches[1]) { return 'Interface language registration' }
        }
        '^share/registry/res/(?:fcfg_langpack_|registry_)([^/]+)\.xcd$' {
            if (Test-OtherLanguage $Matches[1]) { return 'Translated configuration labels' }
        }
        '^readmes/readme_([^/]+)\.txt$' {
            if (Test-OtherLanguage $Matches[1]) { return 'Translated readmes' }
        }
        '^share/autocorr/acor_([^/]+)\.dat$' {
            if (Test-OtherLanguage $Matches[1]) { return 'Non-English AutoCorrect' }
        }
        '^share/autotext/([^/]+)/' {
            if (Test-OtherLanguage $Matches[1]) { return 'Non-English AutoText' }
        }
        '^share/wizards/resources_([^/]+)\.properties$' {
            if (Test-OtherLanguage $Matches[1]) { return 'Translated wizard resources' }
        }
        '^share/template/common/l10n/([a-z]{2,3}(?:_[A-Z]{2})?)_' {
            if (Test-OtherLanguage $Matches[1]) { return 'Non-English document templates' }
        }
    }
    return $null
}

$candidates = @(Get-ChildItem -LiteralPath $runtimeRoot -Recurse -File -Force | ForEach-Object {
    $relative = $_.FullName.Substring($runtimePrefix.Length)
    $reason = Get-LanguageAssetReason $relative
    if ($reason) {
        [pscustomobject]@{ Path = $_.FullName; RelativePath = $relative; Reason = $reason; Bytes = $_.Length }
    }
})
$bytes = ($candidates | Measure-Object -Property Bytes -Sum).Sum
$report = [pscustomobject]@{
    RuntimeDirectory = $runtimeRoot
    Mode = $(if ($ReportOnly -or $VerifyOnly -or $WhatIfPreference) { 'Inspect' } else { 'Trim' })
    Files = $candidates.Count
    Bytes = $bytes
    Groups = @($candidates | Group-Object Reason | ForEach-Object {
        [pscustomobject]@{ Reason = $_.Name; Files = $_.Count; Bytes = ($_.Group | Measure-Object Bytes -Sum).Sum }
    })
    Entries = $candidates
}

if (-not $ReportOnly -and -not $VerifyOnly) {
    $approved = @($candidates | Where-Object { $PSCmdlet.ShouldProcess($_.Path, 'Remove non-English LibreOffice language asset') })
    if ($BackupDirectory -and $approved.Count -gt 0) {
        $backupRoot = [IO.Path]::GetFullPath($BackupDirectory).TrimEnd('\', '/')
        if ($backupRoot.Equals($runtimeRoot, [StringComparison]::OrdinalIgnoreCase) -or
            $backupRoot.StartsWith($runtimePrefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'The backup directory must be outside the runtime directory.'
        }
        foreach ($file in $approved) {
            $backupPath = [IO.Path]::GetFullPath((Join-Path $backupRoot $file.RelativePath))
            if (-not $backupPath.StartsWith($backupRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Backup path escapes the backup directory: $backupPath"
            }
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($backupPath)) | Out-Null
            [IO.File]::Copy($file.Path, $backupPath, $false)
        }
    }
    $emptyDirectories = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $approved) {
        if (-not [IO.Path]::GetFullPath($file.Path).StartsWith($runtimePrefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Removal path escapes the runtime directory: $($file.Path)"
        }
        [IO.File]::Delete($file.Path)
        $directory = [IO.Path]::GetDirectoryName($file.Path)
        while ($directory -and $directory.StartsWith($runtimePrefix, [StringComparison]::OrdinalIgnoreCase)) {
            $emptyDirectories.Add($directory) | Out-Null
            $directory = [IO.Path]::GetDirectoryName($directory)
        }
    }
    foreach ($directory in @($emptyDirectories | Sort-Object Length -Descending)) {
        if ([IO.Directory]::Exists($directory) -and [IO.Directory]::GetFileSystemEntries($directory).Length -eq 0) {
            [IO.Directory]::Delete($directory, $false)
        }
    }
}
if ($ReportPath -and -not $WhatIfPreference) {
    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $ReportPath -Encoding UTF8
}
if ($VerifyOnly -and $candidates.Count -gt 0) {
    throw "Found $($candidates.Count) non-English language assets in $runtimeRoot"
}
Write-Output ('English Office runtime: {0} non-English files, {1:N1} MB ({2}).' -f $candidates.Count, ($bytes / 1000000), $report.Mode)
