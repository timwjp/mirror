[CmdletBinding()]
param(
    [ValidateSet('Auto', 'Debug', 'Release')]
    [string] $Configuration = 'Auto',
    [string] $SdkRoot = $(if ($env:MIRRORX_SDK_ROOT) { $env:MIRRORX_SDK_ROOT } else { $PSScriptRoot }),
    [switch] $PairedFrames
)

$ErrorActionPreference = 'Stop'
$projectDir = Join-Path $PSScriptRoot 'mirrorx_skeleton_service\mirrorx_skeleton_service'
if ($Configuration -eq 'Auto') {
    $debug = Join-Path $projectDir 'x64\Debug\mirrorx_skeleton_service.exe'
    $release = Join-Path $projectDir 'x64\Release\mirrorx_skeleton_service.exe'
    $Configuration = if ((Test-Path -LiteralPath $release -PathType Leaf) -or
                         !(Test-Path -LiteralPath $debug -PathType Leaf)) { 'Release' } else { 'Debug' }
}
$exe = Join-Path $projectDir "x64\$Configuration\mirrorx_skeleton_service.exe"
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw "Capture service binary is missing. Run .\build-skeleton-service.ps1 -Configuration $Configuration first."
}

if (Get-Process -Name 'mirrorx_skeleton_service' -ErrorAction SilentlyContinue) {
    throw 'MirrorX capture service is already running. Use the existing instance or close it first.'
}
try {
    $existingListener = Get-NetTCPConnection -LocalPort 6001 -State Listen -ErrorAction SilentlyContinue
}
catch {
    $existingListener = $null
}
if ($existingListener) {
    throw 'TCP port 6001 is in use. Close the other capture process before starting MirrorX.'
}

$SdkRoot = (Resolve-Path -LiteralPath $SdkRoot).Path
$orbbecBin = Join-Path $SdkRoot 'OrbbecSDK_K4A_Wrapper\bin'
$bodyRelease = Join-Path $SdkRoot 'Azure Kinect Body Tracking SDK\sdk\windows-desktop\amd64\release'
# The 1.1.2 DirectML bundle avoids the CUDA 11 imports in the legacy ONNX Runtime.
$bodyBin = Join-Path $bodyRelease 'bin-directml-1.1.2'
if (!(Test-Path -LiteralPath $bodyBin -PathType Container)) {
    $bodyBin = Join-Path $bodyRelease 'bin'
}
$requiredRuntimeFiles = @(
    (Join-Path $orbbecBin 'k4a.dll'),
    (Join-Path $orbbecBin 'OrbbecSDK.dll'),
    (Join-Path $orbbecBin 'depthengine_2_0.dll'),
    (Join-Path $bodyBin 'k4abt.dll'),
    (Join-Path $bodyBin 'onnxruntime.dll'),
    (Join-Path $bodyBin 'directml.dll'),
    (Join-Path $bodyBin 'dnn_model_2_0_op11.onnx')
)
foreach ($path in $requiredRuntimeFiles) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Missing SDK runtime file: $path"
    }
}

$previousPath = $env:Path
# The tracker locates its default model from the Body Tracking SDK directory.
Push-Location -LiteralPath $bodyBin
try {
    $env:Path = "$orbbecBin;$bodyBin;$previousPath"
    Write-Host "Body tracking runtime: $bodyBin"
    Write-Host 'MirrorX capture: TCP 127.0.0.1:6001, UDP 127.0.0.1:5005. Use Ctrl+C to stop.'
    if ($PairedFrames) { & $exe --paired-frames }
    else { & $exe }
    if ($LASTEXITCODE -ne 0) {
        throw "Capture service exited with code $LASTEXITCODE. Check the native output and camera connection above."
    }
}
finally {
    $env:Path = $previousPath
    Pop-Location
}

