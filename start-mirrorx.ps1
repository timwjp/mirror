$ErrorActionPreference = 'Stop'
$services = @(
    @{ Directory = 'cloud-tryon'; Port = 4173 },
    @{ Directory = 'wardrobe'; Port = 4174 }
)
foreach ($service in $services) {
    $directory = Join-Path $PSScriptRoot $service.Directory
    if (-not (Test-Path -LiteralPath (Join-Path $directory 'node_modules'))) {
        throw "Missing dependencies in $directory. Run npm install there first."
    }
    if (Get-NetTCPConnection -LocalPort $service.Port -State Listen -ErrorAction SilentlyContinue) {
        throw "Port $($service.Port) is already in use. Stop the existing service before starting MirrorX."
    }
}
foreach ($service in $services) {
    $directory = Join-Path $PSScriptRoot $service.Directory
    $process = Start-Process -FilePath 'cmd.exe' -ArgumentList '/d', '/c', 'npm run dev' -WorkingDirectory $directory -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $directory 'mirrorx-server.log') -RedirectStandardError (Join-Path $directory 'mirrorx-server-error.log')
    Write-Host "$($service.Directory): http://localhost:$($service.Port) (launcher PID $($process.Id))"
}
Write-Host 'Unity: F9 = cloud try-on; F10 = AI wardrobe. Logs are saved in each service directory.'
