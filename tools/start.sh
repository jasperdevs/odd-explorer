#!/usr/bin/env bash
# Starts OddExplorer with a folder of its own for all data, looks whether it is still there, and tells it to quit.
#   tools/start.sh <program>
set -u
program=$1
data=$(mktemp -d)
"$program" --data "$data" --background & pid=$!
sleep 8
failed=0
kill -0 $pid 2>/dev/null || { echo "It did not stay open."; failed=1; }
if [ $failed = 0 ]; then
    "$program" --data "$data" --quit
    for _ in 1 2 3 4 5 6 7 8 9 10; do kill -0 $pid 2>/dev/null || break; sleep 1; done
    if kill -0 $pid 2>/dev/null; then echo "It did not quit when told to."; kill -9 $pid; failed=1; fi
fi
cat "$data"/logs/* 2>/dev/null
[ $failed = 0 ] && echo "It started and quit."
exit $failed
