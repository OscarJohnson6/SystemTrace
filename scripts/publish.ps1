<#
.SYNOPSIS
    Builds SystemTrace for sharing: SystemTrace.exe (the app) and systemtrace-cli.exe (the command line),
    each a single self-contained file that runs on a PC without .NET installed, plus a zip of both.

.DESCRIPTION
    Self-contained: the .NET runtime is bundled inside each .exe, so the other PC needs nothing installed.
    Single file: everything (including SQLite's native library) is packed into the .exe and unpacked on first run.

    The files aren't code-signed yet, so Windows SmartScreen shows "Windows protected your PC" when they're run
    from a download: click "More info", then "Run anyway". Signing is the step that removes that.

.EXAMPLE
    ./scripts/publish.ps1
    Writes artifacts/SystemTrace-<version>-win-x64.zip.
#>
param(
    [string] $Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "artifacts/$Runtime"
$version = ([xml](Get-Content (Join-Path $root "Directory.Build.props"))).Project.PropertyGroup.Version

if (Test-Path $out) { Remove-Item -Recurse -Force $out }

$common = @(
    "-c", "Release",
    "-r", $Runtime,
    "--self-contained", "true",
    "-p:PublishSingleFile=true",
    "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:EnableCompressionInSingleFile=true",
    "-p:DebugType=none"
)

Write-Host "Publishing the desktop app..."
dotnet publish (Join-Path $root "src/SystemTrace.Desktop") @common -o (Join-Path $out "app")
if ($LASTEXITCODE -ne 0) { throw "Publishing the desktop app failed." }

Write-Host "Publishing the command-line tool..."
dotnet publish (Join-Path $root "src/SystemTrace.Cli") @common -o (Join-Path $out "cli")
if ($LASTEXITCODE -ne 0) { throw "Publishing the command-line tool failed." }

# One folder for the zip: both executables side by side, plus a short readme.
$package = Join-Path $out "SystemTrace"
New-Item -ItemType Directory -Force $package | Out-Null
Copy-Item (Join-Path $out "app/SystemTrace.exe") $package
# Windows file names ignore case, so "systemtrace.exe" would overwrite "SystemTrace.exe": the CLI gets its own name.
Copy-Item (Join-Path $out "cli/systemtrace.exe") (Join-Path $package "systemtrace-cli.exe")
@"
SystemTrace $version

SystemTrace.exe       the desktop app (double-click it)
systemtrace-cli.exe   the command-line tool (run "systemtrace-cli --help" in a terminal)

Nothing to install: both include everything they need. Their history is kept in
%LOCALAPPDATA%\SystemTrace, which "Manage data..." in the app can delete.

These files aren't code-signed yet, so Windows may say "Windows protected your PC".
Click "More info", then "Run anyway".
"@ | Set-Content (Join-Path $package "README.txt") -Encoding utf8

$zip = Join-Path (Join-Path $root "artifacts") "SystemTrace-$version-$Runtime.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path $package -DestinationPath $zip

# A checksum beside the zip, in the usual "hash  file name" format, so a download can be checked against it.
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path "$zip.sha256" -Value "$hash  $(Split-Path -Leaf $zip)" -Encoding ascii

Get-Item (Join-Path $package "*.exe"), $zip | ForEach-Object { "{0,-28} {1,8:N1} MB" -f $_.Name, ($_.Length / 1MB) }
Write-Host "SHA-256: $hash"
Write-Host "Done: $zip"
