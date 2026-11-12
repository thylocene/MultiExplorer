#Requires -Version 5.1
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$optimizer = Join-Path (Split-Path -Parent $PSScriptRoot) 'MultiExplorer.ViewerHost\Optimize-ViewerRuntime.ps1'
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('MultiExplorer.ViewerPayload.Tests.' + [guid]::NewGuid().ToString('N'))
$runtime = Join-Path $testRoot 'Viewer'
$source = Join-Path $testRoot 'Source'
$retained = @(
    'MultiExplorer.ViewerHost.exe', 'MultiExplorer.ViewerHost.pdb', 'LICENSE-GPL.txt',
    'Source\QuickLook-source.zip', 'Source\MultiExplorer.ViewerHost\Program.cs',
    'Source\LibreOffice\README.txt', 'OfficeRenderer\SOURCE.txt', 'OfficeRenderer\office_preview.py',
    'OfficeRenderer\program\spsupp_x86.dll',
    'QuickLook.Plugin\QuickLook.Plugin.PDFViewer\QuickLook.Plugin.PDFViewer.dll',
    'QuickLook.Plugin\QuickLook.Plugin.PDFViewer\x64\pdfium.dll',
    'QuickLook.Plugin\QuickLook.Plugin.ImageViewer\Magick.Native-Q8-x64.dll',
    'QuickLook.Plugin\QuickLook.Plugin.VideoViewer\runtimes\win-x64\native\MediaInfo.dll',
    'QuickLook.Plugin\QuickLook.Plugin.HtmlViewer\runtimes\win-x64\native\WebView2Loader.dll'
)
$excluded = @(
    'QuickLook.pdb',
    'Source\LibreOffice\libreoffice-26.2.6.3.tar.xz',
    'Source\LibreOffice\libreoffice-dictionaries-26.2.6.3.tar.xz',
    'Source\LibreOffice\libreoffice-translations-26.2.6.3.tar.xz',
    'QuickLook.Plugin\QuickLook.Plugin.PDFViewer\QuickLook.Plugin.PDFViewer.pdb',
    'QuickLook.Plugin\QuickLook.Plugin.PDFViewer\x86\pdfium.dll',
    'QuickLook.Plugin\QuickLook.Plugin.PDFViewer\arm64\pdfium.dll',
    'QuickLook.Plugin\QuickLook.Plugin.ImageViewer\Magick.Native-Q8-x86.dll',
    'QuickLook.Plugin\QuickLook.Plugin.ImageViewer\Magick.Native-Q8-arm64.dll',
    'QuickLook.Plugin\QuickLook.Plugin.HelixViewer\runtimes\win-x86\native\assimp.dll',
    'QuickLook.Plugin\QuickLook.Plugin.HtmlViewer\runtimes\win-arm64\native\WebView2Loader.dll'
)
$stale = @('debug-only-decoder.dll', 'OfficeRenderer\program\obsolete.dmp',
    'OfficeRenderer\program\__pycache__\stale.pyc')
function Assert-Files([string[]]$Paths, [bool]$Exist) {
    foreach ($path in $Paths) {
        if ([IO.File]::Exists((Join-Path $runtime $path)) -ne $Exist) {
            throw "Unexpected viewer payload file state (expected exists=$Exist): $path"
        }
    }
}
try {
    foreach ($relative in ($retained + $excluded + $stale)) {
        $file = Join-Path $runtime $relative
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
        [IO.File]::WriteAllText($file, 'payload fixture')
    }
    foreach ($relative in $retained) {
        $file = Join-Path $source $relative
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
        [IO.File]::WriteAllText($file, 'payload fixture')
    }
    & $optimizer -RuntimeDirectory $runtime -ReportOnly
    Assert-Files ($retained + $excluded) $true
    & $optimizer -RuntimeDirectory $runtime -WhatIf
    Assert-Files ($retained + $excluded) $true
    $rejected = $false
    try { & $optimizer -RuntimeDirectory $runtime -VerifyOnly }
    catch { $rejected = $_.Exception.Message -like '*excluded from the x64 viewer payload*' }
    if (-not $rejected) { throw 'Verification accepted a stale oversized payload.' }

    & $optimizer -RuntimeDirectory $runtime
    Assert-Files $retained $true
    Assert-Files $excluded $false
    Assert-Files $stale $true
    & $optimizer -RuntimeDirectory $runtime -SourceDirectory $source -ReportOnly
    Assert-Files $stale $true
    & $optimizer -RuntimeDirectory $runtime -SourceDirectory $source
    Assert-Files $stale $false
    Assert-Files $retained $true
    & $optimizer -RuntimeDirectory $runtime -VerifyOnly
    & $optimizer -RuntimeDirectory $runtime
    Assert-Files $retained $true

    $rejected = $false
    try { & $optimizer -RuntimeDirectory $testRoot }
    catch { $rejected = $_.Exception.Message -like 'Not a private viewer runtime directory:*' }
    if (-not $rejected) { throw 'Cleanup accepted a directory outside the private viewer runtime.' }
    Write-Output 'Viewer payload checks passed: selection, report-only, WhatIf, source synchronization, stale rejection, idempotence and invalid root.'
}
finally {
    $temporaryParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/')
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($testRoot)) -ne $temporaryParent) {
        throw "Refusing to remove unexpected test directory: $testRoot"
    }
    if ([IO.Directory]::Exists($testRoot)) { Remove-Item -LiteralPath $testRoot -Recurse -Force }
}
