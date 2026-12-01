#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Callback,
    [string]$HubPath,
    [string]$Proxy = $env:HTTPS_PROXY
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DevelopmentPaths.ps1')
Set-SilentBuildEnvironment
$package = @()
$usePackagedHub = $false
if (!$HubPath) {
    $candidates = @(
        (Join-Path $env:ProgramFiles 'Unity Hub/Unity Hub.exe')
        (Join-Path ${env:ProgramFiles(x86)} 'Unity Hub/Unity Hub.exe')
    )
    $HubPath = $candidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
}
if (!$HubPath) {
    $package = @(Get-AppxPackage -Name UnityTechnologies.UnityHub)
    if ($package.Count -eq 1 -and $package[0].PackageFamilyName -eq 'UnityTechnologies.UnityHub_2vrhnee42bhxm') {
        $location = Get-Item -LiteralPath $package[0].InstallLocation -Force
        $directory = if ($location.LinkType -eq 'Junction') { [string](@($location.Target)[0]) } else { $location.FullName }
        $HubPath = Join-Path $directory 'app/Unity Hub.exe'
        $usePackagedHub = $true
    }
}
if (!$HubPath -or !(Test-Path -LiteralPath $HubPath -PathType Leaf)) { throw 'Unity Hub was not found. Set -HubPath to the full path to Unity Hub.exe.' }
if ((Get-Item -LiteralPath $HubPath).VersionInfo.ProductName -ne 'Unity Hub') { throw 'The executable is not Unity Hub.' }
if (!$Proxy) {
    $endpoint = [Uri]'https://public-cdn.cloud.unity3d.com/config/production'
    $systemProxy = [Net.WebRequest]::GetSystemWebProxy()
    if (!$systemProxy.IsBypassed($endpoint)) { $Proxy = $systemProxy.GetProxy($endpoint).AbsoluteUri }
}
if ($Proxy) {
    $uri = $null
    if (![Uri]::TryCreate($Proxy,[UriKind]::Absolute,[ref]$uri) -or $uri.Scheme -notin @('http','https','socks5','socks5h')) { throw 'Invalid process proxy URL.' }
    $env:HTTPS_PROXY = $Proxy; $env:HTTP_PROXY = $Proxy
}
$configDirectory = Join-Path $env:UNITY_USER_DIR 'config'
$configPath = Join-Path $configDirectory 'production.json'
if (!(Test-Path -LiteralPath $configPath -PathType Leaf)) {
    New-Item -ItemType Directory -Path $configDirectory -Force | Out-Null
    $pending = $configPath + '.pending'
    $download = @{ Uri='https://public-cdn.cloud.unity3d.com/config/production'; OutFile=$pending; TimeoutSec=30 }
    if ($Proxy) { $download.Proxy = $Proxy }
    Invoke-WebRequest @download
    $config = Get-Content -LiteralPath $pending -Raw | ConvertFrom-Json
    if (([Uri]$config.license).Host -ne 'license.unity3d.com' -or ([Uri]$config.genesis_api_url).Host -ne 'api.unity.com') {
        throw 'The connection returned regional service settings. Use a working overseas proxy for this process.'
    }
    [IO.File]::Move($pending,$configPath)
}
$launchPath = $HubPath
$alias = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Microsoft/WindowsApps/unityhub.exe'
if ($usePackagedHub -and (Test-Path -LiteralPath $alias -PathType Leaf)) { $launchPath = $alias }
$start = [Diagnostics.ProcessStartInfo]::new($launchPath)
$start.UseShellExecute = $false
$start.WorkingDirectory = Split-Path -Parent $HubPath
if ($Callback) {
    $uri = $null
    if (![Uri]::TryCreate($Callback,[UriKind]::Absolute,[ref]$uri) -or $uri.Scheme -ne 'unityhub') { throw 'Invalid Unity Hub callback.' }
    $start.ArgumentList.Add($Callback)
}
$process = [Diagnostics.Process]::Start($start)
$process.Dispose()
