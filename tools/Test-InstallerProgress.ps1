#Requires -Version 7.0
<#
.SYNOPSIS
    Exercises the native progress dialog without installing the application.
.DESCRIPTION
    Opens a disposable MSI copy with installed-state detection disabled. Shows only
    ProgressDlg and sends progress messages; no installation actions are executed.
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
Add-Type -AssemblyName System.Windows.Forms
if (-not ('InstallerProgressProbe' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
public static class InstallerProgressProbe {
    private delegate bool WindowCallback(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
    public static string[] VisibleTexts() {
        IntPtr dialog = IntPtr.Zero;
        EnumWindows((window, _) => {
            GetWindowThreadProcessId(window, out uint process);
            var name = new StringBuilder(256);
            GetClassName(window, name, name.Capacity);
            if (process != (uint)Environment.ProcessId || name.ToString() != "MsiDialogCloseClass") return true;
            dialog = window;
            return false;
        }, IntPtr.Zero);
        if (dialog == IntPtr.Zero) throw new InvalidOperationException("The native progress dialog was not created.");
        var texts = new List<string>();
        EnumChildWindows(dialog, (window, _) => {
            if (IsWindowVisible(window)) {
                var text = new StringBuilder(2048);
                GetWindowText(window, text, text.Capacity);
                texts.Add(text.ToString());
            }
            return true;
        }, IntPtr.Zero);
        return texts.ToArray();
    }
}
"@
}

$installerFullPath = (Resolve-Path -LiteralPath $InstallerPath).Path
$results = [Collections.Generic.List[object]]::new()
function Add-Check([string]$Name, [bool]$Passed) {
    $results.Add([pscustomobject]@{ Name = $Name; Passed = $Passed })
}
$database = [WixToolset.Dtf.WindowsInstaller.Database]::new(
    $installerFullPath, [WixToolset.Dtf.WindowsInstaller.DatabaseOpenMode]::ReadOnly)
$messages = @{}
try {
    $rows = $database.ExecuteQuery('SELECT `Action`, `Description`, `Template` FROM `ActionText`')
    for ($index = 0; $index -lt $rows.Count; $index += 3) {
        $messages[$rows[$index]] = @($rows[$index + 1], $rows[$index + 2])
    }
    Add-Check 'Phase text is not hidden by file-data events' ($database.ExecuteQuery(
        'SELECT `Control_` FROM `EventMapping` WHERE `Dialog_`=''ProgressDlg'' AND `Event`=''ActionData'' AND `Control_`=''ActionText''').Count -eq 0)
    Add-Check 'File details do not also subscribe to phase changes' ($database.ExecuteQuery(
        'SELECT `Control_` FROM `EventMapping` WHERE `Dialog_`=''ProgressDlg'' AND `Event`=''ActionText'' AND `Control_`=''FileActivity''').Count -eq 0)
    Add-Check 'No time-remaining message is displayed' ($database.ExecuteQuery(
        'SELECT `Control` FROM `Control` WHERE `Dialog_`=''ProgressDlg'' AND `Control`=''TimeRemaining''').Count -eq 0)
    Add-Check 'No time-estimate events remain' ($database.ExecuteQuery(
        'SELECT `Control_` FROM `EventMapping` WHERE `Dialog_`=''ProgressDlg'' AND (`Event`=''TimeRemaining'' OR `Event`=''ScriptInProgress'')').Count -eq 0)
    Add-Check 'Progress bar still receives native progress' ($database.ExecuteQuery(
        'SELECT `Control_` FROM `EventMapping` WHERE `Dialog_`=''ProgressDlg'' AND `Control_`=''ProgressBar'' AND `Event`=''SetProgress'' AND `Attribute`=''Progress''').Count -eq 1)
}
finally { $database.Dispose() }

$ownerWindow = [IntPtr]::Zero
$previousUi = [WixToolset.Dtf.WindowsInstaller.Installer]::SetInternalUI(
    [WixToolset.Dtf.WindowsInstaller.InstallUIOptions]::Full, [ref]$ownerWindow)
try {
    $session = [WixToolset.Dtf.WindowsInstaller.Installer]::OpenPackage($installerFullPath, $true)
    try {
        $session.DoAction('ProgressDlg')
        foreach ($action in @('InstallFiles', 'ClearLegacyIdentityPackage', 'RemoveExistingProducts', 'InstallFinalize', 'Wix4CheckRebootRequired_X86')) {
            if (-not $messages.ContainsKey($action)) { throw "No progress message for $action." }
            $record = [WixToolset.Dtf.WindowsInstaller.Record]::new(3)
            try {
                $record.SetString(1, $action)
                $record.SetString(2, $messages[$action][0])
                $record.SetString(3, $messages[$action][1])
                $session.Message([WixToolset.Dtf.WindowsInstaller.InstallMessage]::ActionStart, $record) | Out-Null
            }
            finally { $record.Dispose() }
            if ($action -eq 'InstallFiles') {
                $record = [WixToolset.Dtf.WindowsInstaller.Record]::new(9)
                try {
                    $record.SetString(1, 'MultiExplorer.dll')
                    $record.SetString(9, (Split-Path -Parent $installerFullPath))
                    $session.Message([WixToolset.Dtf.WindowsInstaller.InstallMessage]::ActionData, $record) | Out-Null
                }
                finally { $record.Dispose() }
            }
            [Windows.Forms.Application]::DoEvents()
            $visibleTexts = [InstallerProgressProbe]::VisibleTexts()
            Add-Check "$action phase is visible" ($visibleTexts -contains $messages[$action][0])
            $fileDetails = @($visibleTexts | Where-Object { $_ -like '*MultiExplorer.dll*' })
            if ($action -eq 'InstallFiles') {
                Add-Check 'Current filename and folder are visible together' (
                    $fileDetails.Count -eq 1 -and $fileDetails[0].Contains((Split-Path -Parent $installerFullPath)))
            }
            else { Add-Check "$action clears stale file details" ($fileDetails.Count -eq 0) }
        }
    }
    finally { $session.Dispose() }
}
finally { [WixToolset.Dtf.WindowsInstaller.Installer]::SetInternalUI($previousUi, [ref]$ownerWindow) | Out-Null }

$results | ConvertTo-Json | Set-Content -LiteralPath $ReportPath -Encoding utf8
$results | Format-Table -Property Name, Passed -AutoSize
$failed = @($results | Where-Object { -not $_.Passed })
if ($failed.Count -gt 0) { throw "$($failed.Count) of $($results.Count) progress checks failed." }
Write-Output "All $($results.Count) installer progress checks passed."
