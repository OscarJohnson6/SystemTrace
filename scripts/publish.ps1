<#
.SYNOPSIS
    Builds SystemTrace for sharing: the app and the command line, each a single self-contained file that runs without
    .NET installed, packed together. A zip for Windows, a .tar.gz for Linux.

.DESCRIPTION
    Self-contained: the .NET runtime is bundled inside each file, so the other PC needs nothing installed.
    Single file: everything (including SQLite's native library) is packed into it and unpacked on first run.

    The Windows files aren't code-signed yet, so Windows SmartScreen shows "Windows protected your PC" when they're run
    from a download: click "More info", then "Run anyway". Signing is the step that removes that.

.EXAMPLE
    ./scripts/publish.ps1
    Writes artifacts/SystemTrace-<version>-win-x64.zip.
.EXAMPLE
    ./scripts/publish.ps1 -Runtime linux-arm64
    Writes artifacts/SystemTrace-<version>-linux-arm64.tar.gz, for a Raspberry Pi. linux-x64 is for ordinary PCs.
#>
param(
    [ValidateSet("win-x64", "linux-x64", "linux-arm64")]
    [string] $Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "artifacts/$Runtime"
$version = ([xml](Get-Content (Join-Path $root "Directory.Build.props"))).Project.PropertyGroup.Version
$windows = $Runtime -like "win-*"
$suffix = if ($windows) { ".exe" } else { "" }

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

# One folder for the package: both programs side by side, plus a short readme.
$package = Join-Path $out "SystemTrace"
New-Item -ItemType Directory -Force $package | Out-Null
Copy-Item (Join-Path $out "app/SystemTrace$suffix") $package
# Windows file names ignore case, so "systemtrace.exe" would overwrite "SystemTrace.exe": the CLI gets its own name.
Copy-Item (Join-Path $out "cli/systemtrace$suffix") (Join-Path $package "systemtrace-cli$suffix")

if ($windows) {
    $readme = @"
SystemTrace $version

SystemTrace.exe       the desktop app (double-click it)
systemtrace-cli.exe   the command-line tool (run "systemtrace-cli --help" in a terminal)

Nothing to install: both include everything they need. Their history is kept in
%LOCALAPPDATA%\SystemTrace, which "Settings..." in the app can delete.

These files aren't code-signed yet, so Windows may say "Windows protected your PC".
Click "More info", then "Run anyway".
"@
} else {
    $readme = @"
SystemTrace $version

./SystemTrace             the desktop app
./systemtrace-cli         the command-line tool, also without a desktop (try "./systemtrace-cli problems")

Nothing to install: both include everything they need. The window also needs the X11 and
font libraries every Linux desktop has. The history is kept in ~/.local/share/SystemTrace,
which "Settings..." in the app can delete.

Linux support is new. Crash file analysis is only on Windows.
"@
}

$extension = if ($windows) { "zip" } else { "tar.gz" }
$archive = Join-Path (Join-Path $root "artifacts") "SystemTrace-$version-$Runtime.$extension"
if (Test-Path $archive) { Remove-Item $archive }
if ($windows) {
    $readme | Set-Content (Join-Path $package "README.txt") -Encoding utf8
    Compress-Archive -Path $package -DestinationPath $archive
} else {
    [IO.File]::WriteAllText((Join-Path $package "README.txt"), $readme.Replace("`r", "") + "`n")
    # Windows doesn't know "may be run as a program", so a list tells tar which files are; otherwise Linux refuses to start them.
    $list = @("#mtree", "SystemTrace type=dir mode=0755 uid=0 gid=0")
    foreach ($file in @(@("SystemTrace", "0755"), @("systemtrace-cli", "0755"), @("README.txt", "0644"))) {
        $list += "SystemTrace/$($file[0]) type=file mode=$($file[1]) uid=0 gid=0 contents=SystemTrace/$($file[0])"
    }
    [IO.File]::WriteAllText((Join-Path $out "files.mtree"), ($list -join "`n") + "`n")
    # Windows' own tar by its full path: Git brings another one that can't read such a list.
    & (Join-Path $env:SystemRoot "System32/tar.exe") -czf $archive -C $out "@files.mtree"
    if ($LASTEXITCODE -ne 0) { throw "Packing failed." }
}

# A checksum beside the package, in the usual "hash  file name" format, so a download can be checked against it.
$hash = (Get-FileHash $archive -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$archive.sha256", "$hash  $(Split-Path -Leaf $archive)`n")

Get-Item (Join-Path $package "*ystem*race*"), $archive | ForEach-Object { "{0,-40} {1,8:N1} MB" -f $_.Name, ($_.Length / 1MB) }
Write-Host "SHA-256: $hash"
Write-Host "Done: $archive"
