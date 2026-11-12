#Requires -Version 5.1
<#
.SYNOPSIS
    Copies the files in RELEASE_SOURCE_FILES.txt, preserving their folder structure.

.DESCRIPTION
    Creates missing destination folders and overwrites matching destination files.
    Validates every listed source file before copying. Verbose messages are enabled
    by default; use -Verbose:$false to suppress them. Supports -WhatIf.
    Use -UpdateManifest to refresh the source-file list without copying files.
    The manifest includes every file under MultiExplorer.Installer\bin\Release,
    including subfolders, so installer packages are copied with the source.
    A copied project can be used as a new source even when its manifest still
    records the original project's absolute paths.
    Copies run concurrently using a bounded runspace pool, supported by both
    Windows PowerShell 5.1 and PowerShell 7. No profiles are loaded by workers.

.PARAMETER Destination
    Destination project folder. Defaults to C:\Backups\MultiExplorer.

.PARAMETER ManifestPath
    UTF-8 file containing one absolute source-file path per line. Defaults to
    RELEASE_SOURCE_FILES.txt beside this script. Blank lines are ignored.

.PARAMETER SourceRoot
    Current project root. Defaults to this script's directory. If the project was
    moved, the manifest's own entry identifies its original root; entries are
    remapped to the current root before validation and copying.

.PARAMETER UpdateManifest
    Regenerates the manifest from the current source tree and exits without copying.
    Includes source, resources, tests, documentation and bundled dependencies.
    Includes all files under MultiExplorer.Installer\bin\Release and its subfolders.
    Excludes other build outputs, local settings, Python caches and runtime crash dumps.
    Bundled dependency bin folders are retained. Supports -WhatIf.

.PARAMETER ThrottleLimit
    Maximum concurrent copy workers, from 1 to 32. Defaults to 4. Use 1 for
    sequential copying. Lower this value if concurrent disk access is slower.

.EXAMPLE
    .\Copy-ReleaseSource.ps1

.EXAMPLE
    .\Copy-ReleaseSource.ps1 -Destination 'D:\Backups\MultiExplorer'

.EXAMPLE
    .\Copy-ReleaseSource.ps1 -WhatIf

.EXAMPLE
    .\Copy-ReleaseSource.ps1 -UpdateManifest

.EXAMPLE
    .\Copy-ReleaseSource.ps1 -ThrottleLimit 8
#>
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Medium')]
param(
    [Parameter(Position = 0)]
    [ValidateNotNullOrEmpty()]
    [string]$Destination = 'C:\Backups\MultiExplorer',

    [ValidateNotNullOrEmpty()]
    [string]$ManifestPath,

    [ValidateNotNullOrEmpty()]
    [string]$SourceRoot,

    [switch]$UpdateManifest,

    [ValidateRange(1, 32)]
    [int]$ThrottleLimit = 4
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $PSBoundParameters.ContainsKey('Verbose')) {
    $VerbosePreference = 'Continue'
}

# Windows PowerShell 5.1 may not populate PSScriptRoot while binding -File
# parameter defaults. Resolve these paths after parameter binding instead.
if (-not $PSBoundParameters.ContainsKey('ManifestPath')) {
    $ManifestPath = Join-Path $PSScriptRoot 'RELEASE_SOURCE_FILES.txt'
}
if (-not $PSBoundParameters.ContainsKey('SourceRoot')) {
    $SourceRoot = $PSScriptRoot
}

$sourceDirectory = Get-Item -LiteralPath $SourceRoot -Force
if ($sourceDirectory -isnot [IO.DirectoryInfo]) {
    throw "SourceRoot is not a filesystem directory: $SourceRoot"
}
$manifestFile = Get-Item -LiteralPath $ManifestPath -Force
if ($manifestFile -isnot [IO.FileInfo]) {
    throw "ManifestPath is not a file: $ManifestPath"
}

$sourcePrefix = $sourceDirectory.FullName.TrimEnd('\') + '\'

function Get-ReleaseSourcePaths([IO.DirectoryInfo]$RootDirectory) {
    $rootPrefix = $RootDirectory.FullName.TrimEnd('\') + '\'
    $installerBin = 'MultiExplorer.Installer\bin'
    $installerBinPrefix = $installerBin + '\'
    $installerRelease = $installerBinPrefix + 'Release'
    $installerReleasePrefix = $installerRelease + '\'
    $folders = [Collections.Generic.Stack[string]]::new()
    $paths = [Collections.Generic.List[string]]::new()
    $folders.Push($RootDirectory.FullName)
    $generatedFolders = @('bin', 'obj', 'TestResults', 'tmp', 'node_modules',
        '.git', '.vs', '.vscode', '.idea', '.codex', '.amazonq', '.agents',
        '__pycache__', '.pytest_cache')
    while ($folders.Count -gt 0) {
        foreach ($entry in Get-ChildItem -LiteralPath $folders.Pop() -Force) {
            $relative = $entry.FullName.Substring($rootPrefix.Length)
            $vendor = $relative.Equals('ThirdParty', [StringComparison]::OrdinalIgnoreCase) -or
                $relative.StartsWith('ThirdParty\', [StringComparison]::OrdinalIgnoreCase)
            if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                Write-Verbose "Excluding linked source entry: $($entry.FullName)"
                continue
            }
            $releaseOutput = $relative.Equals($installerRelease, [StringComparison]::OrdinalIgnoreCase) -or
                $relative.StartsWith($installerReleasePrefix, [StringComparison]::OrdinalIgnoreCase)
            if ($relative.StartsWith($installerBinPrefix, [StringComparison]::OrdinalIgnoreCase) -and
                -not $releaseOutput) { continue }
            if ($entry -is [IO.DirectoryInfo]) {
                $exclude = if ($releaseOutput -or
                    $relative.Equals($installerBin, [StringComparison]::OrdinalIgnoreCase)) {
                    $false
                } elseif ($vendor) {
                    $entry.Name -in @('__pycache__', '.pytest_cache', '.git', '.svn', '.hg')
                } else { $entry.Name -in $generatedFolders }
                if (-not $exclude) { $folders.Push($entry.FullName) }
                continue
            }
            if ($releaseOutput) {
                $paths.Add($entry.FullName)
                continue
            }
            if ($vendor) {
                if ($relative -match '^ThirdParty\\LibreOffice\\Runtime\\program\\[^\\]+\.dmp$') {
                    continue
                }
            } else {
                $fixture = $relative.StartsWith('MultiExplorer.Tests\Fixtures\', [StringComparison]::OrdinalIgnoreCase)
                $documentation = $relative.StartsWith('docs\', [StringComparison]::OrdinalIgnoreCase)
                if (-not $fixture -and $entry.Extension -in @('.user', '.suo', '.tmp', '.bak',
                        '.pdb', '.dmp', '.pyc', '.pyo', '.pfx', '.p12')) { continue }
                if (-not $fixture -and -not $documentation -and $entry.Extension -eq '.log') { continue }
                if (-not $relative.Contains('\') -and $entry.Extension -eq '.pdf') { continue }
                if ($entry.Name -like '.env*') { continue }
            }
            $paths.Add($entry.FullName)
        }
    }
    $paths.Sort([StringComparer]::OrdinalIgnoreCase)
    return $paths.ToArray()
}

if ($UpdateManifest) {
    if (-not $manifestFile.FullName.StartsWith($sourcePrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'A refreshed manifest must be inside SourceRoot.'
    }
    $manifestEntries = @(Get-ReleaseSourcePaths $sourceDirectory)
    $manifestSourceRoot = $sourceDirectory.FullName
} else {
    $manifestEntries = [IO.File]::ReadAllLines($manifestFile.FullName, [Text.Encoding]::UTF8)
    $recordedRoots = @($manifestEntries | ForEach-Object {
        $entry = $_.Trim()
        if ($entry -and [IO.Path]::IsPathRooted($entry) -and
            [IO.Path]::GetFileName($entry).Equals($manifestFile.Name, [StringComparison]::OrdinalIgnoreCase)) {
            [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($entry))
        }
    } | Sort-Object -Unique)
    if ($recordedRoots.Count -gt 1) {
        throw 'The manifest contains conflicting source roots for its own filename.'
    }
    $manifestSourceRoot = if ($recordedRoots.Count -eq 1) { $recordedRoots[0] } else { $sourceDirectory.FullName }
}
$manifestSourcePrefix = $manifestSourceRoot.TrimEnd('\') + '\'
if (-not $manifestSourcePrefix.Equals($sourcePrefix, [StringComparison]::OrdinalIgnoreCase)) {
    Write-Verbose "Remapping manifest root '$manifestSourceRoot' to '$($sourceDirectory.FullName)'."
}

$destinationFull = [IO.Path]::GetFullPath(
    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination))
$destinationPrefix = $destinationFull.TrimEnd('\') + '\'
if (-not $UpdateManifest -and $destinationPrefix.StartsWith($sourcePrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Destination must be outside SourceRoot so the copy cannot overwrite its source files.'
}

Write-Verbose "Reading manifest: $($manifestFile.FullName)"
Write-Verbose "Source root: $($sourceDirectory.FullName)"
Write-Verbose "Destination: $destinationFull"

$copyPlan = [Collections.Generic.List[object]]::new()
$seenSources = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$lineNumber = 0
foreach ($line in $manifestEntries) {
    $lineNumber++
    $entry = $line.Trim()
    if ([string]::IsNullOrWhiteSpace($entry)) {
        continue
    }
    if ($entry -notmatch '^(?:[A-Za-z]:[\\/]|\\\\[^\\/]+[\\/][^\\/]+[\\/])') {
        throw "Manifest line $lineNumber is not an absolute path: $entry"
    }

    $recordedFull = [IO.Path]::GetFullPath($entry)
    if (-not $recordedFull.StartsWith($manifestSourcePrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Manifest line $lineNumber is outside the recorded source root: $recordedFull"
    }
    $relative = $recordedFull.Substring($manifestSourcePrefix.Length)
    $sourceFull = [IO.Path]::GetFullPath([IO.Path]::Combine($sourceDirectory.FullName, $relative))
    if (-not $seenSources.Add($sourceFull)) {
        Write-Verbose "Ignoring duplicate manifest entry: $sourceFull"
        continue
    }
    if (-not [IO.File]::Exists($sourceFull)) {
        throw "Manifest line $lineNumber is missing or is not a file: $sourceFull"
    }

    $copyPlan.Add([pscustomobject]@{
        Source = $sourceFull
        Target = [IO.Path]::Combine($destinationFull, $relative)
    })
}
if ($copyPlan.Count -eq 0) {
    throw "The manifest contains no source files: $($manifestFile.FullName)"
}
Write-Verbose "Validated $($copyPlan.Count) source files."

if ($UpdateManifest) {
    $updated = $false
    if ($PSCmdlet.ShouldProcess($manifestFile.FullName, "Write $($copyPlan.Count) absolute source-file paths")) {
        [IO.File]::WriteAllLines($manifestFile.FullName, [string[]]$copyPlan.Source, [Text.UTF8Encoding]::new($false))
        $updated = $true
    }
    [pscustomobject]@{
        SourceRoot = $sourceDirectory.FullName
        ManifestPath = $manifestFile.FullName
        FilesListed = $copyPlan.Count
        ManifestUpdated = $updated
    }
    return
}

$preparedFolders = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$work = [Collections.Concurrent.ConcurrentQueue[object]]::new()
$results = [Collections.Concurrent.ConcurrentQueue[object]]::new()
$workers = [Collections.Generic.List[object]]::new()
$failures = [Collections.Generic.List[Exception]]::new()
$cancellation = [Threading.CancellationTokenSource]::new()
$pool = $null
$copiedCount = 0
$skippedCount = 0
$processedCount = 0
$copyWorkerCount = 0
$activeCopies = 0
$peakConcurrentCopies = 0
$copyTimer = [Diagnostics.Stopwatch]::StartNew()
$copyWorker = {
    param($Work, $Results, $Cancellation)
    Set-StrictMode -Version Latest
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    while (-not $Cancellation.IsCancellationRequested) {
        $item = $null
        if (-not $Work.TryDequeue([ref]$item)) { break }
        $Results.Enqueue([pscustomobject]@{ Kind = 'Started'; File = $item })
        try {
            Copy-Item -LiteralPath $item.Source -Destination $item.Target -Force `
                -Verbose:$false -Confirm:$false -ErrorAction Stop
            $Results.Enqueue([pscustomobject]@{ Kind = 'Copied'; File = $item })
        }
        catch {
            $Cancellation.Cancel()
            $Results.Enqueue([pscustomobject]@{ Kind = 'Failed'; File = $item; Error = $_.Exception })
            break
        }
    }
}
try {
    # Keep all confirmation decisions and folder creation on the calling thread.
    foreach ($file in $copyPlan) {
        $processedCount++
        if ($processedCount -eq 1 -or $processedCount % 100 -eq 0) {
            Write-Progress -Activity 'Copying MultiExplorer source' `
                -Status "Preparing $processedCount of $($copyPlan.Count) files" -PercentComplete 0
        }
        if (-not $PSCmdlet.ShouldProcess($file.Target, "Copy from '$($file.Source)'")) {
            $skippedCount++
            continue
        }
        $targetFolder = [IO.Path]::GetDirectoryName($file.Target)
        if ($preparedFolders.Add($targetFolder) -and -not [IO.Directory]::Exists($targetFolder)) {
            Write-Verbose "Creating folder: $targetFolder"
            [void][IO.Directory]::CreateDirectory($targetFolder)
        }
        $work.Enqueue([pscustomobject]@{ Source = $file.Source; Target = $file.Target; Index = $processedCount })
    }

    $approvedCount = $work.Count
    $copyWorkerCount = [Math]::Min($ThrottleLimit, $approvedCount)
    if ($copyWorkerCount -gt 0) {
        Write-Verbose "Starting $copyWorkerCount concurrent workers for $approvedCount files."
        $pool = [Management.Automation.Runspaces.RunspaceFactory]::CreateRunspacePool(1, $copyWorkerCount)
        $pool.Open()
        for ($index = 0; $index -lt $copyWorkerCount; $index++) {
            $command = [Management.Automation.PowerShell]::Create()
            $worker = [pscustomobject]@{ Command = $command; Handle = $null; Finished = $false }
            $workers.Add($worker)
            $command.RunspacePool = $pool
            [void]$command.AddScript($copyWorker.ToString()).AddArgument($work).AddArgument($results).AddArgument($cancellation)
            $worker.Handle = $command.BeginInvoke()
        }

        do {
            $result = $null
            while ($results.TryDequeue([ref]$result)) {
                switch ($result.Kind) {
                    'Started' {
                        $activeCopies++
                        $peakConcurrentCopies = [Math]::Max($peakConcurrentCopies, $activeCopies)
                        Write-Verbose "Copying [$($result.File.Index)/$($copyPlan.Count)] '$($result.File.Source)' -> '$($result.File.Target)'"
                    }
                    'Copied' {
                        $activeCopies--
                        $copiedCount++
                        if ($copiedCount -eq 1 -or $copiedCount % 100 -eq 0 -or $copiedCount -eq $approvedCount) {
                            Write-Progress -Activity 'Copying MultiExplorer source' `
                                -Status "$copiedCount of $approvedCount copied ($copyWorkerCount workers)" `
                                -PercentComplete ([int](100.0 * $copiedCount / $approvedCount))
                        }
                    }
                    'Failed' {
                        $activeCopies--
                        $failures.Add([IO.IOException]::new("Could not copy '$($result.File.Source)' to '$($result.File.Target)': $($result.Error.Message)", $result.Error))
                    }
                }
            }
            $running = 0
            foreach ($worker in $workers) {
                if ($worker.Finished) { continue }
                if ($worker.Handle.IsCompleted) {
                    try { $null = $worker.Command.EndInvoke($worker.Handle) }
                    catch {
                        $cancellation.Cancel()
                        $failures.Add($_.Exception)
                    }
                    $worker.Finished = $true
                } else { $running++ }
            }
            if ($running -gt 0) { [Threading.Thread]::Sleep(25) }
        } while ($running -gt 0 -or -not $results.IsEmpty)
    }
    if ($failures.Count -gt 0) { throw $failures[0] }
}
finally {
    $cancellation.Cancel()
    foreach ($worker in $workers) {
        try {
            if (-not $worker.Finished) { $worker.Command.Stop() }
        }
        catch { Write-Verbose "Copy worker cleanup: $($_.Exception.Message)" }
        finally { $worker.Command.Dispose() }
    }
    if ($null -ne $pool) {
        try { $pool.Close() }
        finally { $pool.Dispose() }
    }
    $cancellation.Dispose()
    $copyTimer.Stop()
    Write-Progress -Activity 'Copying MultiExplorer source' -Completed
}

Write-Verbose "Finished: $copiedCount copied, $skippedCount skipped."
[pscustomobject]@{
    SourceRoot = $sourceDirectory.FullName
    ManifestPath = $manifestFile.FullName
    ManifestSourceRoot = $manifestSourceRoot
    Destination = $destinationFull
    FilesCopied = $copiedCount
    FilesSkipped = $skippedCount
    ThrottleLimit = $ThrottleLimit
    CopyWorkers = $copyWorkerCount
    PeakConcurrentCopies = $peakConcurrentCopies
    Elapsed = $copyTimer.Elapsed
}
