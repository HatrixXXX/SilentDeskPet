#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$InstallerPath,
    [string]$Proxy = $env:HTTPS_PROXY,
    [switch]$NoProxy,
    [switch]$CheckOnly
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DevelopmentPaths.ps1')
Set-SilentBuildEnvironment
$cache = Join-Path $SilentBuildCache 'downloads'
$null = New-Item -ItemType Directory -Path $cache -Force
$metadataPath = Join-Path $SilentBuildCache ('unity-release-' + $SilentUnityVersion + '.json')
$proxyArguments = @()
if ($NoProxy) { $proxyArguments = @('--noproxy', '*') }
elseif ($Proxy) {
    $parsedProxy = $null
    if (![Uri]::TryCreate($Proxy,[UriKind]::Absolute,[ref]$parsedProxy) -or
        $parsedProxy.Scheme -notin @('http','https','socks5','socks5h')) { throw 'Invalid process-local proxy URL.' }
    $proxyArguments = @('--proxy', $Proxy)
}
if (!(Test-Path -LiteralPath $metadataPath -PathType Leaf)) {
    $api = 'https://services.api.unity.com/unity/editor/release/v1/releases?version=' + $SilentUnityVersion + '&limit=1'
    $pending = $metadataPath + '.pending'
    & curl.exe @proxyArguments --fail --location --connect-timeout 15 --max-time 45 --silent --show-error --output $pending $api
    if ($LASTEXITCODE) { throw 'Could not retrieve official Unity release metadata.' }
    $candidate = Get-Content -LiteralPath $pending -Raw | ConvertFrom-Json
    if (@($candidate.results | Where-Object version -eq $SilentUnityVersion).Count -ne 1) { throw 'Official metadata does not contain the pinned editor.' }
    [IO.File]::Move($pending,$metadataPath,$true)
}
$release = @((Get-Content -LiteralPath $metadataPath -Raw | ConvertFrom-Json).results | Where-Object version -eq $SilentUnityVersion)
if ($release.Count -ne 1) { throw 'Pinned Unity release metadata is missing or ambiguous.' }
$download = @($release[0].downloads | Where-Object { $_.platform -eq 'WINDOWS' -and $_.architecture -eq 'X86_64' })
if ($download.Count -ne 1 -or $download[0].integrity -notmatch '^md5-' -or $download[0].downloadSize.unit -ne 'BYTE') {
    throw 'Official metadata has no supported Windows x64 editor entry.'
}
$download = $download[0]
$expectedBytes = [long]$download.downloadSize.value
$expectedMd5 = $download.integrity.Substring(4)
if ($expectedBytes -le 0 -or ([Uri]$download.url).Scheme -ne 'https' -or ([Uri]$download.url).Host -ne 'download.unity3d.com') {
    throw 'Unexpected official editor download metadata.'
}

function Test-UnityInstaller([string]$Path) {
    $file = Get-Item -LiteralPath $Path
    # The release API reports 400 fewer bytes for this build than its CDN object.
    # Authenticate the complete file using the official digest and signed identity.
    $md5 = [Security.Cryptography.MD5]::Create()
    $stream = [IO.File]::OpenRead($file.FullName)
    try { $actual = [Convert]::ToBase64String($md5.ComputeHash($stream)) }
    finally { $stream.Dispose(); $md5.Dispose() }
    if ($actual -cne $expectedMd5) { throw 'Unity installer MD5 does not match official metadata. Existing file preserved.' }
    $signature = Get-AuthenticodeSignature -LiteralPath $file.FullName
    if ($signature.Status -ne 'Valid' -or !$signature.SignerCertificate -or $signature.SignerCertificate.Subject -notmatch 'Unity Technologies') {
        throw ('Unity installer has no valid Unity Technologies signature: ' + $signature.Status)
    }
    if ($file.VersionInfo.ProductName -cne ('Unity ' + $SilentUnityVersion)) {
        throw 'The signed installer product is not the pinned Unity Editor.'
    }
    [pscustomobject]@{ Path=$file.FullName;Version=$SilentUnityVersion;Bytes=$file.Length;MetadataBytes=$expectedBytes;MD5Base64=$actual;Signer=$signature.SignerCertificate.Subject;Verified=$true }
}

if ($InstallerPath) {
    $installer = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InstallerPath)
    if (!(Test-Path -LiteralPath $installer -PathType Leaf)) { throw "Installer not found: $installer" }
    Test-UnityInstaller $installer
    return
}
$installer = Join-Path $cache ('UnitySetup64-' + $SilentUnityVersion + '.exe')
if ((Test-Path -LiteralPath $installer -PathType Leaf) -and (Get-Item -LiteralPath $installer).Length -ge $expectedBytes) {
    Test-UnityInstaller $installer
    return
}

# Probe the effective route before appending to a large partial download.
$headers = Join-Path $cache ('unity-route-' + $SilentUnityVersion + '.headers')
$route = @(& curl.exe @proxyArguments --head --location --connect-timeout 12 --max-time 30 --silent --show-error `
    --output $headers --write-out "%{http_code}\n%{url_effective}" $download.url)
if ($LASTEXITCODE) { throw 'Official Unity download route is unavailable. Check the process-local proxy or supply -InstallerPath.' }
$routeLines = (($route -join "`n") -split "\r?\n")
$status = $routeLines[0]
$effective = if ($routeLines.Length -gt 1) { $routeLines[1] } else { $download.url }
if ($status -notin @('200','206')) {
    if ($effective -like '*download.unitychina.cn*' -and $status -eq '404') {
        throw 'The official URL redirects to a China mirror which lacks this build. Use an overseas exit for this download process or provide the official installer with -InstallerPath. No system proxy settings were changed.'
    }
    throw "Official editor route returned HTTP $status at $effective. No installer download was started."
}
if ($CheckOnly) {
    [pscustomobject]@{ Version=$SilentUnityVersion;Status=$status;EffectiveUrl=$effective;ExpectedBytes=$expectedBytes;Destination=$installer }
    return
}
if (Test-Path -LiteralPath $installer -PathType Leaf) {
    $partial = Get-Item -LiteralPath $installer
    if ($partial.Length -gt $expectedBytes) { throw 'Existing installer is larger than the official package; it was preserved.' }
    if ($partial.Length -gt 1) {
        $stream = [IO.File]::OpenRead($installer)
        try { $mz = $stream.ReadByte() -eq 77 -and $stream.ReadByte() -eq 90 } finally { $stream.Dispose() }
        if (!$mz) { throw 'Existing partial file is not a Windows executable; it was preserved instead of resumed.' }
    }
}
Write-Host ('Downloading official Unity ' + $SilentUnityVersion + ' to ' + $installer)
& curl.exe @proxyArguments --fail --location --continue-at - --connect-timeout 15 --speed-time 60 --speed-limit 1024 `
    --retry 2 --retry-delay 3 --retry-max-time 60 --output $installer $download.url
if ($LASTEXITCODE) { throw 'Unity download did not complete. The partial package is retained for a later resume.' }
Test-UnityInstaller $installer
