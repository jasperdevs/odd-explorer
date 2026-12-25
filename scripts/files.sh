#!/usr/bin/env bash
# Makes files that belong to nobody, to try a search with: scripts/files.sh <folder>
set -euo pipefail
mkdir -p "$1"/{Documents/Taxes,Documents/Recipes,Pictures/Lake,Projects/weather/src,Empty}
cd "$1"
printf 'Invoice 2026-03\nLindner & Sons\n14 oak boards, planed   420.00\n' > 'Documents/Taxes/Invoice 2026-03 Lindner.txt'
printf 'Invoice 2026-02\n' > 'Documents/Taxes/Invoice 2026-02 Lindner.txt'
printf '500 g flour, 350 g water, 100 g starter\n' > 'Documents/Recipes/Sourdough bread.txt'
printf 'def read_sensor():\n    return 21.5\n' > Projects/weather/src/main.py
printf 'x' > 'Pictures/Lake/Sunset from the boat.png'
cp 'Pictures/Lake/Sunset from the boat.png' 'Pictures/Lake/Damaged picture.jpg'
printf 'not a pdf' > 'Documents/Broken.pdf'
: > 'Documents/Nothing in it.txt'
printf 'a' > 'Documents/請求書 3月.txt'
printf 'a' > "Documents/it's 100% \"odd\" & strange.txt" 2>/dev/null || printf 'a' > "Documents/it's 100% odd & strange.txt"
ln -s "$PWD" Documents/around 2>/dev/null || true
for i in $(seq 1 300); do printf '%s' "$i" > "Projects/weather/reading-$i.csv"; done
