<#
.SYNOPSIS
    Opens SystemTrace's window on Linux, shown in your browser, without a Linux desktop.

.DESCRIPTION
    Needs Docker Desktop running and the .NET SDK. Reachable only from this PC.

    Without -Remote, the app runs in the container with a made-up system log (a crash, full memory, a failing drive), so
    there is something to see. What it shows about hardware is Docker's virtual machine, not a real computer.

    With -Remote, the app runs on another Linux computer, such as a Raspberry Pi without a desktop, and shows that
    computer's own data. The container is then only its screen, reached through the SSH connection. It copies the app to
    ~/systemtrace-window there and changes nothing else; its history stays in that folder.

.EXAMPLE
    ./scripts/lab/window.ps1
.EXAMPLE
    ./scripts/lab/window.ps1 -Remote user@raspberrypi
    Press Ctrl+C to end it.
.EXAMPLE
    ./scripts/lab/window.ps1 -Stop
#>
param([switch] $Stop, [string] $Remote, [string] $Key, [string] $Runtime = "linux-arm64", [int] $Port = 6080)

$ErrorActionPreference = "Stop"
$name = "systemtrace-window"
if (docker ps -aq --filter "name=^$name$") { docker rm -f $name | Out-Null }
if ($Stop) { Write-Host "Stopped."; return }

$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$build = Join-Path $root "artifacts/lab-window"
if (Test-Path $build) { Remove-Item -Recurse -Force $build }
New-Item -ItemType Directory -Force $build | Out-Null

Write-Host "Building (the first time takes a few minutes)..."
$desktop = Join-Path $root "src/SystemTrace.Desktop"
dotnet publish $desktop -c Release -r linux-x64 --self-contained false -o (Join-Path $build "app") | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Publishing the app failed." }
Copy-Item (Join-Path $PSScriptRoot "Dockerfile.window") (Join-Path $build "Dockerfile")
[IO.File]::WriteAllText((Join-Path $build "scenario.sh"), [IO.File]::ReadAllText((Join-Path $PSScriptRoot "scenario.sh")).Replace("`r", ""))
docker build -q -t systemtrace-window $build | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Building the image failed. Is Docker Desktop running?" }

# The second port is the container's screen, for a remote app. Like the page, it's open to this PC only.
$screen = $Port + 1
$scenario = if ($Remote) { "screen" } else { "window" }
docker run -d --name $name --cap-drop ALL --security-opt no-new-privileges --memory 2g `
    -p "127.0.0.1:${Port}:6080" -p "127.0.0.1:${screen}:6001" systemtrace-window $scenario | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Starting the container failed." }
Start-Sleep -Seconds 5
Write-Host "Open http://localhost:$Port/vnc.html?autoconnect=1&resize=scale"
if (-not $Remote) { Write-Host "Stop it with: ./scripts/lab/window.ps1 -Stop"; return }

$app = Join-Path $build "remote"
dotnet publish $desktop -c Release -r $Runtime --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o $app | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Publishing the app for $Runtime failed." }
$login = if ($Key) { @("-i", $Key, "-o", "IdentitiesOnly=yes") } else { @() }
ssh @login $Remote "mkdir -p ~/systemtrace-window"
if ($LASTEXITCODE -ne 0) { throw "Can't connect to $Remote." }
scp -q @login (Join-Path $app "SystemTrace") "${Remote}:systemtrace-window/SystemTrace.new"
if ($LASTEXITCODE -ne 0) { throw "Copying the app failed." }

# "-tt" ends the app there when this connection ends. Display 20 is port 6020 there, sent back here through the connection.
Write-Host "Running on $Remote. Press Ctrl+C to end it."
ssh @login -tt -o ExitOnForwardFailure=yes -R "127.0.0.1:6020:127.0.0.1:${screen}" $Remote `
    "cd ~/systemtrace-window && mv SystemTrace.new SystemTrace && chmod +x SystemTrace && DISPLAY=127.0.0.1:20 DOTNET_BUNDLE_EXTRACT_BASE_DIR=`$PWD/net ./SystemTrace --history-db `$PWD/history.db"
