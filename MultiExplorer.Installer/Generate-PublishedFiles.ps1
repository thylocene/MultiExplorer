#Requires -Version 5.1
param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [Parameter(Mandatory = $true)][string]$OutputPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$publishRoot = [IO.Path]::GetFullPath($PublishDir).TrimEnd('\')
if (-not (Test-Path -LiteralPath $publishRoot -PathType Container)) {
    throw "Published application directory does not exist: $publishRoot"
}

$requiredIdentityVisuals = @(
    "resources.pri"
    "Assets\Square44x44Logo.png"
    "Assets\Square44x44Logo.targetsize-32_altform-unplated.png"
)
$missingIdentityVisuals = @($requiredIdentityVisuals | Where-Object {
    -not (Test-Path -LiteralPath (Join-Path $publishRoot $_) -PathType Leaf)
})
if ($missingIdentityVisuals.Count -gt 0) {
    throw "Published application is missing sparse-package taskbar assets: " +
        ($missingIdentityVisuals -join ", ")
}

# Reject a stale pre-reduction publish even when a caller forces -SkipPublish.
& (Join-Path $PSScriptRoot '..\MultiExplorer.ViewerHost\Optimize-ViewerRuntime.ps1') `
    -RuntimeDirectory (Join-Path $publishRoot 'BuiltInViewer') -VerifyOnly

$directoryIds = @{
    ""       = "INSTALLFOLDER"
    "Assets" = "IDENTITYASSETSFOLDER"
    "ThirdParty\7-Zip" = "SEVENZIPFOLDER"
    "ThirdParty\7-Zip\DOC" = "SEVENZIPDOCFOLDER"
    "ThirdParty\7-Zip\x64" = "SEVENZIPX64FOLDER"
}

function Get-StableId([string]$prefix, [string]$value) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes($value.ToLowerInvariant())
        $hash = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace("-", "")
        return "${prefix}_$($hash.Substring(0, 20))"
    }
    finally { $sha.Dispose() }
}

function Get-StableGuid([string]$value) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes("MultiExplorer/runtime/" + $value.ToLowerInvariant())
        $hash = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace("-", "")
        return "{0}-{1}-{2}-{3}-{4}" -f $hash.Substring(0, 8),
            $hash.Substring(8, 4), $hash.Substring(12, 4),
            $hash.Substring(16, 4), $hash.Substring(20, 12)
    }
    finally { $sha.Dispose() }
}

function Escape-Xml([string]$value) {
    return [Security.SecurityElement]::Escape($value)
}

# The root component keeps its identity across upgrades. RemoveExistingProducts
# runs after the incoming files are installed, so files omitted from that shared
# component can otherwise survive from an older package. Remove only these known
# obsolete files, and only when the current publish no longer supplies them.
$obsoleteRootFiles = @(
    "MultiExplorer.dll"
    "MultiExplorer.deps.json"
    "MultiExplorer.runtimeconfig.json"
    "Microsoft.Windows.SDK.NET.dll"
    "WinRT.Runtime.dll"
    "MultiExplorer.OperationHost.dll"
    "MultiExplorer.OperationHost.deps.json"
    "MultiExplorer.OperationHost.runtimeconfig.json"
    "System.Private.CoreLib.dll"
    "coreclr.dll"
    "clrjit.dll"
    "hostfxr.dll"
    "hostpolicy.dll"
    "createdump.exe"
    "mscordbi.dll"
    "mscordaccore.dll"
) | Where-Object {
    -not (Test-Path -LiteralPath (Join-Path $publishRoot $_) -PathType Leaf)
}

$files = Get-ChildItem -LiteralPath $publishRoot -Recurse -File |
    Where-Object {
        $_.FullName -ne (Join-Path $publishRoot "MultiExplorer.exe") -and
        $_.FullName -ne (Join-Path $publishRoot "MultiExplorer.Identity.msix")
    } |
    Sort-Object FullName

if (-not $files) { throw "No runtime files were found in $publishRoot" }

$groups = $files | Group-Object {
    $relative = $_.FullName.Substring($publishRoot.Length + 1)
    $relativeDirectory = [IO.Path]::GetDirectoryName($relative)
    if ($null -eq $relativeDirectory) { "" } else { $relativeDirectory }
}

$cultureDirectories = [Collections.Generic.List[object]]::new()
$viewerDirectories = [Collections.Generic.List[object]]::new()
$excludedCultureDirectories = [Collections.Generic.HashSet[string]]::new(
    [StringComparer]::OrdinalIgnoreCase)
$unknown = [Collections.Generic.List[object]]::new()

foreach ($group in $groups) {
    $directory = [string]$group.Name
    if ($directoryIds.ContainsKey($directory)) {
        continue
    }

    # Preserve the private renderer layout, including nested engines, fonts,
    # licences and corresponding source. Other unknown roots remain an error.
    if ($directory -eq 'BuiltInViewer' -or $directory.StartsWith('BuiltInViewer\', [StringComparison]::OrdinalIgnoreCase)) {
        $parent = ''
        foreach ($name in $directory.Split([char]'\')) {
            $relative = if ($parent) { $parent + '\' + $name } else { $name }
            if (-not $directoryIds.ContainsKey($relative)) {
                $id = Get-StableId 'PublishedDirectory' $relative
                $viewerDirectories.Add([pscustomobject]@{
                    Id = $id; Name = $name; ParentId = $directoryIds[$parent]; Relative = $relative
                })
                $directoryIds[$relative] = $id
            }
            $parent = $relative
        }
        continue
    }

    $isTopLevelDirectory = -not [string]::IsNullOrWhiteSpace($directory) -and
        $directory.IndexOfAny([char[]]@('\', '/')) -lt 0
    $containsOnlySatelliteAssemblies = @($group.Group | Where-Object {
        -not $_.Name.EndsWith('.resources.dll', [StringComparison]::OrdinalIgnoreCase)
    }).Count -eq 0

    $isCultureDirectory = $false
    $culture = $null
    if ($isTopLevelDirectory -and $containsOnlySatelliteAssemblies) {
        try {
            $culture = [Globalization.CultureInfo]::GetCultureInfo($directory)
            $isCultureDirectory = $culture.Name.Equals($directory, [StringComparison]::OrdinalIgnoreCase)
        }
        catch [Globalization.CultureNotFoundException] {
            $isCultureDirectory = $false
        }
    }

    if (-not $isCultureDirectory) {
        $unknown.Add($group)
        continue
    }

    # The self-contained Windows Desktop runtime can copy localized resource
    # assemblies even with SatelliteResourceLanguages=en. Never harvest them
    # into the MSI; retain English satellites if a future runtime supplies any.
    if ($culture.TwoLetterISOLanguageName -ne 'en') {
        [void]$excludedCultureDirectories.Add($directory)
        continue
    }

    $directoryId = Get-StableId 'PublishedDirectory' $directory
    $directoryIds[$directory] = $directoryId
    $cultureDirectories.Add([pscustomobject]@{
        Id = $directoryId
        Name = $directory
    })
}

if ($unknown.Count -gt 0) {
    throw "Publish output contains unhandled subdirectories: $($unknown.Name -join ', ')"
}

$includedGroups = @($groups | Where-Object {
    -not $excludedCultureDirectories.Contains([string]$_.Name)
})

$sb = [Text.StringBuilder]::new()
[void]$sb.AppendLine('<?xml version="1.0" encoding="utf-8"?>')
[void]$sb.AppendLine('<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">')
[void]$sb.AppendLine('  <Fragment>')

foreach ($viewerDirectory in $viewerDirectories | Sort-Object Relative) {
    [void]$sb.AppendLine("    <DirectoryRef Id=`"$($viewerDirectory.ParentId)`">")
    [void]$sb.AppendLine("      <Directory Id=`"$($viewerDirectory.Id)`" Name=`"$(Escape-Xml $viewerDirectory.Name)`" />")
    [void]$sb.AppendLine('    </DirectoryRef>')
}

if ($cultureDirectories.Count -gt 0) {
    [void]$sb.AppendLine('    <DirectoryRef Id="INSTALLFOLDER">')
    foreach ($cultureDirectory in $cultureDirectories | Sort-Object Name) {
        [void]$sb.AppendLine("      <Directory Id=`"$($cultureDirectory.Id)`" Name=`"$(Escape-Xml $cultureDirectory.Name)`" />")
    }
    [void]$sb.AppendLine('    </DirectoryRef>')
}

[void]$sb.AppendLine('    <ComponentGroup Id="PublishedRuntimeFiles">')

foreach ($group in $includedGroups | Sort-Object Name) {
    $directory = [string]$group.Name
    $componentId = Get-StableId "PublishedComponent" $directory
    $componentGuid = Get-StableGuid $directory
    $registryName = Get-StableId "Runtime" $directory
    [void]$sb.AppendLine("      <Component Id=`"$componentId`" Directory=`"$($directoryIds[$directory])`" Guid=`"$componentGuid`">")

    foreach ($file in $group.Group) {
        $relative = $file.FullName.Substring($publishRoot.Length + 1)
        $source = '$' + '(var.PublishDir)' + $relative
        $fileId = Get-StableId "PublishedFile" $relative
        [void]$sb.AppendLine("        <File Id=`"$fileId`" Source=`"$(Escape-Xml $source)`" />")
    }

    # Shared directory components survive major upgrades. Explicitly remove
    # known obsolete payload files that older packages left in those folders.
    # Scope patterns to application-owned engine folders and retain every file
    # supplied by this publish, including Debug symbols in a non-Release build.
    $obsoleteViewerNames = @()
    if ($directory -eq 'BuiltInViewer') {
        $obsoleteViewerNames = @('QuickLook.Native32.dll', 'QuickLook.pdb',
            'QuickLook.Common.pdb', 'MultiExplorer.ViewerHost.pdb') | Where-Object {
                -not (Test-Path -LiteralPath (Join-Path (Join-Path $publishRoot $directory) $_))
            }
    }
    elseif ($directory -match '^BuiltInViewer\\QuickLook\.Plugin\\[^\\]+$') {
        $obsoleteViewerNames = @('*.pdb', '*-x86.dll', '*-arm64.dll')
    }
    elseif ($directory -eq 'BuiltInViewer\OfficeRenderer\program') {
        $obsoleteViewerNames = @('*.dmp')
    }
    foreach ($obsoleteName in $obsoleteViewerNames) {
        $removeId = Get-StableId 'RemoveObsoleteViewerFile' ($directory + '\' + $obsoleteName)
        [void]$sb.AppendLine("        <RemoveFile Id=`"$removeId`" Name=`"$(Escape-Xml $obsoleteName)`" On=`"install`" />")
    }

    if ($directory -eq "") {
        foreach ($obsoleteFile in $obsoleteRootFiles) {
            $removeFileId = Get-StableId "RemoveObsoleteFile" $obsoleteFile
            [void]$sb.AppendLine("        <RemoveFile Id=`"$removeFileId`" Name=`"$(Escape-Xml $obsoleteFile)`" On=`"install`" />")
        }
        $directoriesWithFiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($includedGroup in $includedGroups) { [void]$directoriesWithFiles.Add([string]$includedGroup.Name) }
        foreach ($viewerDirectory in $viewerDirectories) {
            if (-not $directoriesWithFiles.Contains($viewerDirectory.Relative)) {
                $removeId = Get-StableId 'RemovePublishedDir' $viewerDirectory.Relative
                [void]$sb.AppendLine("        <RemoveFolder Id=`"$removeId`" Directory=`"$($viewerDirectory.Id)`" On=`"uninstall`" />")
            }
        }
    }

    if ($directory -ne "") {
        $removeId = Get-StableId "RemovePublishedDir" $directory
        [void]$sb.AppendLine("        <RemoveFolder Id=`"$removeId`" Directory=`"$($directoryIds[$directory])`" On=`"uninstall`" />")
    }

    [void]$sb.AppendLine("        <RegistryValue Root=`"HKCU`" Key=`"Software\MultiExplorer\RuntimeComponents`" Name=`"$registryName`" Type=`"integer`" Value=`"1`" KeyPath=`"yes`" />")
    [void]$sb.AppendLine('      </Component>')
}

[void]$sb.AppendLine('    </ComponentGroup>')
[void]$sb.AppendLine('  </Fragment>')
[void]$sb.AppendLine('</Wix>')

$outputFull = [IO.Path]::GetFullPath($OutputPath)
$outputDirectory = [IO.Path]::GetDirectoryName($outputFull)
[IO.Directory]::CreateDirectory($outputDirectory) | Out-Null
[IO.File]::WriteAllText($outputFull, $sb.ToString(), [Text.UTF8Encoding]::new($false))
$includedFileCount = @($includedGroups | ForEach-Object { $_.Group }).Count
Write-Host "Generated WiX manifest for $includedFileCount application and viewer files: $outputFull"
