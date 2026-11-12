#Requires -Version 5.1
param(
    [Parameter(Mandatory = $true)]
    [string]$MsiPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$resolvedMsiPath = [IO.Path]::GetFullPath($MsiPath)
if (-not (Test-Path -LiteralPath $resolvedMsiPath -PathType Leaf)) {
    throw "MSI to patch was not found: $resolvedMsiPath"
}

$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $installer.GetType().InvokeMember(
    "OpenDatabase",
    "InvokeMethod",
    $null,
    $installer,
    @($resolvedMsiPath, 1))

function Invoke-MsiQuery {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Query
    )

    $view = $database.GetType().InvokeMember(
        "OpenView",
        "InvokeMethod",
        $null,
        $database,
        @($Query))
    $null = $view.GetType().InvokeMember(
        "Execute",
        "InvokeMethod",
        $null,
        $view,
        $null)
}

function Test-MsiRow {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Query
    )

    $view = $database.GetType().InvokeMember(
        "OpenView",
        "InvokeMethod",
        $null,
        $database,
        @($Query))
    $null = $view.GetType().InvokeMember(
        "Execute",
        "InvokeMethod",
        $null,
        $view,
        $null)
    $record = $view.GetType().InvokeMember(
        "Fetch",
        "InvokeMethod",
        $null,
        $view,
        $null)
    return $null -ne $record
}

function Invoke-MsiParameterizedQuery {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Query,

        [Parameter(Mandatory = $true)]
        [object[]]$Fields,

        [int[]]$IntegerFields = @()
    )

    $view = $database.GetType().InvokeMember(
        "OpenView",
        "InvokeMethod",
        $null,
        $database,
        @($Query))
    $record = $installer.GetType().InvokeMember(
        "CreateRecord",
        "InvokeMethod",
        $null,
        $installer,
        $Fields.Count)

    for ($index = 1; $index -le $Fields.Count; $index++) {
        if ($IntegerFields -contains $index) {
            $null = $record.GetType().InvokeMember(
                "IntegerData",
                "SetProperty",
                $null,
                $record,
                @($index, [int]$Fields[$index - 1]))
        }
        else {
            $null = $record.GetType().InvokeMember(
                "StringData",
                "SetProperty",
                $null,
                $record,
                @($index, [string]$Fields[$index - 1]))
        }
    }

    $null = $view.GetType().InvokeMember(
        "Execute",
        "InvokeMethod",
        $null,
        $view,
        @($record))
}

# The stock modeless progress page has unused space below its progress bar.
# MSI dialog units follow the dialog font and DPI; these text controls do not
# change the existing button-navigation cycle or progress-bar subscription.
if (-not (Test-MsiRow -Query "SELECT ``Dialog`` FROM ``Dialog`` WHERE ``Dialog`` = 'ProgressDlg'")) {
    throw 'The linked MSI does not contain ProgressDlg.'
}
foreach ($control in @('FileActivityLabel', 'FileActivity')) {
    Invoke-MsiQuery -Query "DELETE FROM ``EventMapping`` WHERE ``Dialog_`` = 'ProgressDlg' AND ``Control_`` = '$control'"
    Invoke-MsiQuery -Query "DELETE FROM ``Control`` WHERE ``Dialog_`` = 'ProgressDlg' AND ``Control`` = '$control'"
}
Invoke-MsiParameterizedQuery `
    -Query "INSERT INTO ``Control`` (``Dialog_``, ``Control``, ``Type``, ``X``, ``Y``, ``Width``, ``Height``, ``Attributes``, ``Property``, ``Text``, ``Control_Next``, ``Help``) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)" `
    -Fields @('ProgressDlg', 'FileActivityLabel', 'Text', 20, 138, 330, 12, 131075, '', 'Current file or step:', '', '') `
    -IntegerFields @(4, 5, 6, 7, 8)
Invoke-MsiParameterizedQuery `
    -Query "INSERT INTO ``Control`` (``Dialog_``, ``Control``, ``Type``, ``X``, ``Y``, ``Width``, ``Height``, ``Attributes``, ``Property``, ``Text``, ``Control_Next``, ``Help``) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)" `
    -Fields @('ProgressDlg', 'FileActivity', 'Text', 20, 153, 330, 66, 131075, '', 'Preparing file operations...', '', '') `
    -IntegerFields @(4, 5, 6, 7, 8)
# ActionText replaces the previous filename at a phase change; ActionData then
# supplies the formatted filename and folder when a file operation is reported.
foreach ($event in @('ActionText', 'ActionData')) {
    Invoke-MsiParameterizedQuery `
        -Query "INSERT INTO ``EventMapping`` (``Dialog_``, ``Control_``, ``Event``, ``Attribute``) VALUES (?, ?, ?, ?)" `
        -Fields @('ProgressDlg', 'FileActivity', $event, 'Text')
}

# Keep table updates and any installer-only reissue in step with the authoring.
# The Message/Template values have one source of truth in Package.wxs.
[xml]$package = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Package.wxs')
foreach ($message in $package.SelectNodes('//*[local-name()="ProgressText"]')) {
    $action = $message.GetAttribute('Action')
    if ($action -notmatch '^[A-Za-z0-9_.]+$') { throw "Invalid progress action name: $action" }
    Invoke-MsiQuery -Query "DELETE FROM ``ActionText`` WHERE ``Action`` = '$action'"
    Invoke-MsiParameterizedQuery `
        -Query "INSERT INTO ``ActionText`` (``Action``, ``Description``, ``Template``) VALUES (?, ?, ?)" `
        -Fields @($action, $message.GetAttribute('Message'), $message.GetAttribute('Template'))
}
Invoke-MsiQuery -Query "UPDATE ``Control`` SET ``Text`` = '' WHERE ``Dialog_`` = 'ProgressDlg' AND ``Control`` = 'ActionText'"
$null = $database.GetType().InvokeMember('Commit', 'InvokeMethod', $null, $database, $null)
foreach ($event in @('ActionText', 'ActionData')) {
    if (-not (Test-MsiRow -Query "SELECT ``Event`` FROM ``EventMapping`` WHERE ``Dialog_`` = 'ProgressDlg' AND ``Control_`` = 'FileActivity' AND ``Event`` = '$event'")) {
        throw "The progress dialog is missing its $event subscription."
    }
}
Write-Host "Configured live file-operation details on ProgressDlg: $resolvedMsiPath"
