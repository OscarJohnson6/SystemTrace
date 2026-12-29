<#
.SYNOPSIS
    The instability lab: runs SystemTrace inside Linux containers that are broken on purpose, and checks that it
    reports what really happened.

.DESCRIPTION
    Needs Docker Desktop running and the .NET SDK. All scenarios run at the same time and take about half a minute.
    Every container runs as an ordinary user with no Linux capabilities, no network, no folders of this PC (except two
    read-only files for "lies") and a CPU limit, and is removed afterwards. The lab checks all of that from inside
    each container, so a test can't pass because of rights a real user wouldn't have. All have a memory limit too, except "lies": with one, SystemTrace would read the limit instead of the broken file being tested.

    Containers share one Linux kernel, so this can't imitate failing hardware or a kernel crash; that needs a
    virtual machine.

.EXAMPLE
    ./scripts/lab/run.ps1
.EXAMPLE
    ./scripts/lab/run.ps1 -Scenario oom,killed
    Runs two scenarios. The exported recordings are kept in artifacts/lab/out.
#>
param(
    [ValidateSet("journal", "drive", "calm", "cpu", "memory", "oom", "lies", "killed", "diskfull", "denied", "stranger")]
    [string[]] $Scenario = @("journal", "drive", "calm", "cpu", "memory", "oom", "lies", "killed", "diskfull", "denied", "stranger")
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$build = Join-Path $root "artifacts/lab"
$out = Join-Path $build "out"
if (Test-Path $build) { Remove-Item -Recurse -Force $build }
New-Item -ItemType Directory -Force $out | Out-Null

function Write-UnixFile([string] $path, [string] $text) {
    [IO.File]::WriteAllText($path, $text.Replace("`r", ""))
}

Write-Host "Building the lab image..."
dotnet publish (Join-Path $root "src/SystemTrace.Cli") -c Release -r linux-x64 --self-contained false -o (Join-Path $build "app") | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Publishing the CLI failed." }
Copy-Item (Join-Path $PSScriptRoot "Dockerfile") $build
Write-UnixFile (Join-Path $build "scenario.sh") ([IO.File]::ReadAllText((Join-Path $PSScriptRoot "scenario.sh")))
docker build -q -t systemtrace-lab $build | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Building the image failed. Is Docker Desktop running?" }

# For "lies": a memory size that isn't a number, more available memory than could exist, and a cut-off disk line.
$badMemory = Join-Path $build "bad-meminfo"
$badDisks = Join-Path $build "bad-diskstats"
Write-UnixFile $badMemory "MemTotal:       banana kB`nMemAvailable:   99999999999999 kB`n"
Write-UnixFile $badDisks "   8       0 sda 12 garbage`n   8      16 sdb`n"

# Only containers this run creates are ever stopped or removed.
$run = [Guid]::NewGuid().ToString("N").Substring(0, 8)
$containers = [ordered]@{}
$failures = 0

function Assert([string] $name, [string] $what, [bool] $passed, [string] $saw) {
    if ($passed) {
        Write-Host ("  PASS  {0,-9} {1} ({2})" -f $name, $what, $saw) -ForegroundColor Green
    } else {
        Write-Host ("  FAIL  {0,-9} {1} ({2})" -f $name, $what, $saw) -ForegroundColor Red
        $script:failures++
    }
}

try {
    foreach ($name in $Scenario) {
        $limits = @("--network", "none", "--cap-drop", "ALL", "--security-opt", "no-new-privileges", "--cpus", "2", "--pids-limit", "200")
        switch ($name) {
            "memory" { $limits += @("--memory", "256m", "--memory-swap", "256m") }
            "oom" { $limits += @("--memory", "256m", "--memory-swap", "256m") }
            "lies" { $limits += @("-v", "${badMemory}:/proc/meminfo:ro", "-v", "${badDisks}:/proc/diskstats:ro") }
            "diskfull" { $limits += @("--memory", "512m", "--tmpfs", "/data:size=1m,mode=1777") }
            default { $limits += @("--memory", "512m") }
        }

        $containers[$name] = "systemtrace-lab-$run-$name"
        docker run -d --name $containers[$name] @limits systemtrace-lab $name | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Starting '$name' failed." }
        if ($name -eq "stranger") {
            docker exec -d --user stranger -w /tmp $containers[$name] stress-ng --quiet --hdd 1 --hdd-bytes 32M --timeout 20 | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "Starting the other user's program failed." }
        }
    }

    Write-Host "Running $($Scenario -join ', ')..."
    # A hang is a failure too, so don't wait forever.
    $deadline = (Get-Date).AddSeconds(60)
    while ((docker ps -q --filter "name=systemtrace-lab-$run") -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 1 }

    foreach ($name in $Scenario) {
        $container = $containers[$name]
        $file = Join-Path $out "$name.json"
        $running = (docker inspect -f "{{.State.Running}}" $container) -eq "true"
        $log = (cmd /c "docker logs $container 2>&1") -join "`n"
        Write-UnixFile (Join-Path $out "$name.log") $log
        Assert $name "finishes" (-not $running) $(if ($running) { "still running after 60 s" } else { "done" })

        # The isolation itself: without this, a check could pass only because the container had more rights than a user.
        $isolated = $log -match "(?m)^uid: 5001\s*$" -and $log -match "CapEff:\s+0+\s" -and $log -match "CapBnd:\s+0+\s" `
            -and $log -match "NoNewPrivs:\s+1" -and $log -match "network routes: 0"
        Assert $name "runs without special rights" $isolated "ordinary user, no capabilities, no network"
        Assert $name "never crashes" ($log -notmatch "Unhandled exception") "no unhandled exception"
        $mounts = @((docker inspect -f "{{range .Mounts}}{{.Destination}}:{{.RW}} {{end}}" $container).Trim() -split " " | Where-Object { $_ })
        $expected = if ($name -eq "lies") { @("/proc/diskstats:false", "/proc/meminfo:false") } else { @() }
        Assert $name "sees only the expected folders" ((($mounts | Sort-Object) -join " ") -eq ($expected -join " ")) "from this PC: $(if ($mounts) { $mounts -join ', ' } else { 'none' })"

        if ($name -eq "denied") {
            Assert $name "refuses, with the reason" ($log -match "Recording (failed|stopped early): \S+" -and $log -match "record exit code: 1" -and $log -notmatch "Recorded \d+ samples, [1-9]") `
                (($log -split "`n" | Select-String "Recording (stopped|failed)|record exit") -join "; ")
            continue
        }

        if ($name -eq "journal") {
            foreach ($f in "events", "again") { cmd /c "docker cp ${container}:/out/$f.json `"$(Join-Path $out "$f.json")`" >nul 2>&1" }
            $e = Get-Content -Raw (Join-Path $out "events.json") | ConvertFrom-Json
            $again = Get-Content -Raw (Join-Path $out "again.json") | ConvertFrom-Json
            $groups = @{}
            foreach ($g in $e.analysis.eventGroups) { $groups["$($g.kind) $($g.subject)"] = $g.count }
            $seen = ($groups.Keys | Sort-Object | ForEach-Object { "$_ x$($groups[$_])" }) -join ", "
            Assert $name "finds the one start without a shutdown" (@($e.analysis.crashes).Count -eq 1) "crashes: $(@($e.analysis.crashes).Count)"
            Assert $name "finds each problem once, and nothing else" ($seen -eq "applicationCrash viewer x1, diskError sdb x2, outOfMemory hungry x1, serviceFailure demo x1") $seen
            $counts = { param($x) "$(@($x.analysis.crashes).Count) $(($x.analysis.eventGroups | Sort-Object kind | ForEach-Object { $_.count }) -join ' ')" }
            Assert $name "counts nothing twice when read again" ((& $counts $e) -eq (& $counts $again)) (& $counts $again)
            Assert $name "names the running kernel exactly" ($log -match "kernel version matches") "same as uname -r"
            Assert $name "explains them" ($log -match "The drive sdb had 2 errors" -and $log -match "Memory ran out once") "drive and memory"
            Assert $name "mentions the other errors too" ($log -match "2 other kinds of errors") "2 other kinds: the crash and the service"
            Assert $name "connects the kernel update to the crash" ($log -match "Installed in the week before: linux-image-demo") "linux-image-demo"
            $denied, $none = ($log -split "== not allowed")[1] -split "== no log"
            Assert $name "says when it may not read the log" ($denied -match "systemd-journal group" -and $denied -notmatch "No problems found") "says who can allow it"
            Assert $name "says when there is no log" ($none -match "no systemd journal" -and $none -notmatch "No problems found") "no systemd journal"
            continue
        }

        if ($name -eq "drive") {
            cmd /c "docker cp ${container}:/out/events.json `"$(Join-Path $out "drive-events.json")`" >nul 2>&1"
            $groups = @((Get-Content -Raw (Join-Path $out "drive-events.json") | ConvertFrom-Json).analysis.eventGroups)
            $seen = ($groups | ForEach-Object { "$($_.kind) $($_.subject) x$($_.count)" }) -join ", "
            $first = [regex]::Match($log, "(?m)^1 problem since .*:\s+(.+)$").Groups[1].Value.Trim()
            $shown = ($log -split "== still shown")[1] -split "== read-only"
            Assert $name "calls it a drive error, not something else" ($groups.Count -gt 0 -and @($groups | Where-Object { $_.kind -ne "diskError" -or $_.subject -notlike "mmcblk0*" }).Count -eq 0) $seen
            Assert $name "makes it all one problem" ($first -match "^The drive mmcblk0 had 96 errors .*look at this first") $first
            Assert $name "says what the drive did" ($log -match "it stopped responding" -and $log -match "switched it to read-only" -and $log -match "went off without shutting down once") "stopped responding, read-only, went off"
            Assert $name "gives advice for a card" ($log -match "Test the card" -and $log -notmatch "smartctl") "test the card, no smartctl"
            Assert $name "says to back up" ($log -match "Back up anything important first") "back up first"
            Assert $name "doesn't blame the power supply" ($log -notmatch "power supply couldn't keep up") "no low-power problem"
            Assert $name "still shows it from a read-only drive" ($shown[0] -match "Nothing can be saved to" -and $shown[0] -match "The drive mmcblk0 had 96 errors" -and $shown[0] -match "problems exit code: 0" -and $shown[0] -match "report exit code: 0") "with a notice, and exports a report"
            $readOnly = ($log -split "== read-only")[1]
            Assert $name "says when it can't save anymore" ($readOnly -match "Recording failed: Can't open the history" -and $readOnly -match "record exit code: 1") `
                (($readOnly -split "`n" | Select-String "Recording failed|record exit") -join "; ")
            continue
        }

        cmd /c "docker cp ${container}:/out/recording.json `"$file`" >nul 2>&1"
        if (-not (Test-Path $file)) {
            Assert $name "exports a recording" $false "see artifacts/lab/out/$name.log"
            continue
        }

        $r = Get-Content -Raw $file | ConvertFrom-Json
        $metric = @{}
        foreach ($m in $r.metrics) { $metric[$m.name] = $m }
        $kills = $metric["memory.oom_kills"]
        $memory = $metric["memory.used_percent"]
        $programs = @($r.programs | ForEach-Object { $_.name })

        switch ($name) {
            "calm" {
                Assert $name "reports no kills" ($null -ne $kills -and $kills.max -eq 0) "kills: $($kills.max)"
                Assert $name "memory stays low" ($memory.max -lt 50) "peak $($memory.max)%"
                Assert $name "ends cleanly" $r.recording.stoppedCleanly "stoppedCleanly: $($r.recording.stoppedCleanly)"
            }
            "cpu" {
                $busiest = $r.programs | Sort-Object averageCpuPercent -Descending | Select-Object -First 1
                Assert $name "names the program using the CPU" ($busiest.name -like "stress-ng*") "busiest: $($busiest.name), $($busiest.averageCpuPercent)%"
            }
            "memory" {
                Assert $name "sees memory nearly full" ($memory.max -ge 75 -and $memory.max -le 100) "peak $($memory.max)% of the 256 MB limit"
                Assert $name "reports no kills" ($kills.max -eq 0) "kills: $($kills.max)"
            }
            "oom" {
                Assert $name "reports the kill" ($kills.max -ge 1) "kills: $($kills.max)"
                Assert $name "keeps recording afterwards" $r.recording.stoppedCleanly "stoppedCleanly: $($r.recording.stoppedCleanly)"
            }
            "stranger" {
                # Its disk use must be unknown (null), not 0, while this user's own programs still have a figure.
                $other = $r.programs | Where-Object { $_.name -like "stress-ng*" -and $_.averageCpuPercent -gt 0 } | Select-Object -First 1
                $own = $r.programs | Where-Object { $_.name -eq "systemtrace" } | Select-Object -First 1
                Assert $name "sees the other user's program" ($null -ne $other) "$($other.name), $($other.averageCpuPercent)% CPU"
                Assert $name "says its disk use is unknown" ($null -ne $other -and $null -eq $other.averageDiskBytesPerSecond) "disk: $(if ($null -eq $other.averageDiskBytesPerSecond) { 'unknown' } else { $other.averageDiskBytesPerSecond })"
                Assert $name "still measures its own disk use" ($null -ne $own.averageDiskBytesPerSecond) "disk: $($own.averageDiskBytesPerSecond)"
            }
            "lies" {
                Assert $name "really had broken files" ($log -match "banana" -and $log -match "garbage") "banana, garbage"
                $disks = @($metric.Keys | Where-Object { $_ -like "disk.*" })
                Assert $name "leaves broken memory out" ($null -eq $memory) "memory: $(if ($memory) { "$($memory.max)%" } else { 'left out' })"
                Assert $name "leaves broken disks out" ($disks.Count -eq 0) "disk metrics: $($disks.Count)"
                Assert $name "still records the CPU" ($null -ne $metric["cpu.total.utilization_percent"]) "present"
            }
            "killed" {
                $kept = if ($log -match "(\d+) samples and") { [int]$Matches[1] } else { 0 }
                Assert $name "keeps what was saved" ($kept -ge 8) "$kept samples survived"
                Assert $name "marks it as not stopped cleanly" ($r.recording.stoppedCleanly -eq $false) "stoppedCleanly: $($r.recording.stoppedCleanly)"
            }
            "diskfull" {
                Assert $name "still shows what's known" ($log -match "Nothing can be saved to" -and $log -match "problems exit code: 0") "with a notice that nothing is saved"
                Assert $name "says why it stopped" ($log -match "Recording (stopped early|failed): .*full" -and $log -match "record exit code: 1") (($log -split "`n" | Select-String "Recording (stopped|failed)|record exit") -join "; ")
            }
        }
    }
}
finally {
    foreach ($container in $containers.Values) { cmd /c "docker rm -f $container >nul 2>&1" }
}

Write-Host ""
if ($failures -gt 0) { throw "$failures check(s) failed. Recordings and logs are in artifacts/lab/out." }
Write-Host "All checks passed. The recordings are in artifacts/lab/out."
