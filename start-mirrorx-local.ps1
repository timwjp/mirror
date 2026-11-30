[CmdletBinding()]
param(
    [string] $UnityEditor = (Join-Path $env:ProgramFiles 'Unity\Hub\Editor\2022.3.62f2\Editor\Unity.exe'),
    [switch] $OpenUnity
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'unity\MirrorX_MVP'
$native = Join-Path $PSScriptRoot 'mirrorx_skeleton_service\mirrorx_skeleton_service'
$binary = Join-Path $native 'x64\Release\mirrorx_skeleton_service.exe'
$source = Join-Path $native 'mirrorx_skeleton_service.cpp'
if (!(Test-Path -LiteralPath $binary -PathType Leaf) -or
    (Get-Item -LiteralPath $binary).LastWriteTimeUtc -lt (Get-Item -LiteralPath $source).LastWriteTimeUtc) {
    throw 'Run .\build-skeleton-service.ps1 before launching. See the migration guide.'
}
if ($OpenUnity -and !(Test-Path -LiteralPath $UnityEditor -PathType Leaf)) {
    throw "Unity 2022.3.62f2 was not found at $UnityEditor. Set -UnityEditor to its full path."
}
if ($OpenUnity -and (Test-Path -LiteralPath (Join-Path $project 'Temp\UnityLockfile'))) {
    throw 'The Unity project is already open. Run this script without -OpenUnity, then press Play in Unity.'
}
if (Get-NetTCPConnection -LocalPort 6001 -State Listen -ErrorAction SilentlyContinue) {
    throw 'Port 6001 is already in use. If the MirrorX capture service is running, open the Unity scene and press Play.'
}

$logs = Join-Path $project 'Logs'
New-Item -ItemType Directory -Path $logs -Force | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd_HHmmss_fff'
$stdout = Join-Path $logs "local_capture_$stamp.out.log"
$stderr = Join-Path $logs "local_capture_$stamp.err.log"
$orbbecBin = Join-Path $PSScriptRoot 'OrbbecSDK_K4A_Wrapper\bin'
$bodyBin = Join-Path $PSScriptRoot 'Azure Kinect Body Tracking SDK\sdk\windows-desktop\amd64\release\bin'
$captureOptions = @{
    FilePath = $binary
    WorkingDirectory = $bodyBin
    WindowStyle = 'Hidden'
    PassThru = $true
    RedirectStandardOutput = $stdout
    RedirectStandardError = $stderr
}
$previousPath = $env:Path
try {
    $env:Path = "$orbbecBin;$bodyBin;$previousPath"
    $capture = Start-Process @captureOptions
}
finally {
    $env:Path = $previousPath
}
try {
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    do {
        $capture.Refresh()
        if ($capture.HasExited) {
            $detail = (Get-Content -LiteralPath $stderr -Tail 8) -join ' '
            throw "Capture exited ($($capture.ExitCode)). $detail Log: $stderr"
        }
        if (Select-String -LiteralPath $stdout -SimpleMatch 'Waiting for Unity color client on TCP' -Quiet) {
            if ($OpenUnity) {
                $arguments = '-projectPath "{0}"' -f $project
                Start-Process -FilePath $UnityEditor -ArgumentList $arguments
            }
            Write-Host "Capture ready (PID $($capture.Id)). Stop it after use with: Stop-Process -Id $($capture.Id)"
            Write-Host 'In Unity, open Assets/Scenes/MirrorXMain.unity and press Play.'
            Write-Host "Capture logs: $stdout and $stderr"
            return
        }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Capture did not become ready within 45 seconds. Logs: $stdout and $stderr"
}
catch {
    if (!$capture.HasExited) { Stop-Process -Id $capture.Id -ErrorAction SilentlyContinue }
    throw
}

