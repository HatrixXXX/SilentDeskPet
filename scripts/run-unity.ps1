#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('Open','Compile','Generate','Build')][string]$Action = 'Compile',
    [string]$ExecuteMethod,
    [string]$LogPath,
    [string[]]$AdditionalArguments = @(),
    [ValidateRange(1,1440)][int]$TimeoutMinutes = 30
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DevelopmentPaths.ps1')
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$unityProject = Join-Path $projectRoot 'unity'
$unityEditor = $SilentUnityEditor
$expectedUnityVersion = $SilentUnityVersion
if (-not (Test-Path -LiteralPath $unityEditor -PathType Leaf)) {
    throw "Unity $expectedUnityVersion is not installed at $unityEditor. This script does not download or install it."
}
$projectVersion = Get-Content -LiteralPath (Join-Path $unityProject 'ProjectSettings/ProjectVersion.txt') -Raw
if ($projectVersion -notmatch ('(?m)^m_EditorVersion:\s*'+[regex]::Escape($expectedUnityVersion)+'\s*$')) {
    throw "ProjectVersion.txt does not match pinned Unity $expectedUnityVersion."
}
$editorFileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($unityEditor).ProductVersion
if ([string]::IsNullOrWhiteSpace($editorFileVersion) -or $editorFileVersion -notmatch '^6000\.2\.6(?:f2|\.)') {
    throw "Unexpected Unity editor executable version: $editorFileVersion"
}
$runTag = Get-Date -Format 'yyyyMMddTHHmmssfff'
$temporaryDirectory = Join-Path $SilentBuildCache 'temp'
$cacheDirectory = Join-Path $SilentBuildCache 'unity-cache'
$logDirectory = Join-Path $SilentBuildCache 'unity-logs'
Set-SilentBuildEnvironment
Initialize-SilentUnityCaches
New-Item -ItemType Directory -Force -Path $temporaryDirectory,$cacheDirectory,$logDirectory | Out-Null
if ([string]::IsNullOrWhiteSpace($LogPath)) { $LogPath = Join-Path $logDirectory "$runTag-$($Action.ToLowerInvariant()).log" }
elseif (-not [IO.Path]::IsPathRooted($LogPath)) { $LogPath = Join-Path $projectRoot $LogPath }
$LogPath = [IO.Path]::GetFullPath($LogPath)
if (-not $LogPath.StartsWith($projectRoot + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Unity logs must stay inside this project.'
}
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $LogPath) | Out-Null
$start = New-Object Diagnostics.ProcessStartInfo
$start.FileName = $unityEditor
$start.WorkingDirectory = $projectRoot
$start.UseShellExecute = $false
$start.CreateNoWindow = $Action -ne 'Open'
$start.WindowStyle = if ($Action -eq 'Open') { [Diagnostics.ProcessWindowStyle]::Normal } else { [Diagnostics.ProcessWindowStyle]::Hidden }
$start.Environment['TEMP'] = $temporaryDirectory
$start.Environment['TMP'] = $temporaryDirectory
$start.Environment['XDG_CACHE_HOME'] = $cacheDirectory
$start.Environment['UPM_CACHE_ROOT'] = Join-Path $cacheDirectory 'upm'
$start.Environment['UPM_NPM_CACHE_PATH'] = Join-Path $cacheDirectory 'upm/npm'
$start.Environment['UPM_CACHE_PATH'] = Join-Path $cacheDirectory 'upm/packages'
$start.Environment['UNITY_ASSET_STORE_CACHE_PATH'] = Join-Path $cacheDirectory 'asset-store'
$start.Environment['DOTNET_CLI_HOME'] = $env:DOTNET_CLI_HOME
$start.Environment['NUGET_PACKAGES'] = $env:NUGET_PACKAGES
$start.Environment['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
$arguments = @('-projectPath',$unityProject,'-logFile',$LogPath)
if ($Action -ne 'Open') { $arguments += '-batchmode' }
if ($Action -in @('Compile','Generate','Build')) { $arguments += '-quit' }
$arguments += @('-force-d3d11','-buildTarget','Win64')
if ($Action -eq 'Generate' -and [string]::IsNullOrWhiteSpace($ExecuteMethod)) { $ExecuteMethod = 'SilentDeskPet.Editor.ProjectBuilder.Generate' }
if ($Action -eq 'Build' -and [string]::IsNullOrWhiteSpace($ExecuteMethod)) { $ExecuteMethod = 'SilentDeskPet.Editor.ProjectBuilder.BuildWindows' }
if (-not [string]::IsNullOrWhiteSpace($ExecuteMethod)) { $arguments += @('-executeMethod',$ExecuteMethod) }
foreach ($argument in @($arguments) + @($AdditionalArguments)) { $start.ArgumentList.Add($argument) }
$unityProcess = [Diagnostics.Process]::Start($start)
if ($Action -eq 'Open') {
    Write-Host "Opened Unity $expectedUnityVersion (PID $($unityProcess.Id)). Log: $LogPath"
    $unityProcess.Dispose()
    return
}
try {
    if (-not $unityProcess.WaitForExit($TimeoutMinutes * 60 * 1000)) {
        $unityProcess.Kill($true)
        $unityProcess.WaitForExit()
        throw "Unity $Action exceeded $TimeoutMinutes minutes. Only this launched process was terminated. Log: $LogPath"
    }
    if ($unityProcess.ExitCode -ne 0) { throw "Unity $Action exited $($unityProcess.ExitCode). Log: $LogPath" }
    if (-not (Test-Path -LiteralPath $LogPath)) { throw "Unity produced no log. Expected: $LogPath" }
    $compilerErrors = Select-String -LiteralPath $LogPath -Pattern '\berror CS\d+\b|Scripts have compiler errors|Aborting batchmode due to failure|executeMethod method .* could not be found' | Select-Object -First 5
    if ($compilerErrors) { throw ("Unity reported errors. Log: $LogPath`n" + (($compilerErrors | ForEach-Object { $_.Line }) -join "`n")) }
    Write-Host "Unity $Action exited 0. Log: $LogPath"
}
finally { $unityProcess.Dispose() }
