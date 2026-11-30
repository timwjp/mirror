[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release',
    [string] $SdkRoot = $(if ($env:MIRRORX_SDK_ROOT) { $env:MIRRORX_SDK_ROOT } else { $PSScriptRoot }),
    [switch] $Rebuild
)

$ErrorActionPreference = 'Stop'
$projectDir = Join-Path $PSScriptRoot 'mirrorx_skeleton_service\mirrorx_skeleton_service'
$project = Join-Path $projectDir 'mirrorx_skeleton_service.vcxproj'
if (!(Test-Path -LiteralPath $project -PathType Leaf)) {
    throw "Missing native project: $project"
}
$SdkRoot = (Resolve-Path -LiteralPath $SdkRoot).Path
$requiredSdkFiles = @(
    'OrbbecSDK_K4A_Wrapper\include\k4a\k4a.h',
    'OrbbecSDK_K4A_Wrapper\lib\k4a.lib',
    'Azure Kinect Body Tracking SDK\sdk\include\k4abt.h',
    'Azure Kinect Body Tracking SDK\sdk\windows-desktop\amd64\release\lib\k4abt.lib'
)
foreach ($relativePath in $requiredSdkFiles) {
    $sdkFile = Join-Path $SdkRoot $relativePath
    if (!(Test-Path -LiteralPath $sdkFile -PathType Leaf)) {
        throw "Missing SDK file: $sdkFile"
    }
}

$msbuild = (Get-Command 'MSBuild.exe' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (!$msbuild -and ${env:ProgramFiles(x86)}) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere -PathType Leaf) {
        $vswhereArguments = @(
            '-latest', '-products', '*', '-requires', 'Microsoft.Component.MSBuild',
            'Microsoft.VisualStudio.Component.VC.Tools.x86.x64', '-find', 'MSBuild\**\Bin\amd64\MSBuild.exe'
        )
        $msbuild = & $vswhere @vswhereArguments | Select-Object -First 1
    }
}
if (!$msbuild) {
    throw 'Install Visual Studio or Build Tools with Desktop development with C++, Windows SDK, and the v145 C++ toolset.'
}

$target = if ($Rebuild) { 'Rebuild' } else { 'Build' }
$logDir = Join-Path $PSScriptRoot '_build_logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd_HHmmss_fff'
$log = Join-Path $logDir ('msbuild_{0}_x64_{1}.txt' -f $Configuration, $stamp)

Write-Host "Building $Configuration|x64 with SDKs at $SdkRoot"
$arguments = @(
    $project,
    "/t:$target",
    "/p:Configuration=$Configuration",
    '/p:Platform=x64',
    "/p:MirrorXSdkRoot=$SdkRoot",
    '/m',
    '/v:minimal',
    '/nologo',
    "/flp:LogFile=$log;Verbosity=normal"
)
& $msbuild @arguments
if ($LASTEXITCODE -ne 0) {
    throw "MSBuild exited with code $LASTEXITCODE. See $log"
}

$exe = Join-Path $projectDir "x64\$Configuration\mirrorx_skeleton_service.exe"
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw "Build completed without the expected executable: $exe"
}
Write-Host "Built: $exe"
Write-Host "Start the capture service with .\run-skeleton-service.ps1 -Configuration $Configuration"

