#!/bin/bash
# Runs a command once no other build or test run on this machine holds the lock, so that two of them never compete for
# the same few cores and memory:
#   tools/one-at-a-time.sh dotnet test tests/Plate.Web.Tests --filter "FullyQualifiedName~FeedbackTests"
# The lock belongs to the user, not to the checkout: worktrees share it, and so can other repositories, by taking the same
# file. It is released when the command ends, however it ends. Prints a line when it has to wait.
set -euo pipefail

[ $# -gt 0 ] || { echo "Usage: $0 <command> [arguments]" >&2; exit 2; }

# A run inside a run (check.sh starts tests that start check.sh) would wait for itself. macOS has no flock.
if [ -n "${HEAVY_WORK_LOCKED:-}" ] || ! command -v flock > /dev/null; then
    exec "$@"
fi

export HEAVY_WORK_LOCKED=1
# Build servers outlive the build that started them and keep hundreds of megabytes.
export MSBUILDDISABLENODEREUSE=1 UseSharedCompilation=false

# Not in /tmp: systemd deletes files there after ten days, and taking the lock doesn't make the file any newer.
lock=${HEAVY_WORK_LOCK:-${XDG_CACHE_HOME:-$HOME/.cache}/heavy-work.lock}
mkdir -p "$(dirname "$lock")"
exec 9>> "$lock"

child=""
stopped=false
early=false
run=$$-$EPOCHSECONDS

# Prints the processes of this run. They carry its id in their environment, so this also finds those whose parent has
# already ended.
# shellcheck disable=SC2317,SC2329  # called by stop
processes() {
    { grep -lsz "^HEAVY_WORK_RUN=$run\$" /proc/[0-9]*/environ || true; } | cut -d / -f 3
}

# A timeout or `kill` often reaches only this script. Passing the signal on to the command alone isn't enough: check.sh
# would end at once and leave its `dotnet test` running. Ctrl-C has already reached all of them, so INT isn't repeated.
# shellcheck disable=SC2317,SC2329  # called by the traps
stop() {
    local pids
    stopped=true
    # The command is only just being started: the line after its start stops it.
    [ -n "$child" ] || { early=true; return 0; }
    [ "$1" != INT ] || return 0
    mapfile -t pids < <(processes)
    # In its first moment the command doesn't carry the id yet.
    [[ " ${pids[*]} " == *" $child "* ]] || pids+=("$child")
    kill -s "$1" "${pids[@]}" 2> /dev/null || true
}

if ! flock --nonblock 9; then
    echo "Waiting for another build or test run on this machine to finish ($lock)." >&2
    # In the background, because bash handles a signal only once a foreground command has ended.
    flock 9 &
    waiting=$!
    trap 'kill "$waiting" 2> /dev/null || true; exit 143' TERM
    trap 'kill "$waiting" 2> /dev/null || true; exit 129' HUP
    trap 'kill "$waiting" 2> /dev/null || true; exit 130' INT
    wait "$waiting"
fi

trap 'stop TERM' TERM
trap 'stop HUP' HUP
trap 'stop INT' INT
# Without 9>&-, a process the command leaves behind would keep the lock. Bash gives a background command an empty stdin
# and makes it ignore Ctrl-C; the rest of the line undoes that.
(trap - INT QUIT TERM HUP; export HEAVY_WORK_RUN=$run; exec "$@") <&0 9>&- &
child=$!
[ "$early" = false ] || stop TERM

# A signal interrupts `wait`, so wait until the command has really ended.
while true; do
    status=0
    wait "$child" || status=$?
    kill -0 "$child" 2> /dev/null || break
done

# After a signal, whatever the command had started may still be cleaning up. Give it half a minute. A second Ctrl-C must
# not end this wait: it would reach `sleep` too.
trap '' TERM HUP INT
if [ "$stopped" = true ]; then
    for _ in {1..300}; do
        [ -n "$(processes)" ] || break
        sleep 0.1
    done
fi
exit "$status"
