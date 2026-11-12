# Run using pwsh -NoProfile -File RebuildRenderer.ps1.
# Requires a Windows .NET SDK and NuGet access. Native bridges are retained from
# the supplied Runtime directory; their matching native source is alongside this file.
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$staging = Join-Path ([IO.Path]::GetTempPath()) ('MultiExplorer-RendererBuild-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging | Out-Null
Expand-Archive -LiteralPath (Join-Path $PSScriptRoot 'QuickLook-8170d955-source.zip') -DestinationPath $staging
$upstream = Join-Path $staging 'QuickLook-8170d955d4a7ac0fabbc86df6bddd8bf79b41c68'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'BuildCompatibility.props') -Destination (Join-Path $upstream 'Directory.Build.props')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'BuildCompatibility.targets') -Destination (Join-Path $upstream 'Directory.Build.targets')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'GitVersion.cs.txt') -Destination (Join-Path $upstream 'GitVersion.cs')
$projects = @(Join-Path $upstream 'QuickLook\QuickLook.csproj')
$projects += Get-ChildItem -LiteralPath (Join-Path $upstream 'QuickLook.Plugin') -Filter '*.csproj' -Recurse | ForEach-Object FullName
foreach ($project in $projects) {
    & dotnet restore $project -p:NuGetAudit=false
    if ($LASTEXITCODE -ne 0) { throw "Restore failed: $project" }
}
$references = Join-Path $env:USERPROFILE '.nuget\packages\microsoft.netframework.referenceassemblies.net462\1.0.3\build\'
foreach ($project in $projects) {
    & dotnet build $project -c Debug --no-restore -p:Platform=AnyCPU '-p:PreBuildEvent=' '-p:PostBuildEvent=' '-p:CodeAnalysisRuleSet=' "-p:TargetFrameworkRootPath=$references"
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
}
Write-Output (Join-Path $upstream 'Build\Debug')
