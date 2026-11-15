#!/usr/bin/env bash
# Smoke test in a headless GNOME Wayland session (its own D-Bus, it does not touch the running desktop); the
# program runs through Xwayland as on a real Wayland desktop (Avalonia 12.1 has no native Wayland backend).
# Usage: dbus-run-session -- tools/smoke-wayland.sh <app binary> <out dir>
# Needs gnome-shell (mutter with Xwayland). Prints "app alive after 10 s" on success; the app log is <out>/app.log.
set -u
app=$1; out=$2
mkdir -p "$out"
before=$(ls /tmp/.X11-unix/ 2>/dev/null)
gnome-shell --headless --wayland --wayland-display rc-wl-test --virtual-monitor 1400x900 >"$out/shell.log" 2>&1 &
shell=$!
sleep 8
# mutter starts Xwayland on demand; it shows up as a new X socket
for i in $(seq 1 20); do
  new=$(comm -13 <(echo "$before") <(ls /tmp/.X11-unix/) | head -1)
  [[ -n "$new" ]] && break; sleep 1
done
echo "xwayland socket: ${new:-none}"
auth=$(ls -t /run/user/$(id -u)/.mutter-Xwaylandauth.* 2>/dev/null | head -1)
echo "auth: ${auth:-none}"
home=$(mktemp -d); mkdir -p $home/a $home/b; touch $home/a/x.txt
XAUTHORITY=$auth WAYLAND_DISPLAY=rc-wl-test DISPLAY=:${new#X} HOME=$home RAVENCOMMANDER_LANG=hu "$app" --new-instance $home/a $home/b >"$out/app.log" 2>&1 &
app_pid=$!
sleep 10
if kill -0 $app_pid 2>/dev/null; then echo "app alive after 10 s"; else echo "app exited: $(wait $app_pid; echo $?)"; fi
kill $app_pid 2>/dev/null; wait $app_pid 2>/dev/null
kill $shell 2>/dev/null; wait $shell 2>/dev/null
rm -rf $home
