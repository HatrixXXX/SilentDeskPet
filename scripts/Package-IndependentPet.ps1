#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$ProjectRoot,
    [string]$BuildDirectory,
    [string]$OutputDirectory,
    [string]$DotnetPath = $(if($env:SILENT_DOTNET){$env:SILENT_DOTNET}else{$env:SILENT_DOTNET_EXE}),
    [switch]$SkipArchive,
    [switch]$IncludeSource,
    [switch]$ValidateOnly
)
$ErrorActionPreference='Stop'
if(!$ProjectRoot){$ProjectRoot=Join-Path $PSScriptRoot '..'}
$project=(Resolve-Path -LiteralPath $ProjectRoot).Path
if(!$BuildDirectory){$BuildDirectory=Join-Path $project 'Builds/Windows'}
$build=[IO.Path]::GetFullPath($BuildDirectory)
if(!$OutputDirectory){$OutputDirectory=Join-Path $project 'Builds/SilentDeskPet-v1.0.0-Windows-x64'}
$output=[IO.Path]::GetFullPath($OutputDirectory)
if($output -eq $build -or $output.StartsWith($build+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or $output.StartsWith((Join-Path $project 'unity')+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Output must be separate from the build input and Unity source.'}
$layout=Join-Path $project 'scripts/independent/player-files.txt'
foreach($relative in Get-Content -LiteralPath $layout){
    $file=Get-Item -LiteralPath (Join-Path $build $relative) -ErrorAction SilentlyContinue
    if(!$file -or $file.PSIsContainer -or $file.Length -eq 0){throw "Actual Unity build file is missing or empty: $relative. Build the player before packaging."}
}
if((Get-Content -LiteralPath (Join-Path $build '.silentdeskpet-build-managed') -Raw).Trim() -ne 'SilentDeskPet.FixedVrm.Generated.v2'){throw 'The standalone Windows player build marker does not match.'}
$qSource=Join-Path $project 'unity/Assets/StreamingAssets/QMotion'
$qRuntime=Join-Path $build 'SilentDeskPet_Data/StreamingAssets/QMotion'
if((Test-Path -LiteralPath $qSource) -or (Test-Path -LiteralPath $qRuntime)){
    $index=Join-Path $qRuntime 'index.json'
    if((Get-FileHash -LiteralPath $index).Hash -ne (Get-FileHash -LiteralPath (Join-Path $qSource 'index.json')).Hash){throw 'Q motion index differs between the source and the player.'}
    $catalog=Get-Content -LiteralPath $index -Raw | ConvertFrom-Json
    $vrm=Join-Path $project 'unity/Assets/SilentDeskPet/Source/Silent.vrm'
    if((Get-FileHash -LiteralPath $vrm).Hash -ne $catalog.modelSha256){throw 'Q motion library is for a different character.'}
    $resources=Join-Path $project 'unity/Assets/SilentDeskPet/Resources'
    $cloth=Get-Content -Raw -LiteralPath (Join-Path $resources 'QCloth.json') | ConvertFrom-Json
    if($cloth.modelSha256 -ne $catalog.modelSha256){throw 'Q cloth and motion sources do not match.'}
    $eyes=Get-Content -Raw -LiteralPath (Join-Path $resources 'QEyeOffset.json') | ConvertFrom-Json
    if($eyes.modelSha256 -ne $catalog.modelSha256){throw 'Q eye calibration and character sources do not match.'}
    $head=[IO.File]::OpenRead((Join-Path $resources 'QHeadContact.bytes'))
    try{
        $reader=[IO.BinaryReader]::new($head)
        if($reader.ReadUInt32() -ne 0x31444851 -or [BitConverter]::ToString($reader.ReadBytes(32)).Replace('-','') -ne $catalog.modelSha256){throw 'Q head contact field and motion sources do not match.'}
    }finally{$head.Dispose()}
    foreach($entry in $catalog.actions){
        if($entry.file -ne ($entry.id+'.qmotion') -or $entry.id -notmatch '^action\.\d+$'){throw 'Unexpected Q track name.'}
        foreach($folder in $qRuntime,$qSource){
            if((Get-FileHash -LiteralPath (Join-Path $folder $entry.file)).Hash -ne $entry.sha256){throw "Q track checksum mismatch: $($entry.id)"}
        }
    }
    $transitionSource=Join-Path $project 'unity/Assets/StreamingAssets/QTransitions'
    $transitionRuntime=Join-Path $build 'SilentDeskPet_Data/StreamingAssets/QTransitions'
    foreach($name in 'index.json','support.json','locomotion.json'){
        $sourcePath=Join-Path $transitionSource $name
        $runtimePath=Join-Path $transitionRuntime $name
        if((Get-FileHash -LiteralPath $sourcePath).Hash -ne (Get-FileHash -LiteralPath $runtimePath).Hash){throw "Q transition metadata differs between the source and the player: $name"}
        $metadata=Get-Content -LiteralPath $sourcePath -Raw | ConvertFrom-Json
        if($metadata.modelSha256 -ne $catalog.modelSha256){throw "Q transition metadata is for a different character: $name"}
    }
    $transitions=Get-Content -LiteralPath (Join-Path $transitionSource 'index.json') -Raw | ConvertFrom-Json
    if(($transitions.bones -join '|') -cne ($catalog.bones -join '|')){throw 'Q transition bone order differs from the motion library.'}
    $requiredTransitions=@('stand-sit','sit-stand') | ForEach-Object {'transition.'+$_}
    if(Compare-Object $requiredTransitions @($transitions.actions.id)){throw 'Q transition library does not contain the required posture changes.'}
    foreach($entry in $transitions.actions){
        if($entry.file -cne ($entry.id+'.qmotion') -or $entry.id -cnotmatch '^transition\.[a-z]+-[a-z]+$'){throw 'Unexpected Q transition track name.'}
        foreach($folder in $transitionSource,$transitionRuntime){
            if((Get-FileHash -LiteralPath (Join-Path $folder $entry.file)).Hash -ne $entry.sha256){throw "Q transition checksum mismatch: $($entry.id)"}
        }
    }
}
foreach($name in 'SilentDeskPet.exe','UnityPlayer.dll'){
    $stream=[IO.File]::OpenRead((Join-Path $build $name))
    try{if($stream.Length -lt 512 -or $stream.ReadByte() -ne 77 -or $stream.ReadByte() -ne 90){throw "Not a Windows executable: $name"}}finally{$stream.Dispose()}
}
if(@(Get-ChildItem -LiteralPath $build -File -Recurse | Where-Object {$_.Name -match '(?i)^(cublas|cudart|llama|undreamai)|\.gguf$' -or $_.FullName -match '(?i)[\\/](UserData|CustomDances|Mods)[\\/]'}).Count){throw 'The build includes user data or excluded AI/mod resources.'}
$licenseFiles = @(
    'MateEngine-LICENSE.md', 'UniVRM-MToon-LICENSE.txt', 'UniGLTF-LICENSE.md',
    'UniWinC-LICENSE.md', 'NAudio-LICENSE.txt', 'UI-Font-LICENSE.txt', 'UI-Font-NOTICE.txt'
)
$requiredFiles = @(
    'unity/Assets/SilentDeskPet/Source/Silent.vrm'
    'unity/Assets/SilentDeskPet/Source/AppIcon.png'
    'unity/Assets/SilentDeskPet/Runtime/Presentation/Localization.cs'
    'unity/Assets/SilentDeskPet/Runtime/Presentation/LocalizationText.cs'
    'unity/Packages/com.vrmc.vrm/LICENSE-UniVRM.txt'
    'unity/Packages/com.vrmc.gltf/LICENSE.md'
    'unity/Packages/com.kirurobo.uniwinc/LICENSE.md'
    'scripts/independent/Launcher.cs'
    'scripts/independent/Launcher.manifest'
    'scripts/independent/AppIcon.ico'
    'scripts/Package-IndependentPet.ps1'
    'scripts/run-unity.ps1'
    'scripts/install-toolchain.ps1'
    'scripts/DevelopmentPaths.ps1'
    'scripts/Fetch-UnityEditor.ps1'
    'scripts/export-silent-actions.py'
    'docs/USAGE.md'
    'docs/BUILD.md'
    'LICENSE'
    'NOTICE.md'
    'global.json'
) + @($licenseFiles | ForEach-Object {"licenses/$_"})
foreach($relative in $requiredFiles){
    if(!(Test-Path -LiteralPath (Join-Path $project $relative) -PathType Leaf)){throw "Required source or notice missing: $relative"}
}
if($ValidateOnly){Write-Output 'Standalone build inputs are present and structurally valid. No package was written.';return}
if(Test-Path -LiteralPath $output){throw "Output already exists; choose a new output directory: $output"}
if(!$SkipArchive -and (Test-Path -LiteralPath ($output+'.zip'))){throw 'Output archive already exists.'}

function Copy-Tree([string]$source,[string]$destination,[switch]$RuntimeFiles){
    $null=New-Item -ItemType Directory -Path $destination -Force
    foreach($item in Get-ChildItem -LiteralPath $source -Force){
        if($item.Name -in @('Library','Temp','Logs','UserSettings','Builds','UserData','obj','bin','__pycache__','.git','.tools','.cache','.tmp','.silentdeskpet-build-managed') -or $item.Name -like '*_BackUpThisFolder_ButDontShipItWithYourGame' -or $item.Name -like '*_BurstDebugInformation_DoNotShip'){continue}
        if($item.Name -like 'TempVerify*' -or $item.Extension -in @('.blend1','.blend2')){continue}
        if($RuntimeFiles -and $item.Extension -in @('.pdb','.mdb','.log','.tmp')){continue}
        if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Refusing linked source entry: $($item.FullName)"}
        $target=Join-Path $destination $item.Name
        if($item.PSIsContainer){Copy-Tree $item.FullName $target -RuntimeFiles:$RuntimeFiles}else{Copy-Item -LiteralPath $item.FullName -Destination $target}
    }
}
function Write-Utf8([string]$path,[string]$text){[IO.File]::WriteAllText($path,$text,[Text.UTF8Encoding]::new($false))}
function Compile-Launcher([string]$target){
    $framework=Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
    $refs='mscorlib','System','System.Core','System.Windows.Forms','System.Web.Extensions','System.Drawing' | ForEach-Object {'/reference:'+(Join-Path $framework ($_+'.dll'))}
    $source=@((Join-Path $project 'scripts/independent/Launcher.cs'),(Join-Path $project 'unity/Assets/SilentDeskPet/Runtime/Presentation/Localization.cs'),(Join-Path $project 'unity/Assets/SilentDeskPet/Runtime/Presentation/LocalizationText.cs'))
    $compilerArguments=@('/nologo','/noconfig','/nostdlib+','/target:winexe','/platform:anycpu','/optimize+','/deterministic+','/langversion:9.0',('/win32icon:' + (Join-Path $project 'scripts/independent/AppIcon.ico')),('/win32manifest:' + (Join-Path $project 'scripts/independent/Launcher.manifest')),('/resource:'+$layout+',player-files.txt'),('/out:'+$target))+@($refs)+$source
    $version=(Get-Content -LiteralPath (Join-Path $project 'global.json') -Raw|ConvertFrom-Json).sdk.version
    $dotnet=if($DotnetPath){[IO.Path]::GetFullPath($DotnetPath)}else{Join-Path $project '.tools/dotnet/dotnet.exe'}
    if(!$DotnetPath -and !(Test-Path -LiteralPath $dotnet)){
        $systemDotnet=Get-Command dotnet.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if($systemDotnet){$dotnet=$systemDotnet.Source}
    }
    $csc=Join-Path (Split-Path -Parent $dotnet) ('sdk/'+$version+'/Roslyn/bincore/csc.dll')
    if($DotnetPath -and (!(Test-Path -LiteralPath $dotnet) -or !(Test-Path -LiteralPath $csc))){throw 'DotnetPath must point to an installation containing the pinned .NET SDK.'}
    if((Test-Path -LiteralPath $dotnet) -and (Test-Path -LiteralPath $csc)){& $dotnet $csc @compilerArguments}
    else{
        $csc="${env:ProgramFiles(x86)}/Microsoft Visual Studio/18/BuildTools/MSBuild/Current/Bin/Roslyn/csc.exe"
        if(!(Test-Path -LiteralPath $csc)){$csc="${env:ProgramFiles(x86)}/Microsoft Visual Studio/2019/Community/MSBuild/Current/Bin/Roslyn/csc.exe"}
        if(!(Test-Path -LiteralPath $csc)){throw 'Install the pinned .NET SDK before compiling the launcher.'}
        & $csc @compilerArguments
    }
    if($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $target)){throw 'Independent launcher compilation failed.'}
}

$cache=Join-Path $project '.cache/independent-package'
$null=New-Item -ItemType Directory -Path $cache -Force
$env:TEMP=Join-Path $cache 'temp'
$env:TMP=$env:TEMP
$null=New-Item -ItemType Directory -Path $env:TEMP -Force
$env:DOTNET_CLI_HOME=Join-Path $cache 'dotnet-home';$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1';$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false';$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$null=New-Item -ItemType Directory -Path $output
Copy-Tree $build (Join-Path $output 'Runtime') -RuntimeFiles
Write-Utf8 (Join-Path $output '.silentdeskpet-portable') 'SilentDeskPet.Independent.v1'
Compile-Launcher (Join-Path $output '启动桌宠.exe')

# App-local VC++ runtime from an installed redistributable, never a whole toolchain.
$redistRoots=@("${env:ProgramFiles(x86)}/Microsoft Visual Studio/18/BuildTools/VC/Redist/MSVC","${env:ProgramFiles(x86)}/Microsoft Visual Studio/2019/Community/VC/Redist/MSVC")
$crt=$null
foreach($base in $redistRoots){if(!(Test-Path -LiteralPath $base)){continue};$crt=Get-ChildItem -LiteralPath $base -Directory | Sort-Object Name -Descending | ForEach-Object { $x64=Join-Path $_.FullName 'x64';if(Test-Path -LiteralPath $x64){Get-ChildItem -LiteralPath $x64 -Directory -Filter 'Microsoft.VC*.CRT'}} | Select-Object -First 1;if($crt){break}}
if(!$crt){throw 'App-local Visual C++ redistributable files are unavailable.'}
Get-ChildItem -LiteralPath $crt.FullName -File -Filter '*.dll' | Copy-Item -Destination (Join-Path $output 'Runtime')

$license=Join-Path $output 'Licenses';$null=New-Item -ItemType Directory -Path $license
foreach($name in $licenseFiles){
    Copy-Item -LiteralPath (Join-Path $project "licenses/$name") -Destination $license
}
Copy-Item -LiteralPath (Join-Path $project 'NOTICE.md') -Destination $license
$fontLicenses=@(Get-ChildItem -LiteralPath (Join-Path $project 'unity/Assets') -Recurse -File | Where-Object {$_.Name -match '(?i)^(OFL|FONT-LICENSE)(\.txt|\.md)?$'})
for($i=0;$i -lt $fontLicenses.Count;$i++){Copy-Item -LiteralPath $fontLicenses[$i].FullName -Destination (Join-Path $license ('Font-'+$i+'-'+$fontLicenses[$i].Name))}
Get-ChildItem -LiteralPath $build -File -Recurse | Where-Object {$_.Name -match '(?i)^ThirdPartyNotices\.(txt|md)$'} | ForEach-Object {Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $license ('Unity-'+$_.Name)) -Force}

if($IncludeSource){
    $source=Join-Path $output 'Source'
    $null=New-Item -ItemType Directory -Path $source
    foreach($relative in 'unity/Assets','unity/Packages','unity/ProjectSettings','models','model-tools','scripts','docs','licenses'){
        Copy-Tree (Join-Path $project $relative) (Join-Path $source $relative)
    }
    foreach($name in 'README.md','LICENSE','NOTICE.md','global.json','.gitignore'){
        Copy-Item -LiteralPath (Join-Path $project $name) -Destination $source
    }
}
Copy-Item -LiteralPath (Join-Path $project 'docs/USAGE.md') -Destination (Join-Path $output '使用说明.md')

$evidence=$cache
$files=@(Get-ChildItem -LiteralPath $output -Recurse -File | ForEach-Object {[pscustomobject]@{path=[IO.Path]::GetRelativePath($output,$_.FullName).Replace('\','/');bytes=$_.Length;sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}})
$report=[ordered]@{createdUtc=[DateTime]::UtcNow.ToString('O');playerBuild=$build;output=$output;runtimeBytes=(Get-ChildItem -LiteralPath (Join-Path $output 'Runtime') -Recurse -File|Measure-Object Length -Sum).Sum;totalBytes=($files|Measure-Object bytes -Sum).Sum;files=$files;runtimeExecution='not checked by this packaging script'}
Write-Utf8 (Join-Path $evidence 'manifest.json') ($report|ConvertTo-Json -Depth 7)
if(!$SkipArchive){
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($output,($output+'.zip'),[IO.Compression.CompressionLevel]::Optimal,$true)
    $zip=[IO.Compression.ZipFile]::OpenRead($output+'.zip')
    try{if(@($zip.Entries|Where-Object {$_.FullName -match '(?i)[\\/](UserData|Library|\.git)[\\/]'}).Count){throw 'Private or generated directories entered the archive.'}}finally{$zip.Dispose()}
    Write-Output ('Archive created: '+$output+'.zip')
}
Write-Output ('Portable player directory prepared: '+$output)
