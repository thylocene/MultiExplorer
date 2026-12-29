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
foreach ($control in @('FileActivityLabel', 'FileActivity', 'ActivityNotice', 'TimeRemaining')) {
    Invoke-MsiQuery -Query "DELETE FROM ``EventMapping`` WHERE ``Dialog_`` = 'ProgressDlg' AND ``Control_`` = '$control'"
    Invoke-MsiQuery -Query "DELETE FROM ``Control`` WHERE ``Dialog_`` = 'ProgressDlg' AND ``Control`` = '$control'"
}
Invoke-MsiParameterizedQuery `
    -Query "INSERT INTO ``Control`` (``Dialog_``, ``Control``, ``Type``, ``X``, ``Y``, ``Width``, ``Height``, ``Attributes``, ``Property``, ``Text``, ``Control_Next``, ``Help``) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)" `
    -Fields @('ProgressDlg', 'FileActivityLabel', 'Text', 20, 136, 330, 12, 131075, '', 'Current file or folder:', '', '') `
    -IntegerFields @(4, 5, 6, 7, 8)
Invoke-MsiParameterizedQuery `
    -Query "INSERT INTO ``Control`` (``Dialog_``, ``Control``, ``Type``, ``X``, ``Y``, ``Width``, ``Height``, ``Attributes``, ``Property``, ``Text``, ``Control_Next``, ``Help``) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)" `
    -Fields @('ProgressDlg', 'FileActivity', 'Text', 20, 151, 330, 42, 131075, '', '', '', '') `
    -IntegerFields @(4, 5, 6, 7, 8)
# ActionData subscribers are hidden at every new action. Mixing ActionText and
# ActionData on one control can therefore hide the phase during actions without
# file messages. Keep the stock ActionText field and a separate details field.
Invoke-MsiParameterizedQuery `
    -Query "INSERT INTO ``EventMapping`` (``Dialog_``, ``Control_``, ``Event``, ``Attribute``) VALUES (?, ?, ?, ?)" `
    -Fields @('ProgressDlg', 'FileActivity', 'ActionData', 'Text')
Invoke-MsiQuery -Query "UPDATE ``Control`` SET ``Y`` = 90, ``Height`` = 22 WHERE ``Dialog_`` = 'ProgressDlg' AND ``Control`` = 'ActionText'"
Invoke-MsiQuery -Query "UPDATE ``Control`` SET ``Y`` = 90, ``Height`` = 22 WHERE ``Dialog_`` = 'ProgressDlg' AND ``Control`` = 'StatusLabel'"
foreach ($control in @('TextInstalling', 'TextChanging', 'TextRepairing', 'TextRemoving', 'TextUpdating')) {
    Invoke-MsiQuery -Query "UPDATE ``Control`` SET ``Y`` = 60, ``Height`` = 26 WHERE ``Dialog_`` = 'ProgressDlg' AND ``Control`` = '$control'"
}
Invoke-MsiParameterizedQuery `
    -Query "INSERT INTO ``Control`` (``Dialog_``, ``Control``, ``Type``, ``X``, ``Y``, ``Width``, ``Height``, ``Attributes``, ``Property``, ``Text``, ``Control_Next``, ``Help``) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)" `
    -Fields @('ProgressDlg', 'ActivityNotice', 'Text', 20, 197, 330, 20, 131075, '', 'Windows may pause the progress bar while checking files or completing changes. Setup will continue automatically.', '', '') `
    -IntegerFields @(4, 5, 6, 7, 8)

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
Invoke-MsiQuery -Query "UPDATE ``Control`` SET ``Text`` = 'Preparing setup...' WHERE ``Dialog_`` = 'ProgressDlg' AND ``Control`` = 'ActionText'"
# A directly launched MSI with an installed ProductCode and a different package
# code is rejected before our Repair dialog. UI-only reissues must use the same
# fresh-product identity convention as Package.wxs, not small-update identities
# that require explicit REINSTALL command-line properties.
$productCode = [Guid]::NewGuid().ToString('B').ToUpperInvariant()
$packageCode = [Guid]::NewGuid().ToString('B').ToUpperInvariant()
Invoke-MsiQuery -Query "UPDATE ``Property`` SET ``Value`` = '$productCode' WHERE ``Property`` = 'ProductCode'"
$summaryInformation = $database.GetType().InvokeMember(
    'SummaryInformation', 'GetProperty', $null, $database, @([int]1))
$null = $summaryInformation.GetType().InvokeMember(
    'Property', 'SetProperty', $null, $summaryInformation, @([int]9, $packageCode))
$null = $summaryInformation.GetType().InvokeMember(
    'Persist', 'InvokeMethod', $null, $summaryInformation, $null)
$null = $database.GetType().InvokeMember('Commit', 'InvokeMethod', $null, $database, $null)
foreach ($binding in @(
    @('ActionText', 'ActionText'),
    @('FileActivity', 'ActionData')
)) {
    if (-not (Test-MsiRow -Query "SELECT ``Event`` FROM ``EventMapping`` WHERE ``Dialog_`` = 'ProgressDlg' AND ``Control_`` = '$($binding[0])' AND ``Event`` = '$($binding[1])'")) {
        throw "The progress dialog is missing its $($binding[1]) subscription on $($binding[0])."
    }
}
Write-Host "Configured live file-operation details on ProgressDlg: $resolvedMsiPath"
Write-Host "Fresh installer identities: product $productCode; package $packageCode"
