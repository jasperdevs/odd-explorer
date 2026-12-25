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

# An AppImage that has to unpack itself, as here without FUSE, does not always say where it is. Mounted, it does.
command=$HOME/.local/bin/oddexplorer
[ "$(uname)" = Darwin ] || export APPIMAGE=$program
# The files a fresh account has. What GitHub adds to them would keep ~/.profile from being read.
if [ "$(uname)" != Darwin ]; then
    ls -la "$HOME"/.profile "$HOME"/.bash* 2>/dev/null || true
    rm -f "$HOME/.bash_profile" "$HOME/.bash_login"
    cp /etc/skel/.profile "$HOME/.profile"
fi
# As in a terminal that is opened now.
new_terminal() {
    if [ "$(uname)" = Darwin ]; then
        env -i HOME="$HOME" USER="$USER" TMPDIR="${TMPDIR:-/tmp}" PATH="$HOME/.local/bin:/usr/bin:/bin" zsh -lc 'oddexplorer "$@"' zsh "$@"
    else
        env -i HOME="$HOME" USER="$USER" DISPLAY="${DISPLAY:-}" XAUTHORITY="${XAUTHORITY:-}" DBUS_SESSION_BUS_ADDRESS="${DBUS_SESSION_BUS_ADDRESS:-}" \
            APPIMAGE_EXTRACT_AND_RUN=1 NO_CLEANUP=1 APPIMAGE="$APPIMAGE" ARGV0=oddexplorer bash -lc 'oddexplorer "$@"' bash "$@"
    fi
}

run
look 1-first-start 12
alive "at the first start"
quit
[ -L "$command" ] || fail "The first start did not make $command."
new_terminal --version | grep '^oddexplorer ' || {
    ls -lL "$command" >&2 || true
    ls -l "$command" >&2
    cat "$HOME/.profile" >&2
    fail "A new terminal does not find oddexplorer."
}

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

# The command asks the app that runs. A new file is found by itself.
new_terminal search invoice | tee "$out/found.txt"
grep -q 'Invoice 2026-03 Lindner.txt' "$out/found.txt" || fail "The command did not find a file."
echo new > "$HOME/Files/Documents/A brandnew note.txt"
sleep 3
new_terminal search brandnew > "$out/found.txt"
grep -q 'A brandnew note.txt' "$out/found.txt" || fail "A new file was not found."

# Both share the files and what can be undone.
mkdir -p "$HOME/Files/Copies"
new_terminal copy "$HOME/Files/Documents/A brandnew note.txt" -o "$HOME/Files/Copies"
new_terminal undo
[ ! -e "$HOME/Files/Copies/A brandnew note.txt" ] || fail "Undo did not take the copy away."
new_terminal open "$HOME/Files/Copies" || fail "The command could not open a folder in the window."
look 4-opened-by-command 3
new_terminal quit
for _ in $(seq 1 20); do pgrep -x OddExplorer > /dev/null || break; sleep 0.5; done
pgrep -x OddExplorer > /dev/null && fail "OddExplorer did not quit when the command said so."
new_terminal search invoice > "$out/found.txt"
grep -q 'Invoice 2026-03 Lindner.txt' "$out/found.txt" || fail "The command did not find a file in the saved list."
new_terminal settings terminal off
[ ! -L "$command" ] || fail "The command is still there after it was turned off."
cp -R "$settings/logs" "$out/logs" 2>/dev/null || true
grep -h ERROR "$settings"/logs/* 2>/dev/null && fail "There are errors in the log." || true
echo "It started, searched, showed its settings and quit."
