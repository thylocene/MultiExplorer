#Requires -Version 7.0
<#
.SYNOPSIS
    Checks real installed identities and same-version Repair detection.
.DESCRIPTION
    Reads registered products and runs only FindRelatedProducts in a test session.
    Does not install, repair, remove, or change any registered product.
#>
param(
    [Parameter(Mandatory = $true)][string]$InstallerPath,
    [Parameter(Mandatory = $true)][string]$ReportPath
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
[xml]$project = Get-Content -LiteralPath (Join-Path $repositoryRoot 'MultiExplorer.Installer\MultiExplorer.Installer.wixproj')
$sdkVersion = $project.Project.Sdk.Split('/')[-1]
$nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
Add-Type -Path (Join-Path $nugetRoot "wixtoolset.sdk\$sdkVersion\tools\net6.0\WixToolset.Dtf.WindowsInstaller.dll")
$installerFullPath = (Resolve-Path -LiteralPath $InstallerPath).Path
$database = [WixToolset.Dtf.WindowsInstaller.Database]::new(
    $installerFullPath, [WixToolset.Dtf.WindowsInstaller.DatabaseOpenMode]::ReadOnly)
try {
    $productCode = $database.ExecuteQuery('SELECT `Value` FROM `Property` WHERE `Property`=''ProductCode''')[0]
    $version = $database.ExecuteQuery('SELECT `Value` FROM `Property` WHERE `Property`=''ProductVersion''')[0]
    $upgradeCode = $database.ExecuteQuery('SELECT `Value` FROM `Property` WHERE `Property`=''UpgradeCode''')[0]
    $repairConditions = $database.ExecuteQuery('SELECT `Condition` FROM `ControlCondition` WHERE `Dialog_`=''ExistingVersionDlg'' AND `Control_`=''Repair'' AND `Action`=''Show''')
    $repairEvents = $database.ExecuteQuery('SELECT `Condition` FROM `ControlEvent` WHERE `Dialog_`=''ExistingVersionDlg'' AND `Control_`=''Repair'' AND `Event`=''EndDialog'' AND `Argument`=''Return''')
}
finally { $database.Dispose() }
$summary = [WixToolset.Dtf.WindowsInstaller.SummaryInfo]::new($installerFullPath, $false)
try { $packageCode = $summary.RevisionNumber }
finally { $summary.Dispose() }
$results = [Collections.Generic.List[object]]::new()
$sameVersionProducts = @([WixToolset.Dtf.WindowsInstaller.ProductInstallation]::GetRelatedProducts($upgradeCode) |
    Where-Object { $_.ProductVersion -eq [version]$version })
$safeIdentity = $true
foreach ($installed in $sameVersionProducts) {
    $compatible = $installed.ProductCode -ne $productCode -or $installed['PackageCode'] -eq $packageCode
    $safeIdentity = $safeIdentity -and $compatible
    $results.Add([pscustomobject]@{
        Name = 'No installed-product/new-package identity collision'
        InstalledProduct = $installed.ProductCode
        Passed = $compatible
    })
}
$results.Add([pscustomobject]@{
    Name = 'Package has a valid identity'
    Passed = -not [string]::IsNullOrEmpty($packageCode) -and [guid]::Parse($packageCode) -ne [guid]::Empty
})
if ($safeIdentity) {
    $ownerWindow = [IntPtr]::Zero
    $previousUi = [WixToolset.Dtf.WindowsInstaller.Installer]::SetInternalUI(
        [WixToolset.Dtf.WindowsInstaller.InstallUIOptions]::Silent, [ref]$ownerWindow)
    try {
        $session = [WixToolset.Dtf.WindowsInstaller.Installer]::OpenPackage($installerFullPath, $false)
        try {
            $session.DoAction('FindRelatedProducts')
            foreach ($installed in $sameVersionProducts) {
                $exactRerun = $installed.ProductCode -eq $productCode
                $detected = $exactRerun -or ($session['SAME_VERSION_DETECTED'] -split ';') -contains $installed.ProductCode
                $canRepair = if ($exactRerun) {
                    $session.EvaluateCondition('Installed AND NOT PATCH')
                } else {
                    $repairConditions.Count -eq 1 -and $repairEvents.Count -eq 1 -and
                    $session.EvaluateCondition($repairConditions[0]) -and $session.EvaluateCondition($repairEvents[0])
                }
                $results.Add([pscustomobject]@{
                    Name = 'Native installed-product detection reaches Repair'
                    InstalledProduct = $installed.ProductCode
                    Passed = $detected -and $canRepair
                })
            }
        }
        finally { $session.Dispose() }
    }
    finally { [WixToolset.Dtf.WindowsInstaller.Installer]::SetInternalUI($previousUi, [ref]$ownerWindow) | Out-Null }
}
$results | ConvertTo-Json | Set-Content -LiteralPath $ReportPath -Encoding utf8
$results | Format-Table -Property Name, Passed -AutoSize
if (@($results | Where-Object { -not $_.Passed }).Count -gt 0) { throw 'The package cannot preserve same-version Repair.' }
Write-Output "Repair checks passed against $($sameVersionProducts.Count) installed same-version product(s)."
