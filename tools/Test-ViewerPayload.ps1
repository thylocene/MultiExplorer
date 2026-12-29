#Requires -Version 5.1
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$optimizer = Join-Path (Split-Path -Parent $PSScriptRoot) 'MultiExplorer.ViewerHost\Optimize-ViewerRuntime.ps1'
$manifestGenerator = Join-Path (Split-Path -Parent $PSScriptRoot) 'MultiExplorer.Installer\Generate-PublishedFiles.ps1'
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('MultiExplorer.ViewerPayload.Tests.' + [guid]::NewGuid().ToString('N'))
$publish = Join-Path $testRoot 'Publish'
$runtime = Join-Path $publish 'BuiltInViewer'
$source = Join-Path $testRoot 'Source'
$manifest = Join-Path $testRoot 'PublishedFiles.wxs'
$retained = @(
    'MultiExplorer.ViewerHost.exe', 'MultiExplorer.ViewerHost.pdb', 'LICENSE-GPL.txt',
    'Source\QuickLook-source.zip', 'Source\MultiExplorer.ViewerHost\Program.cs',
    'Source\LibreOffice\README.txt', 'OfficeRenderer\SOURCE.txt', 'OfficeRenderer\office_preview.py',
    'OfficeRenderer\program\spsupp_x86.dll',
    'QuickLook.Plugin\QuickLook.Plugin.PDFViewer\QuickLook.Plugin.PDFViewer.dll',
    'QuickLook.Plugin\QuickLook.Plugin.PDFViewer\x64\pdfium.dll',
    'QuickLook.Plugin\QuickLook.Plugin.ImageViewer\Magick.Native-Q8-x64.dll',
    'QuickLook.Plugin\QuickLook.Plugin.VideoViewer\runtimes\win-x64\native\MediaInfo.dll',
    'QuickLook.Plugin\QuickLook.Plugin.HtmlViewer\runtimes\win-x64\native\WebView2Loader.dll',
    'QuickLook.Plugin\QuickLook.Plugin.VideoViewer\LAVFilters-x64\avcodec-lav-62.dll',
    'QuickLook.Plugin\QuickLook.Plugin.HelixViewer\runtimes\win-x64\native\assimp.dll',
    'QuickLook.Plugin\QuickLook.Plugin.HelixViewer\runtimes\win\native\support.dll',
    'QuickLook.Plugin\QuickLook.Plugin.HelixViewer\runtimes\linux-notes.txt',
    'OfficeRenderer\program\LAVFilters-x86\support.dll'
)
$excluded = @(
    'QuickLook.pdb',
    'QuickLook.Native32.dll',
    'Source\LibreOffice\libreoffice-26.2.6.3.tar.xz',
    'Source\LibreOffice\libreoffice-dictionaries-26.2.6.3.tar.xz',
    'Source\LibreOffice\libreoffice-translations-26.2.6.3.tar.xz',
    'QuickLook.Plugin\QuickLook.Plugin.PDFViewer\QuickLook.Plugin.PDFViewer.pdb',
    'QuickLook.Plugin\QuickLook.Plugin.PDFViewer\x86\pdfium.dll',
    'QuickLook.Plugin\QuickLook.Plugin.PDFViewer\arm64\pdfium.dll',
    'QuickLook.Plugin\QuickLook.Plugin.ImageViewer\Magick.Native-Q8-x86.dll',
    'QuickLook.Plugin\QuickLook.Plugin.ImageViewer\Magick.Native-Q8-arm64.dll',
    'QuickLook.Plugin\QuickLook.Plugin.HelixViewer\runtimes\win-x86\native\assimp.dll',
    'QuickLook.Plugin\QuickLook.Plugin.HtmlViewer\runtimes\win-arm64\native\WebView2Loader.dll',
    'QuickLook.Plugin\QuickLook.Plugin.VideoViewer\LAVFilters-x86\avcodec-lav-62.dll',
    'QuickLook.Plugin\QuickLook.Plugin.VideoViewer\LAVFilters-arm64\avcodec-lav-62.dll',
    'QuickLook.Plugin\QuickLook.Plugin.HelixViewer\runtimes\linux-x64\native\libassimp.so',
    'QuickLook.Plugin\QuickLook.Plugin.HelixViewer\runtimes\linux-arm64\native\libassimp.so',
    'QuickLook.Plugin\QuickLook.Plugin.HelixViewer\runtimes\linux-musl-x64\native\libassimp.so',
    'QuickLook.Plugin\QuickLook.Plugin.HelixViewer\runtimes\osx-x64\native\libassimp.dylib',
    'QuickLook.Plugin\QuickLook.Plugin.HelixViewer\runtimes\osx-arm64\native\libassimp.dylib',
    'QuickLook.Plugin\QuickLook.Plugin.HelixViewer\runtimes\linux\native\libassimp.so',
    'QuickLook.Plugin\QuickLook.Plugin.HelixViewer\runtimes\osx\native\libassimp.dylib'
)
$stale = @('debug-only-decoder.dll')
$diagnostics = @('OfficeRenderer\program\obsolete.dmp',
    'OfficeRenderer\program\__pycache__\stale.pyc')
function Assert-Files([string[]]$Paths, [bool]$Exist) {
    foreach ($path in $Paths) {
        if ([IO.File]::Exists((Join-Path $runtime $path)) -ne $Exist) {
            throw "Unexpected viewer payload file state (expected exists=$Exist): $path"
        }
    }
}
try {
    foreach ($relative in @('resources.pri', 'Assets\Square44x44Logo.png',
        'Assets\Square44x44Logo.targetsize-32_altform-unplated.png')) {
        $file = Join-Path $publish $relative
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
        [IO.File]::WriteAllText($file, 'identity fixture')
    }
    foreach ($relative in ($retained + $excluded + $stale + $diagnostics)) {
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
    Assert-Files ($retained + $excluded + $stale + $diagnostics) $true
    & $optimizer -RuntimeDirectory $runtime -WhatIf
    Assert-Files ($retained + $excluded + $stale + $diagnostics) $true
    $rejected = $false
    try { & $optimizer -RuntimeDirectory $runtime -VerifyOnly }
    catch { $rejected = $_.Exception.Message -like '*excluded from the x64 viewer payload*' }
    if (-not $rejected) { throw 'Verification accepted a stale oversized payload.' }
    $rejected = $false
    try { & $manifestGenerator -PublishDir $publish -OutputPath $manifest }
    catch { $rejected = $_.Exception.Message -like '*excluded from the x64 viewer payload*' }
    if (-not $rejected) { throw 'Installer harvesting accepted a stale oversized payload.' }

    & $optimizer -RuntimeDirectory $runtime
    Assert-Files $retained $true
    Assert-Files $excluded $false
    Assert-Files $diagnostics $false
    Assert-Files $stale $true
    & $optimizer -RuntimeDirectory $runtime -SourceDirectory $source -ReportOnly
    Assert-Files $stale $true
    & $optimizer -RuntimeDirectory $runtime -SourceDirectory $source
    Assert-Files $stale $false
    Assert-Files $retained $true
    & $optimizer -RuntimeDirectory $runtime -VerifyOnly
    & $optimizer -RuntimeDirectory $runtime
    Assert-Files $retained $true

    & $manifestGenerator -PublishDir $publish -OutputPath $manifest
    [xml]$xml = [IO.File]::ReadAllText($manifest)
    $packagedSources = @($xml.SelectNodes('//*[local-name()="File"]') | ForEach-Object { $_.Source })
    foreach ($relative in $retained) {
        if ($packagedSources -notcontains ('$(var.PublishDir)BuiltInViewer\' + $relative)) {
            throw "Installer harvesting omitted retained viewer content: $relative"
        }
    }
    foreach ($relative in ($excluded + $stale + $diagnostics)) {
        if ($packagedSources -contains ('$(var.PublishDir)BuiltInViewer\' + $relative)) {
            throw "Installer harvesting included excluded viewer content: $relative"
        }
    }
    $rejected = $false
    try { & $optimizer -RuntimeDirectory $testRoot }
    catch { $rejected = $_.Exception.Message -like 'Not a private viewer runtime directory:*' }
    if (-not $rejected) { throw 'Cleanup accepted a directory outside the private viewer runtime.' }
    Write-Output 'Viewer payload checks passed: selection, report-only, WhatIf, source synchronization, stale rejection, installer harvesting, idempotence and invalid root.'
}
finally {
    $temporaryParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/')
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($testRoot)) -ne $temporaryParent) {
        throw "Refusing to remove unexpected test directory: $testRoot"
    }
    if ([IO.Directory]::Exists($testRoot)) { Remove-Item -LiteralPath $testRoot -Recurse -Force }
}
