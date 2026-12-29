#!/bin/bash
# Runs inside a lab container: records with SystemTrace while something goes wrong, then exports the recording.
# run.ps1 starts one container per scenario and checks the exported JSON.
st="/app/systemtrace --history-db /data/history.db"

# What this container really has, for run.ps1 to check. Asking the kernel, not trusting the docker flags.
echo "uid: $(id -u)"
grep -E "^(CapEff|CapBnd|NoNewPrivs):" /proc/self/status
echo "network routes: $(tail -n +2 /proc/net/route | wc -l)"

# One made-up journal record: seconds ago, seconds since that start, which start, then its fields.
record() {
  printf '__REALTIME_TIMESTAMP=%s000000\n__MONOTONIC_TIMESTAMP=%s000000\n_BOOT_ID=%s\n' $(($(date +%s) - $1)) "$2" "$3"
  shift 3; printf '%s\n' "$@" ""
}
kernel() { record "$1" "$2" "$3" _TRANSPORT=kernel PRIORITY=3 "MESSAGE=$4"; }

# Three starts: the first just stops, as in a power cut, the second shuts down properly, the third is now.
made_up_log() {
  local a=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa b=bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb c=cccccccccccccccccccccccccccccccc
  kernel 90000 1 $a "Linux version 6.12"
  record 89999 2 $a _TRANSPORT=journal PRIORITY=6 MESSAGE_ID=d93fb3c9c24d451a97cea615ce59c00b "MESSAGE=Journal stopped" # Every start does this once.
  kernel 80000 9999 $a "sd 0:0:0:0: [sda] Attached SCSI disk"
  kernel 79000 1 $b "Linux version 6.12"
  record 70001 8999 $b _TRANSPORT=journal PRIORITY=6 UNIT=umount.target "MESSAGE=Reached target umount.target - Unmount All Filesystems."
  record 70000 9000 $b _TRANSPORT=journal PRIORITY=6 MESSAGE_ID=d93fb3c9c24d451a97cea615ce59c00b "MESSAGE=Journal stopped"
  kernel 60000 1 $c "Linux version 6.12"
  kernel 50000 10000 $c "Out of memory: Killed process 812 (hungry) total-vm:812kB, anon-rss:1kB, file-rss:0kB"
  kernel 40000 20000 $c "I/O error, dev sdb, sector 2048 op 0x0:(READ) flags 0x0 phys_seg 1 prio class 2"
  kernel 39999 20001 $c "I/O error, dev sdb, sector 4096 op 0x0:(READ) flags 0x0 phys_seg 1 prio class 2"
  kernel 39000 21000 $c "I/O error, dev sr0, sector 0 op 0x0:(READ) flags 0x0 phys_seg 1 prio class 2"
  kernel 30000 30000 $c "viewer[77]: segfault at 0 ip 0000558 sp 00007ff error 4 in viewer[5581+1000]"
  record 29999 30001 $c _TRANSPORT=journal PRIORITY=2 MESSAGE_ID=fc2e22bc6ee647b6b90729ab34a250b1 COREDUMP_COMM=viewer COREDUMP_PID=77 COREDUMP_SIGNAL_NAME=SIGSEGV "MESSAGE=Process 77 (viewer) of user 1 dumped core."
  record 20000 40000 $c _TRANSPORT=journal PRIORITY=4 MESSAGE_ID=d9b373ed55a64feb8242e02dbe79a49c UNIT=demo.service UNIT_RESULT=exit-code "MESSAGE=demo.service: Failed with result 'exit-code'."
  record 10000 50000 $c _TRANSPORT=syslog PRIORITY=3 "MESSAGE=Out of memory: Killed process 1 (liar)" # Not from the kernel.
}

# A memory card failing, in the order a real one did: read errors, a restart, then no answer, a failed write, and the file
# system switching itself to read-only. The numbers are made up. Mounting read-only first is what every healthy start does.
failing_drive_log() {
  local a=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa b=bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb i
  kernel 90000 1 $a "Linux version 6.12"
  for i in $(seq 1 79); do kernel $((80000 - i * 43)) $((10000 + i * 43)) $a "I/O error, dev mmcblk0, sector $((1000000 + i * 977)) op 0x0:(READ) flags 0x80700 phys_seg 1 prio class 2"; done
  kernel 60000 1 $b "Linux version 6.12"
  kernel 59998 3 $b "EXT4-fs (mmcblk0p2): mounted filesystem 00000000-0000-0000-0000-000000000000 ro with ordered data mode. Quota mode: none."
  kernel 59940 61 $b "EXT4-fs (mmcblk0p2): re-mounted 00000000-0000-0000-0000-000000000000 r/w. Quota mode: none."
  for i in 1 2 3; do kernel $((59870 - i * 10)) $((131 + i * 10)) $b "mmc0: Card stuck being busy! __mmc_poll_for_busy"; done
  kernel 59741 260 $b "mmc0: recovery failed!"
  kernel 59740 261 $b "I/O error, dev mmcblk0, sector 2222222 op 0x1:(WRITE) flags 0x9800 phys_seg 3 prio class 2"
  kernel 59740 261 $b "Aborting journal on device mmcblk0p2-8."
  kernel 59739 262 $b "EXT4-fs error (device mmcblk0p2): ext4_journal_check_start:87: comm demo: Detected aborted journal"
  kernel 59739 262 $b "EXT4-fs (mmcblk0p2): Remounting filesystem read-only"
  for i in $(seq 1 10); do kernel $((59700 - i * 9)) $((301 + i * 9)) $b "I/O error, dev mmcblk0, sector $((3333333 + i * 811)) op 0x0:(READ) flags 0x80700 phys_seg 1 prio class 2"; done
}

# A screen that exists only in memory, and the web page that shows it.
screen() {
  Xvfb :1 -screen 0 1440x900x24 "$@" 2> /dev/null &
  sleep 1; openbox 2> /dev/null & x11vnc -display :1 -forever -shared -nopw -localhost -quiet > /dev/null 2>&1 &
  websockify --web /usr/share/novnc 6080 localhost:5900 > /dev/null 2>&1 &
}

case "$1" in
  journal) # Made-up logs, read by the real journalctl.
    log=/var/log/journal/0123456789abcdef0123456789abcdef/system.journal
    made_up_log | /usr/lib/systemd/systemd-journal-remote -o $log - 2>&1
    echo "$(date -d '-100000 seconds' '+%F %T') upgrade linux-image-demo:amd64 6.11 6.12" > /var/log/dpkg.log
    $st events --since 7d --json > /out/events.json; echo "events exit code: $?"
    $st events --since 7d --json > /out/again.json # A second look must not count anything twice.
    $st info | grep -qE "^Kernel: +$(uname -r | sed 's/[+.]/\\&/g')$" && echo "kernel version matches"
    $st problems --since 7d
    $st changes --since 7d
    chmod 000 $log # From here on this user may not read it.
    echo "== not allowed"; /app/systemtrace --history-db /data/other.db problems
    rm $log
    echo "== no log"; /app/systemtrace --history-db /data/third.db problems
    exit ;;

  drive) # The drive SystemTrace itself is on fails. It must recognize that, and say so when it can't save anymore.
    failing_drive_log | /usr/lib/systemd/systemd-journal-remote -o /var/log/journal/0123456789abcdef0123456789abcdef/system.journal - 2>&1
    $st events --since 7d --json > /out/events.json
    $st problems --since 7d
    chmod 400 /data/history.db; chmod 500 /data # As far as this user can tell, the drive is read-only now.
    echo "== still shown"; $st problems --since 7d; echo "problems exit code: $?"
    $st report -o /out/report.json > /dev/null 2>&1; echo "report exit code: $?"
    echo "== read-only"; $st record --seconds 4; echo "record exit code: $?"
    exit ;;

  screen) # Only the screen, for an app that runs on another computer. window.ps1 opens it to this PC alone.
    screen -listen tcp -ac; wait; exit ;;

  window) # The desktop app, for window.ps1. Close the window and it opens again; the container keeps running.
    made_up_log | /usr/lib/systemd/systemd-journal-remote -o /var/log/journal/0123456789abcdef0123456789abcdef/system.journal - 2>&1
    echo "$(date -d '-100000 seconds' '+%F %T') upgrade linux-image-demo:amd64 6.11 6.12" > /var/log/dpkg.log
    screen -nolisten tcp
    while true; do /app/SystemTrace --history-db /data/history.db; echo "The app closed (exit code $?)."; sleep 2; done ;;

  calm)   # Nothing wrong. Whatever the other scenarios report has to be absent here.
    $st record --seconds 14 ;;

  cpu)    # Two workers at full speed.
    stress-ng --quiet --cpu 2 --timeout 20 &
    $st record --seconds 14 ;;

  memory) # Hold 170 MB in a container limited to 256 MB: tight, but nothing gets killed.
    stress-ng --quiet --vm 1 --vm-bytes 170M --vm-keep --timeout 20 &
    $st record --seconds 14 ;;

  oom)    # A program that asks for memory forever. The kernel kills it at the container's limit.
    (sleep 4; tail /dev/zero) &
    $st record --seconds 14 ;;

  denied) # The history folder belongs to root. SystemTrace must say so and fail, not claim it recorded.
    /app/systemtrace --history-db /locked/history.db record --seconds 4
    echo "record exit code: $?"
    exit ;;

  stranger) # run.ps1 starts a program as another user, writing to disk. Linux hides its disk use from this user.
    $st record --seconds 14 ;;

  lies)   # run.ps1 replaced /proc/meminfo and /proc/diskstats with broken files. SystemTrace must leave those readings out.
    grep MemTotal /proc/meminfo; head -1 /proc/diskstats # Proof that the broken files are really in place.
    $st record --seconds 6 ;;

  killed) # The recorder dies without warning, as in a power cut. What was already saved must survive.
    $st record &
    sleep 14
    kill -KILL $! ;;

  diskfull) # /data is only 1 MB and gets filled while recording. SystemTrace must say so, not hang or claim success.
    (sleep 4; head -c 5M /dev/zero > /data/filler 2>/dev/null) &
    $st record --seconds 14
    echo "record exit code: $?"
    echo "== still shown"; $st problems; echo "problems exit code: $?" # The file opens; only saving fails.
    rm -f /data/filler ;;
esac

$st recording 1 -o /out/recording.json
echo "export exit code: $?"
