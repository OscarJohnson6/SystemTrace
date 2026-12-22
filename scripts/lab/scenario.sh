#!/bin/bash
# Runs inside a lab container: records with SystemTrace while something goes wrong, then exports the recording.
# run.ps1 starts one container per scenario and checks the exported JSON.
st="/app/systemtrace --history-db /data/history.db"

# What this container really has, for run.ps1 to check. Asking the kernel, not trusting the docker flags.
echo "uid: $(id -u)"
grep -E "^(CapEff|CapBnd|NoNewPrivs):" /proc/self/status
echo "network routes: $(tail -n +2 /proc/net/route | wc -l)"

case "$1" in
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
    rm -f /data/filler ;;
esac

$st recording 1 -o /out/recording.json
echo "export exit code: $?"
