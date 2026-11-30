[CmdletBinding()]
param(
    [ValidateSet('3.10', '3.11', '3.12')]
    [string] $PythonVersion = '3.11'
)

$ErrorActionPreference = 'Stop'
$service = Join-Path $PSScriptRoot 'local-ai'
$venv = Join-Path $service '.venv'
$python = Join-Path $venv 'Scripts\python.exe'
$requirements = Join-Path $service 'requirements.txt'
$vendor = Join-Path $service 'vendor'
$source = Join-Path $vendor 'fashn-vton-1.5'
$sourceCommit = '7c0f10af3f91ad4048fe9729c470a13ef905d25a'

if (!(Test-Path -LiteralPath $python -PathType Leaf)) {
    if (!(Get-Command py -ErrorAction SilentlyContinue)) {
        throw 'Install 64-bit Python 3.11 with the Windows py launcher, then rerun setup.'
    }
    & py "-$PythonVersion" -m venv $venv
    if ($LASTEXITCODE -ne 0) {
        throw "Unable to create the environment. Check that 64-bit Python $PythonVersion is installed."
    }
}

& $python -m pip install 'torch==2.8.0' 'torchvision==0.23.0' --index-url 'https://download.pytorch.org/whl/cu128'
if ($LASTEXITCODE -ne 0) { throw 'PyTorch CUDA wheel installation failed.' }

# The previous setup installed the headless wheel. Both wheels install cv2,
# so remove both copies if they coexist and let requirements reinstall contrib.
$existingPackages = & $python -m pip list --format=json
if ($LASTEXITCODE -ne 0) { throw 'Could not inspect the local AI environment.' }
$opencvPackages = @($existingPackages | ConvertFrom-Json | Where-Object {
    $_.name -in 'opencv-python-headless', 'opencv-contrib-python'
})
if ($opencvPackages.name -contains 'opencv-python-headless') {
    & $python -m pip uninstall --yes @($opencvPackages.name)
    if ($LASTEXITCODE -ne 0) { throw 'Could not migrate OpenCV in the local AI environment.' }
}

& $python -m pip install -r $requirements
if ($LASTEXITCODE -ne 0) { throw 'Local AI dependency installation failed.' }

if (!(Test-Path -LiteralPath $source -PathType Container)) {
    New-Item -ItemType Directory -Path $vendor -Force | Out-Null
    $archive = Join-Path $vendor "fashn-$sourceCommit.zip"
    $url = "https://codeload.github.com/fashn-AI/fashn-vton-1.5/zip/$sourceCommit"
    $expanded = Join-Path $vendor "fashn-vton-1.5-$sourceCommit"
    Invoke-WebRequest -Uri $url -OutFile $archive
    Expand-Archive -LiteralPath $archive -DestinationPath $vendor -Force
    if (!(Test-Path -LiteralPath (Join-Path $expanded 'src\fashn_vton\__init__.py') -PathType Leaf)) {
        throw 'The FASHN source archive did not contain its expected package.'
    }
    Rename-Item -LiteralPath $expanded -NewName 'fashn-vton-1.5'
}
& $python (Join-Path $service 'fashn_flat_lay.py') --prepare-upstream $source
if ($LASTEXITCODE -ne 0) { throw 'Preparation of the FASHN flat-lay runtime failed.' }

& $python (Join-Path $service 'download_models.py')
if ($LASTEXITCODE -ne 0) { throw 'Download of local model weights failed. Rerun setup to resume.' }

New-Item -ItemType Directory -Path (Join-Path $service 'garments') -Force | Out-Null

Write-Host 'MirrorX local AI setup finished. Run .\start-mirrorx-local-ai.ps1 to start offline inference.'
