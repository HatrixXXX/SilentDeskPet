#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$GameDir,
    [string]$OutputDirectory,
    [switch]$PrepareWorkshop,
    [string]$WorkshopDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$packageFiles = @('SilentDeskPetCompanion.dll', 'SilentDeskPetCompanion.json', 'README.txt')
$utf8 = [Text.UTF8Encoding]::new($false)

function Resolve-GameDirectory {
    param([string]$Requested)
    if (!$Requested) { $Requested = $env:STS2_GAME_DIR }
    if ($Requested) {
        $resolved = [IO.Path]::GetFullPath($Requested)
        if (!(Test-Path -LiteralPath (Join-Path $resolved 'data_sts2_windows_x86_64/sts2.dll') -PathType Leaf)) {
            throw 'The requested GameDir does not contain the Slay the Spire 2 Windows assemblies.'
        }
        return $resolved
    }

    $steam = Get-ItemProperty -LiteralPath 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue
    $steamRoot = if ($steam -and $steam.PSObject.Properties['SteamPath']) { [string]$steam.SteamPath } else { $null }
    if (!$steamRoot -and $steam -and $steam.PSObject.Properties['SteamExe']) {
        $steamRoot = Split-Path -Parent ([string]$steam.SteamExe)
    }
    if ($steamRoot) {
        $libraries = [Collections.Generic.List[string]]::new()
        $libraries.Add($steamRoot)
        $vdf = Join-Path $steamRoot 'steamapps/libraryfolders.vdf'
        if (Test-Path -LiteralPath $vdf -PathType Leaf) {
            $text = [IO.File]::ReadAllText($vdf)
            foreach ($match in [regex]::Matches($text, '"path"\s+"([^"\r\n]+)"')) {
                $libraries.Add($match.Groups[1].Value.Replace('\\', '\'))
            }
            # Older Steam libraries used numeric keys with a string path.
            foreach ($match in [regex]::Matches($text, '"\d+"\s+"([^"\r\n]+)"')) {
                $libraries.Add($match.Groups[1].Value.Replace('\\', '\'))
            }
        }
        foreach ($library in ($libraries | Select-Object -Unique)) {
            $installName = 'Slay the Spire 2'
            $acf = Join-Path $library 'steamapps/appmanifest_2868840.acf'
            if (Test-Path -LiteralPath $acf -PathType Leaf) {
                $match = [regex]::Match([IO.File]::ReadAllText($acf), '"installdir"\s+"([^"\r\n]+)"')
                if ($match.Success) { $installName = $match.Groups[1].Value }
            }
            $candidate = Join-Path $library "steamapps/common/$installName"
            if (Test-Path -LiteralPath (Join-Path $candidate 'data_sts2_windows_x86_64/sts2.dll') -PathType Leaf) {
                return [IO.Path]::GetFullPath($candidate)
            }
        }
    }
    throw 'Slay the Spire 2 was not found. Supply -GameDir or set STS2_GAME_DIR.'
}

function Assert-PackageDirectory {
    param([string]$Directory)
    if (!(Test-Path -LiteralPath $Directory)) { return }
    $item = Get-Item -LiteralPath $Directory -Force
    if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Package destination must be a regular directory: $Directory"
    }
    foreach ($entry in Get-ChildItem -LiteralPath $Directory -Force) {
        if ($entry.PSIsContainer -or $entry.Name -cnotin $packageFiles -or
            ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Package destination contains an unexpected entry; preserve or move it before rebuilding: $($entry.FullName)"
        }
    }
}

function Assert-SingleManifest {
    param([string]$Directory)
    $jsonFiles = @(Get-ChildItem -LiteralPath $Directory -Filter '*.json' -File -Recurse -Force)
    if ($jsonFiles.Count -ne 1 -or $jsonFiles[0].Name -cne 'SilentDeskPetCompanion.json') {
        throw "A packaged mod must contain exactly one JSON manifest: $Directory"
    }
}

function Write-Package {
    param([string]$Source, [string]$Destination)
    Assert-PackageDirectory $Destination
    $null = New-Item -ItemType Directory -Path $Destination -Force
    foreach ($name in $packageFiles) {
        Copy-Item -LiteralPath (Join-Path $Source $name) -Destination (Join-Path $Destination $name) -Force
    }
    Assert-SingleManifest $Destination
}

function Write-WorkshopImage {
    param([string]$Destination)
    Add-Type -AssemblyName System.Drawing
    $source = $null
    $bitmap = $null
    $graphics = $null
    try {
        $source = [Drawing.Image]::FromFile((Join-Path $repoRoot 'unity/Assets/SilentDeskPet/Source/AppIcon.png'))
        $bitmap = [Drawing.Bitmap]::new(512, 512, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        $graphics.Clear([Drawing.Color]::Transparent)
        $graphics.CompositingMode = [Drawing.Drawing2D.CompositingMode]::SourceCopy
        $graphics.CompositingQuality = [Drawing.Drawing2D.CompositingQuality]::HighQuality
        $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $graphics.DrawImage($source, [Drawing.Rectangle]::new(0, 0, 512, 512))
        $bitmap.Save($Destination, [Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        if ($graphics) { $graphics.Dispose() }
        if ($bitmap) { $bitmap.Dispose() }
        if ($source) { $source.Dispose() }
    }
    if ((Get-Item -LiteralPath $Destination).Length -ge 1MB) {
        throw 'The Workshop image must be smaller than 1 MB.'
    }
}

$GameDir = Resolve-GameDirectory $GameDir
$gameData = Join-Path $GameDir 'data_sts2_windows_x86_64'
foreach ($name in @('sts2.dll', 'GodotSharp.dll', 'System.Private.CoreLib.dll')) {
    if (!(Test-Path -LiteralPath (Join-Path $gameData $name) -PathType Leaf)) { throw "Missing game assembly: $name" }
}
if (!$OutputDirectory) { $OutputDirectory = Join-Path $repoRoot 'Builds/Sts2Mod/SilentDeskPetCompanion' }
if (!$WorkshopDirectory) { $WorkshopDirectory = Join-Path $repoRoot 'Builds/Sts2Workshop' }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$WorkshopDirectory = [IO.Path]::GetFullPath($WorkshopDirectory)
Assert-PackageDirectory $OutputDirectory
if ($PrepareWorkshop) {
    Assert-PackageDirectory (Join-Path $WorkshopDirectory 'content')
    if ($OutputDirectory.Equals((Join-Path $WorkshopDirectory 'content'), [StringComparison]::OrdinalIgnoreCase)) {
        throw 'OutputDirectory and Workshop content must be different directories.'
    }
}

$cacheRoot = [IO.Path]::GetFullPath((Join-Path $repoRoot 'Builds/.sts2-build'))
$buildTemp = Join-Path $cacheRoot ([Guid]::NewGuid().ToString('N'))
$oldEnvironment = @{}
try {
    $null = New-Item -ItemType Directory -Path $buildTemp -Force
    foreach ($name in @('TEMP', 'TMP', 'DOTNET_CLI_HOME', 'NUGET_PACKAGES', 'DOTNET_CLI_TELEMETRY_OPTOUT',
                         'DOTNET_SKIP_FIRST_TIME_EXPERIENCE', 'DOTNET_GENERATE_ASPNET_CERTIFICATE')) {
        $oldEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    }
    $env:TEMP = Join-Path $buildTemp 'temp'
    $env:TMP = $env:TEMP
    $env:DOTNET_CLI_HOME = Join-Path $buildTemp 'dotnet-home'
    $env:NUGET_PACKAGES = Join-Path $buildTemp 'nuget'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    foreach ($directory in @($env:TEMP, $env:DOTNET_CLI_HOME, $env:NUGET_PACKAGES)) {
        $null = New-Item -ItemType Directory -Path $directory -Force
    }

    $stage = Join-Path $buildTemp 'package'
    $null = New-Item -ItemType Directory -Path $stage -Force
    $assemblyPath = Join-Path $stage 'SilentDeskPetCompanion.dll'
    $dotnet = Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    $hasSdk = $false
    if ($dotnet) {
        $sdks = @(& $dotnet.Source --list-sdks 2>$null)
        $hasSdk = $LASTEXITCODE -eq 0 -and @($sdks | Where-Object { $_ -match '^(9|10)\.' }).Count -gt 0
    }
    if ($hasSdk) {
        Write-Host 'Building with the .NET SDK (net9.0).'
        $sdkOutput = Join-Path $buildTemp 'sdk-output'
        $sdkObj = (Join-Path $buildTemp 'obj') + [IO.Path]::DirectorySeparatorChar
        & $dotnet.Source build (Join-Path $PSScriptRoot 'SilentDeskPetCompanion.csproj') --configuration Release --output $sdkOutput `
            "-p:GameDir=$GameDir" "-p:BaseIntermediateOutputPath=$sdkObj" '-p:DebugType=None' '-p:DebugSymbols=false' '--nologo'
        if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE." }
        Copy-Item -LiteralPath (Join-Path $sdkOutput 'SilentDeskPetCompanion.dll') -Destination $assemblyPath
    }
    else {
        $unityEditor = $env:SILENT_UNITY_EDITOR
        if (!$unityEditor) {
            $developmentPaths = Join-Path $repoRoot 'scripts/DevelopmentPaths.ps1'
            if (Test-Path -LiteralPath $developmentPaths -PathType Leaf) {
                . $developmentPaths
                $unityEditor = $SilentUnityEditor
            }
        }
        if (!$unityEditor -or !(Test-Path -LiteralPath $unityEditor -PathType Leaf)) {
            throw 'No .NET 9/10 SDK is on PATH. Set SILENT_UNITY_EDITOR to Unity.exe to use its bundled compiler.'
        }
        $unityData = Join-Path (Split-Path -Parent $unityEditor) 'Data'
        $hostPath = Join-Path $unityData 'NetCoreRuntime/dotnet.exe'
        $compiler = Join-Path $unityData 'DotNetSdkRoslyn/csc.dll'
        foreach ($file in @($hostPath, $compiler)) {
            if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Unity compiler component not found: $file" }
        }
        Write-Host 'Building with Unity Roslyn against the game .NET 9.0 runtime assemblies.'
        $arguments = [Collections.Generic.List[string]]::new()
        foreach ($argument in @($compiler, '/nologo', '/target:library', '/nostdlib+', '/nullable:enable', '/langversion:10.0',
                                '/optimize+', '/deterministic+', '/warnaserror+', "/out:$assemblyPath")) {
            $arguments.Add($argument)
        }
        $references = @(Get-ChildItem -LiteralPath $gameData -Filter '*.dll' -File | Where-Object {
            $_.Name -in @('sts2.dll', 'GodotSharp.dll', 'netstandard.dll', 'mscorlib.dll', 'Microsoft.CSharp.dll') -or
            ($_.Name -like 'System.*' -and $_.Name -notlike '*.Native.dll')
        } | Sort-Object Name)
        foreach ($reference in $references) { $arguments.Add("/reference:$($reference.FullName)") }
        foreach ($source in Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' -File | Sort-Object Name) {
            $arguments.Add($source.FullName)
        }
        & $hostPath @arguments
        if ($LASTEXITCODE -ne 0) { throw "Unity Roslyn compilation failed with exit code $LASTEXITCODE." }
    }

    # Only these three files belong in the mod folder; never copy build dependency JSON files.
    foreach ($name in @('SilentDeskPetCompanion.json', 'README.txt')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination (Join-Path $stage $name)
    }
    $null = Get-Content -LiteralPath (Join-Path $stage 'SilentDeskPetCompanion.json') -Raw -Encoding utf8 | ConvertFrom-Json
    Write-Package $stage $OutputDirectory
    Write-Host "Mod package: $OutputDirectory"

    if ($PrepareWorkshop) {
        $null = New-Item -ItemType Directory -Path $WorkshopDirectory -Force
        Write-Package $OutputDirectory (Join-Path $WorkshopDirectory 'content')
        Write-WorkshopImage (Join-Path $WorkshopDirectory 'image.png')
        $description = @'
静默猎手桌宠联动
将 Slay the Spire 2 与开源 Windows 桌宠 SilentDeskPet 连接。游戏启动时可自动启动桌宠；静默猎手开局、普通/精英/首领战斗、战斗胜利、受伤与通关会触发桌宠反应。退出游戏时，只会按设置关闭由本模组启动的桌宠。

首次使用：
1. 订阅并启用本模组。
2. 从下方 GitHub Releases 下载桌宠，完整解压后运行一次“启动桌宠.exe”。游戏内安装提示也提供下载按钮。
3. 回到游戏点击“重试连接”，或重启游戏。可在 %LOCALAPPDATA%\SilentDeskPet\sts2-companion.json 配置自动启动、自动关闭和事件反应。

本联动模组代码为独立原创，使用 MIT 许可，不包含 MateEngine 源码或资产。affects_gameplay: false，不修改游戏玩法。桌宠单独下载，其许可见项目仓库；本模组的 MIT 许可不覆盖桌宠的第三方资产。

Silent Desk Pet Companion
Connects Slay the Spire 2 to the open-source SilentDeskPet Windows desktop companion. It can launch the pet with the game and trigger reactions for Silent runs, normal/elite/boss combat, victories, damage, and winning a run. On exit it only closes a pet launched by this mod, when enabled in configuration.

Quick start:
1. Subscribe to and enable this mod.
2. Download the desktop pet from GitHub Releases, fully extract it, and run 启动桌宠.exe once. The in-game setup banner also offers a download button.
3. Click Retry in the game, or restart the game. Configure auto-launch, auto-close, and reactions in %LOCALAPPDATA%\SilentDeskPet\sts2-companion.json.

This bridge mod is independently written original MIT-licensed code and contains no MateEngine source or assets. affects_gameplay: false; it does not modify gameplay. The desktop pet is downloaded separately and has its own licensing, including third-party assets.

Source: https://github.com/HatrixXXX/SilentDeskPet
Desktop pet download: https://github.com/HatrixXXX/SilentDeskPet/releases/latest
'@
        # Official schema: https://github.com/megacrit/sts2-mod-uploader/blob/main/src/ModConfig.cs
        $workshop = [ordered]@{
            title = 'Silent Desk Pet Companion (静默猎手桌宠联动)'
            description = $description.Trim()
            visibility = 'public'
            changeNote = 'Initial release v1.0.0: auto-launch/close SilentDeskPet and react to Silent runs, combat/boss encounters, victories, and damage.'
            tags = @()
            dependencies = @()
            contentDescriptors = @()
        }
        $workshopJson = $workshop | ConvertTo-Json -Depth 4
        $null = $workshopJson | ConvertFrom-Json
        [IO.File]::WriteAllText((Join-Path $WorkshopDirectory 'workshop.json'), $workshopJson + [Environment]::NewLine, $utf8)
        Write-Host "Workshop workspace (prepared only; nothing uploaded): $WorkshopDirectory"
    }
    Get-ChildItem -LiteralPath $OutputDirectory -File | Select-Object Name, Length
}
finally {
    foreach ($name in $oldEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name, $oldEnvironment[$name], 'Process') }
    # Remove only this invocation's generated cache, after verifying its absolute containment.
    $resolvedTemp = [IO.Path]::GetFullPath($buildTemp)
    $cachePrefix = $cacheRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if (!$resolvedTemp.StartsWith($cachePrefix, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($resolvedTemp) -notmatch '^[a-f0-9]{32}$') {
        throw 'Refusing to remove a build cache outside this invocation directory.'
    }
    if (Test-Path -LiteralPath $resolvedTemp) { Remove-Item -LiteralPath $resolvedTemp -Recurse -Force }
}
