@echo off
setlocal EnableExtensions DisableDelayedExpansion

set "buildOnly="
if /i "%~1"=="--build-only" set "buildOnly=1"
if not "%~1"=="" if not defined buildOnly (
    echo Usage: Start-MirrorX.cmd [--build-only]
    exit /b 2
)

for %%I in ("%~dp0.") do set "root=%%~fI"
set "native=%root%\mirrorx_skeleton_service\mirrorx_skeleton_service"
set "project=%native%\mirrorx_skeleton_service.vcxproj"
set "capture=%native%\x64\Release\mirrorx_skeleton_service.exe"
set "logDir=%root%\_build_logs"
set "log=%logDir%\msbuild_Release_x64.txt"

if not exist "%project%" (
    echo [Error] Put Start-MirrorX.cmd in the extracted MirrorX folder.
    echo Missing project: "%project%"
    goto failed
)

if not defined MIRRORX_SDK_ROOT set "MIRRORX_SDK_ROOT=%root%"
set "orbbec=%MIRRORX_SDK_ROOT%\OrbbecSDK_K4A_Wrapper"
set "kinect=%MIRRORX_SDK_ROOT%\Azure Kinect Body Tracking SDK\sdk"
set "bodyBin=%kinect%\windows-desktop\amd64\release\bin"
for %%F in (
    "%orbbec%\include\k4a\k4a.h"
    "%orbbec%\lib\k4a.lib"
    "%kinect%\include\k4abt.h"
    "%kinect%\windows-desktop\amd64\release\lib\k4abt.lib"
) do if not exist "%%~F" (
    echo [Error] Missing SDK file: "%%~F"
    goto failed
)

set "msbuild="
set "vsInstaller=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer"
if exist "%vsInstaller%\vswhere.exe" (
    pushd "%vsInstaller%"
    if not errorlevel 1 (
        for /f "delims=" %%I in ('.\vswhere.exe -latest -products * -requires Microsoft.Component.MSBuild Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find MSBuild\**\Bin\amd64\MSBuild.exe') do if not defined msbuild set "msbuild=%%I"
        popd
    )
)
if not defined msbuild (
    for /f "delims=" %%I in ('where.exe MSBuild.exe 2^>nul') do if not defined msbuild set "msbuild=%%I"
)
if not defined msbuild (
    echo [Error] MSBuild is missing. In Visual Studio Installer, install Desktop development with C++, MSVC v145, and the Windows SDK.
    goto failed
)

if not exist "%logDir%\." mkdir "%logDir%"
if not exist "%logDir%\." (
    echo [Error] Cannot create "%logDir%". Use a writable project folder.
    goto failed
)
echo [1/2] Building the MirrorX camera service ^(Release x64^)...
"%msbuild%" "%project%" /t:Build /p:Configuration=Release /p:Platform=x64 /m /nologo /v:minimal "/flp:LogFile=%log%;Verbosity=normal"
if errorlevel 1 (
    echo [Error] Build failed. Log: "%log%"
    echo For MSB8020, install the MSVC v145 x64/x86 toolset in Visual Studio Installer.
    goto failed
)
if not exist "%capture%" (
    echo [Error] Build did not produce "%capture%".
    goto failed
)
if defined buildOnly (
    echo Build succeeded: "%capture%"
    exit /b 0
)

for %%F in (
    "%orbbec%\bin\k4a.dll"
    "%orbbec%\bin\OrbbecSDK.dll"
    "%orbbec%\bin\depthengine_2_0.dll"
    "%bodyBin%\k4abt.dll"
    "%bodyBin%\onnxruntime.dll"
    "%bodyBin%\directml.dll"
    "%bodyBin%\dnn_model_2_0_op11.onnx"
) do if not exist "%%~F" (
    echo [Error] Missing runtime file: "%%~F"
    goto failed
)

echo [2/2] Starting the camera service. Keep this window open.
echo In Unity, open Assets\Scenes\MirrorXMain.unity and click Play.
echo Press Ctrl+C here to stop the service.
set "PATH=%orbbec%\bin;%bodyBin%;%PATH%"
pushd "%bodyBin%"
if errorlevel 1 goto failed
"%capture%"
set "result=%errorlevel%"
popd
if not "%result%"=="0" (
    echo [Error] Camera service exited with code %result%. See the native output above.
    goto failed
)
exit /b 0

:failed
if not defined buildOnly pause
exit /b 1
