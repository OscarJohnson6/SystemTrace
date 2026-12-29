<#
.SYNOPSIS
    Opens SystemTrace's window on Linux, shown in your browser, without a Linux computer.

.DESCRIPTION
    Needs Docker Desktop running and the .NET SDK. The container has a made-up system log (crashes, a full memory, a
    failing drive), so there is something to see. Its history is thrown away with it. The page is reachable only from this
    PC. What the window shows about hardware is Docker's virtual machine, not a real computer.

.EXAMPLE
    ./scripts/lab/window.ps1
    Then open http://localhost:6080/vnc.html?autoconnect=1&resize=scale
.EXAMPLE
    ./scripts/lab/window.ps1 -Stop
#>
param([switch] $Stop, [int] $Port = 6080)

$ErrorActionPreference = "Stop"
$name = "systemtrace-window"
if (docker ps -aq --filter "name=^$name$") { docker rm -f $name | Out-Null }
if ($Stop) { Write-Host "Stopped."; return }

$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$build = Join-Path $root "artifacts/lab-window"
if (Test-Path $build) { Remove-Item -Recurse -Force $build }
New-Item -ItemType Directory -Force $build | Out-Null

Write-Host "Building (the first time takes a few minutes)..."
dotnet publish (Join-Path $root "src/SystemTrace.Desktop") -c Release -r linux-x64 --self-contained false -o (Join-Path $build "app") | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Publishing the app failed." }
Copy-Item (Join-Path $PSScriptRoot "Dockerfile.window") (Join-Path $build "Dockerfile")
[IO.File]::WriteAllText((Join-Path $build "scenario.sh"), [IO.File]::ReadAllText((Join-Path $PSScriptRoot "scenario.sh")).Replace("`r", ""))
docker build -q -t systemtrace-window $build | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Building the image failed. Is Docker Desktop running?" }

docker run -d --name $name --cap-drop ALL --security-opt no-new-privileges --cpus 4 --memory 2g -p "127.0.0.1:${Port}:6080" systemtrace-window window | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Starting the container failed." }
Start-Sleep -Seconds 6
docker logs $name
Write-Host "Open http://localhost:$Port/vnc.html?autoconnect=1&resize=scale"
Write-Host "Stop it with: ./scripts/lab/window.ps1 -Stop"
