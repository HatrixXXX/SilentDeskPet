# Keep generated files inside this project, including when the disk fills up.
$SilentProjectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$SilentBuildCache = Join-Path $SilentProjectRoot '.cache/build'
$SilentUnityVersion = '6000.2.6f2'
$SilentUnityEditor = if ($env:SILENT_UNITY_EDITOR) { [IO.Path]::GetFullPath($env:SILENT_UNITY_EDITOR) } else {
    $standard = Join-Path $env:ProgramFiles 'Unity/Hub/Editor/6000.2.6f2/Editor/Unity.exe'
    $candidates = @(
        $standard
        (Join-Path $env:ProgramFiles 'Unity 6000.2.6f2/Editor/Unity.exe')
    )
    $found = $candidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if ($found) { $found } else {
        Write-Warning 'Unity 6000.2.6f2 was not found. Set SILENT_UNITY_EDITOR to the full path to Unity.exe.'
        $standard
    }
}

function Set-SilentBuildEnvironment {
    $env:TEMP = Join-Path $SilentBuildCache 'temp'
    $env:TMP = $env:TEMP
    $env:DOTNET_CLI_HOME = Join-Path $SilentBuildCache 'dotnet-home'
    $env:NUGET_PACKAGES = Join-Path $SilentBuildCache 'nuget'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:UPM_CACHE_ROOT = Join-Path $SilentBuildCache 'upm'
    $env:UPM_NPM_CACHE_PATH = Join-Path $SilentBuildCache 'upm/npm'
    $env:UPM_CACHE_PATH = Join-Path $SilentBuildCache 'upm/packages'
    $env:UNITY_ASSET_STORE_CACHE_PATH = Join-Path $SilentBuildCache 'asset-store'
    $env:XDG_CACHE_HOME = Join-Path $SilentBuildCache 'unity-cache'
    $env:UNITY_USER_DIR = Join-Path $SilentBuildCache 'unity-user'
    $env:UNITY_LOGS_DIR = Join-Path $SilentBuildCache 'unity-native-logs'
    foreach ($directory in @($env:TEMP,$env:DOTNET_CLI_HOME,$env:NUGET_PACKAGES,$env:UPM_CACHE_ROOT,$env:XDG_CACHE_HOME,$env:UNITY_USER_DIR,$env:UNITY_LOGS_DIR)) {
        $null = New-Item -ItemType Directory -Path $directory -Force
    }
}

function Initialize-SilentUnityCaches {
    # Unity recreates its Temp directory on startup; it already stays in the project.
    foreach ($name in 'Library','Logs','obj') {
        $link = Join-Path $SilentProjectRoot ('unity/'+$name)
        $target = Join-Path $SilentBuildCache ('unity/'+$name)
        $null = New-Item -ItemType Directory -Path $target -Force
        if (!(Test-Path -LiteralPath $link)) {
            $null = New-Item -ItemType Junction -Path $link -Target $target
        } else {
            $item = Get-Item -LiteralPath $link -Force
            if ($item.LinkType -ne 'Junction' -or [IO.Path]::GetFullPath([string](@($item.Target)[0])) -ne [IO.Path]::GetFullPath($target)) {
                throw "Unity cache already exists at a different location; preserve it and resolve explicitly: $link"
            }
        }
    }
}
