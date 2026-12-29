#Requires -Version 7.0
<#
.SYNOPSIS
    Checks completion-page launch behavior without installing the application.
.DESCRIPTION
    Accepts an MSI or a linked WiX intermediate. Conditions are evaluated by
    Windows Installer in a session that ignores the machine's installed state.
    No installer actions are executed. A linked intermediate also requires an
    existing MSI supplied as ConditionSessionMsiPath to create that session.
#>
param(
    [Parameter(Mandatory = $true)][string]$InstallerPath,
    [string]$ConditionSessionMsiPath,
    [Parameter(Mandatory = $true)][string]$ReportPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
[xml]$project = Get-Content -LiteralPath (Join-Path $repositoryRoot 'MultiExplorer.Installer\MultiExplorer.Installer.wixproj')
$sdkVersion = $project.Project.Sdk.Split('/')[-1]
$nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
Add-Type -Path (Join-Path $nugetRoot "wixtoolset.sdk\$sdkVersion\tools\net6.0\WixToolset.Dtf.WindowsInstaller.dll")

function Select-SingleItem($Items, [string]$Description) {
    $matches = @($Items)
    if ($matches.Count -ne 1) { throw "Expected one $Description, found $($matches.Count)." }
    return $matches[0]
}

$installerFullPath = (Resolve-Path -LiteralPath $InstallerPath).Path
$visibilityRules = @()
$controlNext = @{}
if ([IO.Path]::GetExtension($installerFullPath) -eq '.msi') {
    $ConditionSessionMsiPath = $installerFullPath
    $database = [WixToolset.Dtf.WindowsInstaller.Database]::new(
        $installerFullPath, [WixToolset.Dtf.WindowsInstaller.DatabaseOpenMode]::ReadOnly)
    try {
        $dialog = Select-SingleItem ($database.ExecuteQuery('SELECT `Action` FROM `InstallUISequence` WHERE `Sequence` = -1')) 'success dialog'
        $dialogSql = $dialog.Replace("'", "''")
        $firstControl = Select-SingleItem ($database.ExecuteQuery("SELECT ``Control_First`` FROM ``Dialog`` WHERE ``Dialog`` = '$dialogSql'")) 'first completion-page control'
        $controlRows = $database.ExecuteQuery("SELECT ``Control``, ``Control_Next`` FROM ``Control`` WHERE ``Dialog_`` = '$dialogSql'")
        for ($index = 0; $index -lt $controlRows.Count; $index += 2) {
            $controlNext[$controlRows[$index]] = $controlRows[$index + 1]
        }
        $visibilityRows = $database.ExecuteQuery("SELECT ``Action``, ``Condition`` FROM ``ControlCondition`` WHERE ``Dialog_`` = '$dialogSql' AND ``Control_`` = 'OptionalCheckBox'")
        for ($index = 0; $index -lt $visibilityRows.Count; $index += 2) {
            if ($visibilityRows[$index] -in @('Show', 'Hide')) {
                $visibilityRules += [pscustomobject]@{
                    Action = $visibilityRows[$index]; Condition = $visibilityRows[$index + 1]
                }
            }
        }
        $attributes = Select-SingleItem ($database.ExecuteQuery("SELECT ``Attributes`` FROM ``Control`` WHERE ``Dialog_`` = '$dialogSql' AND ``Control`` = 'OptionalCheckBox'")) 'checkbox attributes'
        $initiallyVisible = ($attributes -band 1) -ne 0
        $launch = $database.ExecuteQuery("SELECT ``Condition``, ``Ordering`` FROM ``ControlEvent`` WHERE ``Dialog_`` = '$dialogSql' AND ``Control_`` = 'Finish' AND ``Event`` = 'DoAction' AND ``Argument`` = 'Wix4ShellExec_X86'")
        if ($launch.Count -ne 2) { throw 'Expected one Finish launch action.' }
        $launchCondition = $launch[0]
        $launchOrder = $launch[1]
        $endOrder = Select-SingleItem ($database.ExecuteQuery("SELECT ``Ordering`` FROM ``ControlEvent`` WHERE ``Dialog_`` = '$dialogSql' AND ``Control_`` = 'Finish' AND ``Event`` = 'EndDialog'")) 'Finish exit event'
        $checkedByDefault = (Select-SingleItem ($database.ExecuteQuery("SELECT ``Value`` FROM ``Property`` WHERE ``Property`` = 'WIXUI_EXITDIALOGOPTIONALCHECKBOX'")) 'checkbox default') -eq '1'
        $successOnly = @($database.ExecuteQuery("SELECT ``Sequence`` FROM ``InstallUISequence`` WHERE ``Action`` = '$dialogSql'") | Where-Object { $_ -ne -1 }).Count -eq 0
        $failureLaunches = $database.ExecuteQuery("SELECT ``Dialog_`` FROM ``ControlEvent`` WHERE ``Event`` = 'DoAction' AND ``Argument`` = 'Wix4ShellExec_X86' AND ``Dialog_`` <> '$dialogSql'").Count
    }
    finally { $database.Dispose() }
}
elseif ([IO.Path]::GetExtension($installerFullPath) -eq '.wixipl') {
    if ([string]::IsNullOrWhiteSpace($ConditionSessionMsiPath)) { throw 'A linked intermediate requires ConditionSessionMsiPath.' }
    $archive = [IO.Compression.ZipFile]::OpenRead($installerFullPath)
    try {
        $reader = [IO.StreamReader]::new($archive.GetEntry('wix-ir.json').Open())
        try { $document = $reader.ReadToEnd() | ConvertFrom-Json }
        finally { $reader.Dispose() }
    }
    finally { $archive.Dispose() }
    $symbols = @($document.sections | ForEach-Object { $_.symbols })
    $success = Select-SingleItem ($symbols | Where-Object { $_.type -eq 'WixAction' -and $_.fields[0].data -eq 3 -and $null -ne $_.fields[3] -and $_.fields[3].data -eq -1 }) 'success dialog'
    $dialog = $success.fields[1].data
    $dialogSymbol = Select-SingleItem ($symbols | Where-Object { $_.type -eq 'Dialog' -and $_.id.id -eq $dialog }) 'completion dialog definition'
    $firstControl = $dialogSymbol.fields[16].data
    foreach ($control in ($symbols | Where-Object { $_.type -eq 'Control' -and $_.fields[0].data -eq $dialog })) {
        $controlNext[$control.fields[1].data] = if ($null -ne $control.fields[18]) { $control.fields[18].data } else { '' }
    }
    $visibilityRules = @($symbols | Where-Object {
        $_.type -eq 'ControlCondition' -and $_.fields[0].data -eq $dialog -and
        $_.fields[1].data -eq 'OptionalCheckBox' -and $_.fields[2].data -in @('Show', 'Hide')
    } | ForEach-Object {
        [pscustomobject]@{ Action = $_.fields[2].data; Condition = $_.fields[3].data }
    })
    $checkbox = Select-SingleItem ($symbols | Where-Object { $_.type -eq 'Control' -and $_.fields[0].data -eq $dialog -and $_.fields[1].data -eq 'OptionalCheckBox' }) 'launch checkbox'
    $initiallyVisible = $checkbox.fields[15].data
    $launch = Select-SingleItem ($symbols | Where-Object { $_.type -eq 'ControlEvent' -and $_.fields[0].data -eq $dialog -and $_.fields[1].data -eq 'Finish' -and $_.fields[2].data -eq 'DoAction' -and $_.fields[3].data -eq 'Wix4ShellExec_X86' }) 'Finish launch action'
    $launchCondition = $launch.fields[4].data
    $launchOrder = $launch.fields[5].data
    $end = Select-SingleItem ($symbols | Where-Object { $_.type -eq 'ControlEvent' -and $_.fields[0].data -eq $dialog -and $_.fields[1].data -eq 'Finish' -and $_.fields[2].data -eq 'EndDialog' }) 'Finish exit event'
    $endOrder = $end.fields[5].data
    $default = Select-SingleItem ($symbols | Where-Object { $_.type -eq 'Property' -and $_.id.id -eq 'WIXUI_EXITDIALOGOPTIONALCHECKBOX' }) 'checkbox default'
    $checkedByDefault = $default.fields[0].data -eq '1'
    $successOnly = @($symbols | Where-Object { $_.type -eq 'WixAction' -and $_.fields[1].data -eq $dialog -and ($null -eq $_.fields[3] -or $_.fields[3].data -ne -1) }).Count -eq 0
    $failureLaunches = @($symbols | Where-Object { $_.type -eq 'ControlEvent' -and $_.fields[2].data -eq 'DoAction' -and $_.fields[3].data -eq 'Wix4ShellExec_X86' -and $_.fields[0].data -ne $dialog }).Count
}
else { throw 'InstallerPath must be an MSI or a linked .wixipl file.' }

$cases = @(
    @{ Name = 'Fresh install'; Properties = @{}; Visible = $true; Launch = $true },
    @{ Name = 'Fresh install after closing app'; Properties = @{ MULTIEXPLORER_CLOSE_REQUESTED = '1'; MULTIEXPLORER_RUNNING = '1' }; Visible = $true; Launch = $true },
    @{ Name = 'Upgrade'; Properties = @{ WIX_UPGRADE_DETECTED = '{test}' }; Visible = $true; Launch = $true },
    @{ Name = 'Upgrade after closing app'; Properties = @{ WIX_UPGRADE_DETECTED = '{test}'; MULTIEXPLORER_CLOSE_REQUESTED = '1'; MULTIEXPLORER_EXECUTE_PHASE = '1' }; Visible = $true; Launch = $true },
    @{ Name = 'Same-version replacement'; Properties = @{ SAME_VERSION_DETECTED = '{test}'; MULTIEXPLORER_CLOSE_REQUESTED = '1' }; Visible = $true; Launch = $true },
    @{ Name = 'Downgrade'; Properties = @{ NEWER_VERSION_DETECTED = '{test}' }; Visible = $true; Launch = $true },
    @{ Name = 'Repair'; Properties = @{ Installed = '1'; REINSTALL = 'ALL' }; Visible = $true; Launch = $true },
    @{ Name = 'Repair after closing app'; Properties = @{ Installed = '1'; REINSTALL = 'ALL'; MULTIEXPLORER_CLOSE_REQUESTED = '1'; MULTIEXPLORER_RUNNING = '1'; MULTIEXPLORER_EXECUTE_PHASE = '1' }; Visible = $true; Launch = $true },
    @{ Name = 'Fresh install unchecked'; Properties = @{ WIXUI_EXITDIALOGOPTIONALCHECKBOX = '' }; Visible = $true; Launch = $false },
    @{ Name = 'Repair after closing app unchecked'; Properties = @{ Installed = '1'; MULTIEXPLORER_CLOSE_REQUESTED = '1'; WIXUI_EXITDIALOGOPTIONALCHECKBOX = '' }; Visible = $true; Launch = $false },
    @{ Name = 'Uninstall'; Properties = @{ Installed = '1'; REMOVE = 'ALL' }; Visible = $false; Launch = $false },
    @{ Name = 'Uninstall lowercase'; Properties = @{ Installed = '1'; REMOVE = 'all' }; Visible = $false; Launch = $false },
    @{ Name = 'Uninstall after closing app'; Properties = @{ Installed = '1'; REMOVE = 'All'; MULTIEXPLORER_CLOSE_REQUESTED = '1'; MULTIEXPLORER_RUNNING = '1' }; Visible = $false; Launch = $false }
)
$properties = @($cases.Properties.Keys | Sort-Object -Unique)
$results = [Collections.Generic.List[object]]::new()
$ownerWindow = [IntPtr]::Zero
$previousUi = [WixToolset.Dtf.WindowsInstaller.Installer]::SetInternalUI(
    [WixToolset.Dtf.WindowsInstaller.InstallUIOptions]::Silent, [ref]$ownerWindow)
try {
    $session = [WixToolset.Dtf.WindowsInstaller.Installer]::OpenPackage(
        (Resolve-Path -LiteralPath $ConditionSessionMsiPath).Path, $true)
    try {
        foreach ($case in $cases) {
            foreach ($property in $properties) { $session[$property] = '' }
            $session['WIXUI_EXITDIALOGOPTIONALCHECKBOXTEXT'] = 'Launch MultiExplorer'
            $session['WIXUI_EXITDIALOGOPTIONALCHECKBOX'] = '1'
            foreach ($property in $case.Properties.Keys) { $session[$property] = $case.Properties[$property] }
            $visible = $initiallyVisible
            foreach ($rule in $visibilityRules) {
                if ($session.EvaluateCondition($rule.Condition)) {
                    $visible = $rule.Action -eq 'Show'
                }
            }
            $willLaunch = $session.EvaluateCondition($launchCondition)
            $results.Add([pscustomobject]@{
                Name = $case.Name; Visible = $visible; Launch = $willLaunch
                Passed = $visible -eq $case.Visible -and $willLaunch -eq $case.Launch
            })
        }
    }
    finally { $session.Dispose() }
}
finally { [WixToolset.Dtf.WindowsInstaller.Installer]::SetInternalUI($previousUi, [ref]$ownerWindow) | Out-Null }
$results.Add([pscustomobject]@{ Name = 'Checked by default'; Passed = $checkedByDefault })
$results.Add([pscustomobject]@{ Name = 'Launch checkbox visible when dialog is created'; Passed = $initiallyVisible })
$controlChain = [Collections.Generic.List[string]]::new()
$nextControl = $firstControl
while (-not [string]::IsNullOrEmpty($nextControl) -and -not $controlChain.Contains($nextControl)) {
    $controlChain.Add($nextControl)
    $nextControl = $controlNext[$nextControl]
}
$bitmapIndex = $controlChain.IndexOf('Bitmap')
$checkboxIndex = $controlChain.IndexOf('OptionalCheckBox')
$results.Add([pscustomobject]@{
    Name = 'Background is created before the launch checkbox'
    Passed = $bitmapIndex -ge 0 -and $checkboxIndex -gt $bitmapIndex
})
$results.Add([pscustomobject]@{ Name = 'Launch before closing Finish dialog'; Passed = $launchOrder -lt $endOrder })
$results.Add([pscustomobject]@{ Name = 'Success dialog only'; Passed = $successOnly })
$results.Add([pscustomobject]@{ Name = 'No launch on other dialogs'; Passed = $failureLaunches -eq 0 })
$results | ConvertTo-Json | Set-Content -LiteralPath $ReportPath -Encoding utf8
$failed = @($results | Where-Object { -not $_.Passed })
$results | Format-Table -Property Name, Passed -AutoSize
if ($failed.Count -gt 0) { throw "$($failed.Count) of $($results.Count) installer launch checks failed." }
Write-Output "All $($results.Count) installer launch checks passed."
