#!/usr/bin/env bash
# Starts the packaged OddExplorer as somebody new would, uses it, and takes pictures of what it shows. For Actions, on a
# machine without anybody's files.
#
#   scripts/try.sh <program> <folder for the pictures>
set -euo pipefail

program=$(realpath "$1")
here=$(cd "$(dirname "$0")" && pwd)
mkdir -p "$2"
out=$(realpath "$2")
if [ "$(uname)" = Darwin ]; then
    settings="$HOME/Library/Application Support/OddExplorer"
    look() { sleep "$2"; screencapture -x "$out/$1.png"; }
else
    settings=${XDG_CONFIG_HOME:-$HOME/.config}/OddExplorer
    look() { sleep "$2"; import -window root "$out/$1.png"; }
fi
if [ -e "$settings/settings.json" ]; then
    echo "OddExplorer is already in use here: $settings" >&2
    exit 1
fi

run() { "$program" "$@" >> "$out/app.log" 2>&1 & }
fail() { echo "$1" >&2; cat "$out/app.log" "$settings"/logs/* >&2 2>/dev/null; exit 1; }
alive() { pgrep -x OddExplorer > /dev/null || fail "OddExplorer closed: $1"; }
quit() {
    "$program" --quit >> "$out/app.log" 2>&1 || true
    for _ in $(seq 1 20); do pgrep -x OddExplorer > /dev/null || return 0; sleep 0.5; done
    fail "OddExplorer did not quit."
}

run
look 1-first-start 12
alive "at the first start"
quit

"$here/files.sh" "$HOME/Files"
mkdir -p "$settings"
echo "{\"HasSetUp\":true,\"WriteDiagnosticLogs\":true,\"StayOpen\":true,\"Folders\":[\"$HOME/Files\"],\"ContentFolders\":[\"$HOME/Files/Documents\"]}" > "$settings/settings.json"
run --background
sleep 6
alive "with settings"
ps -o rss= -p "$(pgrep -x OddExplorer | head -1)" | awk '{printf "Memory when idle: %d MB\n", $1/1024}'
run "$HOME/Files/Documents/Taxes"
look 2-folder 4
alive "with a folder open"
run search invoice
look 2-search 4
alive "while searching"
run settings
look 3-settings 4
alive "in Settings"
ps -o rss= -p "$(pgrep -x OddExplorer | head -1)" | awk '{printf "Memory with two windows open: %d MB\n", $1/1024}'

# The command line that comes with it, asking the app that runs. A new file is found by itself.
oddex=${ODS:-$(dirname "$program")/oddex}
if [ -x "$oddex" ]; then
    "$oddex" invoice | tee "$out/found.txt"
    grep -q 'Invoice 2026-03 Lindner.txt' "$out/found.txt" || fail "oddex did not find a file."
    echo new > "$HOME/Files/Documents/A brandnew note.txt"
    sleep 3
    "$oddex" brandnew | grep -q 'A brandnew note.txt' || fail "A new file was not found."
fi
quit
cp -R "$settings/logs" "$out/logs" 2>/dev/null || true
grep -h ERROR "$settings"/logs/* 2>/dev/null && fail "There are errors in the log." || true
echo "It started, searched, showed its settings and quit."
