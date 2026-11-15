#!/usr/bin/env bash
# Screenshots of the program per language on a virtual X display (Xvfb + ffmpeg).
# Usage: tools/screenshots.sh <app binary> <out dir> <lang>...   e.g. … artifacts/shots en de ja
set -u
app=$1; out=$2; shift 2
mkdir -p "$out"
Xvfb :97 -screen 0 1400x900x24 >/dev/null 2>&1 &
xvfb=$!
sleep 1
for lang in "$@"; do
    home=$(mktemp -d)
    mkdir -p "$home/left" "$home/right"
    touch "$home/left/readme.txt" "$home/left/photo.png" "$home/right/notes.md"
    DISPLAY=:97 HOME=$home XDG_CONFIG_HOME=$home/.config RAVENCOMMANDER_LANG=$lang \
        "$app" --new-instance "$home/left" "$home/right" >"$out/$lang.log" 2>&1 &
    pid=$!
    sleep 8
    ffmpeg -loglevel error -y -f x11grab -video_size 1400x900 -i :97 -frames:v 1 "$out/$lang.png"
    kill $pid 2>/dev/null
    wait $pid 2>/dev/null
    rm -rf "$home"
done
kill $xvfb
