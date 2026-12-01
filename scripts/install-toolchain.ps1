#requires -Version 7.0
[CmdletBinding()]
param([switch]$SkipUnity, [string]$InstallerPath, [string]$Proxy = $env:HTTPS_PROXY, [switch]$NoProxy, [switch]$DownloadOnly)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DevelopmentPaths.ps1')
Set-SilentBuildEnvironment
$root = $SilentProjectRoot
$cache = Join-Path $SilentBuildCache 'downloads'
New-Item -ItemType Directory -Force -Path $cache | Out-Null
if ($SkipUnity) {
    if ($InstallerPath) { throw '-InstallerPath is only supported for the Unity editor.' }
    $sdkVersion = (Get-Content -LiteralPath (Join-Path $root 'global.json') -Raw | ConvertFrom-Json).sdk.version
    if ($sdkVersion -notmatch '^\d+\.\d+\.\d+$') { throw 'global.json has no concrete .NET SDK version.' }
    $sdk = Join-Path $root '.tools/dotnet/dotnet.exe'
    if ((Test-Path -LiteralPath $sdk) -and (& $sdk --version) -eq $sdkVersion) { & $sdk --info; return }
    $installer = Join-Path $cache 'dotnet-install.ps1'
    Invoke-WebRequest 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installer
    & $installer -Version $sdkVersion -InstallDir (Join-Path $root '.tools/dotnet') -NoPath
    if (-not (Test-Path (Join-Path $root '.tools/dotnet/dotnet.exe'))) { throw 'dotnet installation failed' }
    & (Join-Path $root '.tools/dotnet/dotnet.exe') --info
    exit
}
$versionText = Get-Content -LiteralPath (Join-Path $root 'unity/ProjectSettings/ProjectVersion.txt') -Raw
if ($versionText -notmatch '(?m)^m_EditorVersion:\s*(\S+)\s*$') { throw 'ProjectVersion.txt has no pinned Unity version.' }
$editorVersion = $Matches[1]
if ($editorVersion -ne $SilentUnityVersion) { throw 'ProjectVersion.txt differs from the configured editor version.' }
if ((Test-Path -LiteralPath $SilentUnityEditor) -and !$DownloadOnly) {
    $present = [Diagnostics.FileVersionInfo]::GetVersionInfo($SilentUnityEditor).ProductVersion
    $numeric = $SilentUnityVersion -replace 'f\d+$',''
    if ($present -notmatch ('^(?:' + [regex]::Escape($SilentUnityVersion) + '|' + [regex]::Escape($numeric) + '\.)')) { throw 'Existing editor does not match the pinned version.' }
    Get-Item -LiteralPath $SilentUnityEditor | Select-Object FullName,Length,VersionInfo
    return
}
$fetch = @{ Proxy=$Proxy; NoProxy=$NoProxy }
if ($InstallerPath) { $fetch.InstallerPath=$InstallerPath }
$verified = & (Join-Path $PSScriptRoot 'Fetch-UnityEditor.ps1') @fetch
if (!$verified.Verified -or $verified.Version -ne $SilentUnityVersion) { throw 'Unity installer verification did not complete.' }
if ($DownloadOnly) { $verified; return }
$installer = $verified.Path
$editorRoot = Split-Path (Split-Path $SilentUnityEditor -Parent) -Parent
$null = New-Item -ItemType Directory -Path (Split-Path $editorRoot) -Force
$process = Start-Process -FilePath $installer -ArgumentList ('/S /D=' + $editorRoot) -WindowStyle Hidden -Wait -PassThru
if ($process.ExitCode -ne 0) { throw ('Unity installer exit ' + $process.ExitCode) }
$editor = Get-Item -LiteralPath $SilentUnityEditor
$numericVersion = $editorVersion -replace 'f\d+$',''
if ($editor.VersionInfo.ProductVersion -notmatch ('^(?:' + [regex]::Escape($editorVersion) + '|' + [regex]::Escape($numericVersion) + '\.)')) {
    throw ('Installed Unity version differs from pinned version: ' + $editor.VersionInfo.ProductVersion)
}
$editor | Select-Object FullName,Length,VersionInfo
