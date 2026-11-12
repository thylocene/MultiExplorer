#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Prepares or saves one named Windows sign-in trace for MultiExplorer.
.DESCRIPTION
    Start arms a boot recording but never restarts Windows. After the next
    restart, let MultiExplorer reach its tray icon, then run Stop promptly.
    Stop saves the ETL and removes this recording's boot registration. Cancel
    removes this recording without saving it. Other WPR sessions are untouched.
    No security policy or persistent Windows event-log setting is changed.
.EXAMPLE
    powershell.exe -NoProfile -File .\tools\Capture-StartupTrace.ps1 -Action Status
.EXAMPLE
    powershell.exe -NoProfile -File .\tools\Capture-StartupTrace.ps1 -Action Start
.EXAMPLE
    powershell.exe -NoProfile -File .\tools\Capture-StartupTrace.ps1 -Action Stop
#>
param(
    [ValidateSet('Status', 'Start', 'Stop', 'Cancel')]
    [string]$Action = 'Status'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$instanceName = 'MultiExplorerSignIn'
$projectRoot = Split-Path -Parent $PSScriptRoot
$traceRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot 'tmp\ColdStartup\BootTrace'))
$statePath = Join-Path $traceRoot 'capture-state.json'
$profilePath = Join-Path $PSScriptRoot 'StartupCryptography.wprp'
$recorderPath = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\Windows Performance Toolkit\wpr.exe'
$loggerToolPath = Join-Path (Split-Path -Parent $recorderPath) 'xperf.exe'
$ownedCollectorPrefix = "WPR_initiated_${instanceName}_"
$autologgerRoot = 'Registry::HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\WMI\Autologger'
$wprStateRoot = 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows Performance Toolkit\v5\WPR'

if (-not (Test-Path -LiteralPath $recorderPath -PathType Leaf)) {
    throw "The Windows Performance Toolkit recorder was not found: $recorderPath"
}

function Invoke-Recorder([string[]]$RecorderArguments) {
    # Native diagnostic text on stderr is not itself a failed operation.
    $previousPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $recorderOutput = @(& $recorderPath @RecorderArguments 2>&1 |
            ForEach-Object { $_.ToString() })
        $recorderExitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousPreference
    }
    [pscustomobject]@{
        ExitCode = $recorderExitCode
        Output = $recorderOutput -join [Environment]::NewLine
    }
}

function Get-EnabledWprBootCollectors {
    Get-ChildItem -LiteralPath $autologgerRoot | Where-Object {
        $_.PSChildName -like 'WPR*'
    } | ForEach-Object {
        $collector = Get-ItemProperty -LiteralPath $_.PSPath
        if ($null -ne $collector.PSObject.Properties['Start'] -and $collector.Start -ne 0) {
            [pscustomobject]@{ Name = $_.PSChildName; Start = $collector.Start }
        }
    }
}

function Get-ActiveWprCollectors {
    if (-not (Test-Path -LiteralPath $loggerToolPath -PathType Leaf)) {
        throw "Cannot verify active ETW collectors; xperf was not found: $loggerToolPath"
    }
    $previousPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $loggerOutput = @(& $loggerToolPath -loggers 2>&1 |
            ForEach-Object { $_.ToString() })
        $loggerExitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousPreference
    }
    if ($loggerExitCode -ne 0) {
        throw "Cannot verify active ETW collectors (xperf exit $loggerExitCode)."
    }
    $loggerNames = @($loggerOutput | ForEach-Object {
        if ($_ -match '^Logger Name\s*:\s*(.+?)\s*$') { $Matches[1] }
    })
    if ($loggerNames.Count -eq 0) {
        throw 'The active ETW collector listing was not recognized; recording state is uncertain.'
    }
    $loggerNames | Where-Object {
        $_.StartsWith('WPR_initiated_', [StringComparison]::OrdinalIgnoreCase)
    }
}

function Get-WprInstanceNames {
    'WprApp'
    $instanceName
    if (Test-Path -LiteralPath $wprStateRoot) {
        Get-ChildItem -LiteralPath $wprStateRoot | Select-Object -ExpandProperty PSChildName
    }
}

function Assert-NoOtherRecording {
    $bootCollectors = @(Get-EnabledWprBootCollectors)
    if ($bootCollectors.Count -gt 0) {
        throw "A WPR boot recording is already configured; nothing was changed: $($bootCollectors.Name -join ', ')"
    }
    $activeCollectors = @(Get-ActiveWprCollectors)
    if ($activeCollectors.Count -gt 0) {
        throw "WPR ETW collectors are still active; nothing was changed: $($activeCollectors -join ', ')"
    }
    foreach ($existingInstance in @(Get-WprInstanceNames | Sort-Object -Unique)) {
        $status = Invoke-Recorder @('-status', 'profiles', '-instancename', $existingInstance)
        # This installed English recorder uses this message for an idle instance.
        # An unexpected response is treated conservatively rather than overwritten.
        if ($status.ExitCode -ne 0 -or $status.Output -notmatch 'WPR is not recording') {
            throw "WPR instance '$existingInstance' is active or its status is uncertain; nothing was changed.`n$($status.Output)"
        }
    }
}

if ($Action -eq 'Status') {
    $status = Invoke-Recorder @('-status', 'profiles', 'collectors', '-details',
        '-instancename', $instanceName)
    Write-Output $status.Output
    $bootCollectors = @(Get-EnabledWprBootCollectors)
    if ($bootCollectors.Count -gt 0) { $bootCollectors | Format-Table -AutoSize }
    else { Write-Output 'No enabled WPR boot collectors were found.' }
    $activeCollectors = @(Get-ActiveWprCollectors | Where-Object {
        $_.StartsWith($ownedCollectorPrefix, [StringComparison]::OrdinalIgnoreCase)
    })
    if ($activeCollectors.Count -gt 0) {
        Write-Output "Active ETW collectors for '$instanceName':"
        $activeCollectors | Write-Output
    }
    else { Write-Output "No active ETW collectors for '$instanceName' were found." }
    if (Test-Path -LiteralPath $statePath -PathType Leaf) {
        Write-Output 'Owned recording state:'
        Get-Content -LiteralPath $statePath
    }
    else { Write-Output 'This script has no owned recording.' }
    if ($status.ExitCode -ne 0) { throw "WPR status failed (exit $($status.ExitCode))." }
    return
}

if ($Action -eq 'Start') {
    if (Test-Path -LiteralPath $statePath) {
        throw "A recording state file already exists. Use Status, then Stop or Cancel: $statePath"
    }
    if (-not (Test-Path -LiteralPath $profilePath -PathType Leaf)) {
        throw "Missing recording profile: $profilePath"
    }
    Assert-NoOtherRecording
    $captureDirectory = Join-Path $traceRoot ([DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ'))
    [IO.Directory]::CreateDirectory($captureDirectory) | Out-Null
    $state = [ordered]@{
        InstanceName = $instanceName
        RecorderPath = $recorderPath
        CreatedUtc = [DateTime]::UtcNow.ToString('O')
        TracePath = Join-Path $captureDirectory 'MultiExplorer-sign-in.etl'
        TemporaryPath = $captureDirectory
    }
    # Write ownership before arming, so a partial start can still be cancelled
    # through the same named recorder instance. Do not delete unrelated state.
    $state | ConvertTo-Json | Set-Content -LiteralPath $statePath -Encoding UTF8
    $result = Invoke-Recorder @('-addboot', 'CPU.Light', '-addboot',
        "$profilePath!StartupCryptography", '-filemode', '-recordtempto',
        $captureDirectory, '-instancename', $instanceName)
    $result.Output | Set-Content -LiteralPath (Join-Path $captureDirectory 'start.txt') -Encoding UTF8
    Write-Output $result.Output
    if ($result.ExitCode -ne 0) {
        throw "Arming failed (exit $($result.ExitCode)). Use Status; Cancel targets only '$instanceName'."
    }
    Write-Output 'Boot recording armed. Restart Windows when ready; this script does not restart it.'
    Write-Output 'After sign-in, let MultiExplorer reach its tray icon, then run this script with -Action Stop promptly.'
    Write-Output 'Trace destination:'
    Write-Output $state.TracePath
    return
}

if (-not (Test-Path -LiteralPath $statePath -PathType Leaf)) {
    throw "No owned recording state was found. No WPR session was changed: $statePath"
}
$state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
if ($state.InstanceName -ne $instanceName -or $state.RecorderPath -ne $recorderPath) {
    throw 'Recording ownership does not match this script. No WPR session was changed.'
}
if ($Action -eq 'Stop') {
    if (Test-Path -LiteralPath $state.TracePath) {
        throw "The trace already exists; it will not be overwritten: $($state.TracePath)"
    }
    $result = Invoke-Recorder @('-stopboot', $state.TracePath,
        'MultiExplorer Windows sign-in startup', '-skipPdbGen',
        '-instancename', $instanceName)
}
else {
    $result = Invoke-Recorder @('-cancelboot', '-instancename', $instanceName)
}
$result.Output | Set-Content -LiteralPath (Join-Path $state.TemporaryPath "$Action.txt") -Encoding UTF8
Write-Output $result.Output
if ($result.ExitCode -ne 0) {
    throw "$Action failed (exit $($result.ExitCode)); ownership state was retained. No other recorder instance was targeted."
}
if ($Action -eq 'Stop') {
    # WPR can return exit 0 after declining its interactive save prompt. Its
    # exit code alone therefore cannot establish that a trace was saved.
    if ($result.Output -match 'stop operation was cancel(?:l)?ed' -or
        -not (Test-Path -LiteralPath $state.TracePath -PathType Leaf)) {
        throw "WPR did not save the requested trace. Ownership state and raw recording files were retained for recovery: $($state.TemporaryPath)"
    }
    if ((Get-Item -LiteralPath $state.TracePath).Length -eq 0) {
        throw "WPR created an empty trace. Ownership state and raw recording files were retained for recovery: $($state.TemporaryPath)"
    }
}
$remainingCollectors = @(Get-EnabledWprBootCollectors | Where-Object {
    $_.Name -like "*$instanceName*"
})
if ($remainingCollectors.Count -gt 0) {
    throw "The named boot registration remains. Ownership state was retained; use -Action Cancel."
}
$activeCollectors = @(Get-ActiveWprCollectors | Where-Object {
    $_.StartsWith($ownedCollectorPrefix, [StringComparison]::OrdinalIgnoreCase)
})
if ($activeCollectors.Count -gt 0) {
    throw "ETW collectors are still recording. Ownership state was retained: $($activeCollectors -join ', ')"
}
$status = Invoke-Recorder @('-status', 'profiles', '-instancename', $instanceName)
if ($status.ExitCode -ne 0 -or $status.Output -notmatch 'WPR is not recording') {
    throw "The named recorder has not confirmed that it stopped. Ownership state was retained.`n$($status.Output)"
}
Copy-Item -LiteralPath $statePath -Destination (Join-Path $state.TemporaryPath 'capture-state.json')
Remove-Item -LiteralPath $statePath
Write-Output "The '$instanceName' boot recording is no longer registered."
if ($Action -eq 'Stop') {
    Write-Output 'Saved trace:'
    Write-Output $state.TracePath
}
