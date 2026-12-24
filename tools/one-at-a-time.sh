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

lock=${HEAVY_WORK_LOCK:-/tmp/heavy-work-$(id -u).lock}
if ! flock --nonblock "$lock" true; then
    echo "Waiting for another build or test run on this machine to finish ($lock)." >&2
fi
# --close: a process the command leaves behind must not keep the lock.
exec flock --close "$lock" "$@"
