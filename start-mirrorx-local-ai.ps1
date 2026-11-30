[CmdletBinding()]
param(
    [ValidateSet(20, 30, 50)]
    [int] $Steps = 20,
    [int] $Seed = 42
)

$ErrorActionPreference = 'Stop'
$service = Join-Path $PSScriptRoot 'local-ai'
$python = Join-Path $service '.venv\Scripts\python.exe'
if (!(Test-Path -LiteralPath $python -PathType Leaf)) {
    throw 'Run .\setup-mirrorx-local-ai.ps1 once before starting local AI.'
}
& $python (Join-Path $service 'server.py') --steps $Steps --seed $Seed
if ($LASTEXITCODE -ne 0) { throw "MirrorX local AI exited with code $LASTEXITCODE." }
