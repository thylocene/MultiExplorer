#Requires -Version 5.1
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet("Install", "Remove")]
    [string]$Action,

    [string]$PackagePath,
    [string]$ExternalLocation
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$packageName = "MultiExplorer.Identity"

function Get-ExistingIdentityPackages {
    # The leading comma prevents PowerShell from unrolling the array across the
    # function's return boundary: callers must always receive an array, even
    # when zero or one package matches. Without it, .Count below fails under
    # Set-StrictMode in Windows PowerShell 5.1 (which the MSI custom action
    # uses), where .Count on a scalar or null is a strict-mode violation.
    return ,@(Get-AppxPackage -Name $packageName -ErrorAction SilentlyContinue)
}

function Remove-ExistingIdentityPackages {
    # Removing a registration must never fail the surrounding operation: the
    # package is an optional Start-menu enhancement, and a stale or broken
    # registration is exactly what this function exists to clear.
    foreach ($package in (Get-ExistingIdentityPackages)) {
        try {
            Remove-AppxPackage -Package $package.PackageFullName -ErrorAction Stop
            Write-Host "Removed the existing registration $($package.PackageFullName)."
        }
        catch {
            Write-Warning (
                "Could not remove the existing registration " +
                "$($package.PackageFullName): $($_.Exception.Message)")
        }
    }

    # Removal is asynchronous in practice; AppX can keep reporting the package
    # for a short while after Remove-AppxPackage returns, which would make the
    # following Add-AppxPackage fail with a transient deployment error.
    $waitedMilliseconds = 0
    while ((Get-ExistingIdentityPackages).Count -gt 0 -and
           $waitedMilliseconds -lt 5000) {
        Start-Sleep -Milliseconds 500
        $waitedMilliseconds += 500
    }

    return ((Get-ExistingIdentityPackages).Count -eq 0)
}

if (-not (Get-Command Get-AppxPackage -ErrorAction SilentlyContinue)) {
    Write-Warning (
        "The AppX PowerShell cmdlets are unavailable on this system. " +
        "MultiExplorer will run without package identity; enhanced Pin to " +
        "Start integration is not available.")
    exit 0
}

if ($Action -eq "Remove") {
    [void](Remove-ExistingIdentityPackages)
    exit 0
}

$minimumIdentityBuild = 19041
$osVersion = [Environment]::OSVersion.Version
if ($osVersion.Major -lt 10 -or
    ($osVersion.Major -eq 10 -and $osVersion.Build -lt $minimumIdentityBuild)) {
    Write-Warning (
        "MultiExplorer's optional package identity requires Windows build " +
        "$minimumIdentityBuild or later. The application will be installed " +
        "without enhanced Pin to Start integration.")
    exit 0
}

if ([string]::IsNullOrWhiteSpace($PackagePath) -or
    -not (Test-Path -LiteralPath $PackagePath -PathType Leaf)) {
    throw "The MultiExplorer identity package was not found: $PackagePath"
}
if ([string]::IsNullOrWhiteSpace($ExternalLocation) -or
    -not (Test-Path -LiteralPath $ExternalLocation -PathType Container)) {
    throw "The MultiExplorer installation directory was not found: $ExternalLocation"
}

$packagePathFull = [IO.Path]::GetFullPath($PackagePath)
$externalLocationFull = [IO.Path]::GetFullPath($ExternalLocation)

# Always re-register from scratch. Add-AppxPackage refuses to reinstall or
# replace a registered package of the same identity version (0x80073CFB), and
# a registration left behind by an earlier install, repair, upgrade or manual
# binary update would otherwise survive this script and keep Windows showing
# the "select Repair" launch error for the Start menu entry. A fresh
# registration also clears the Modified / NeedsRemediation state that AppX
# assigns whenever the files in the external location change after registration.
$registrationRemoved = Remove-ExistingIdentityPackages
if (-not $registrationRemoved) {
    Write-Warning (
        "AppX still reports the previous $packageName registration. " +
        "Registration will be attempted anyway; a newer package version can " +
        "replace a registration that could not be removed.")
}

$maximumAttempts = 3
for ($attempt = 1; $attempt -le $maximumAttempts; $attempt++) {
    try {
        Add-AppxPackage -Path $packagePathFull `
            -ExternalLocation $externalLocationFull `
            -AllowUnsigned `
            -ForceUpdateFromAnyVersion `
            -ErrorAction Stop
        break
    }
    catch {
        if ($attempt -eq $maximumAttempts) {
            throw (
                "Registering the $packageName identity package failed after " +
                "$maximumAttempts attempts: $($_.Exception.Message)")
        }
        Write-Warning (
            "Registration attempt $attempt of $maximumAttempts failed: " +
            "$($_.Exception.Message). Retrying...")
        Start-Sleep -Seconds 2
    }
}

# Confirm that Windows considers the fresh registration healthy. A Modified or
# NeedsRemediation status is what makes Windows show the "select Repair" error
# instead of launching the application from its Start menu entry.
$registered = Get-ExistingIdentityPackages
if ($registered.Count -eq 0) {
    throw (
        "Add-AppxPackage reported success but no $packageName registration " +
        "was found afterwards.")
}
foreach ($package in $registered) {
    if ($package.Status.ToString() -ne "Ok") {
        throw (
            "The $packageName registration is unhealthy after re-registering: " +
            "$($package.Status). Windows may show the application repair " +
            "prompt when the Start menu entry is used.")
    }
}

Write-Host "Registered $packageName ($($registered[0].PackageFullName))."
