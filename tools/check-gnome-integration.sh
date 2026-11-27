#!/usr/bin/env bash
# Checks that a built package integrates with GNOME: the application menu lists it, the icon is found and
# GNOME Shell ties the running window to the menu entry (otherwise the dock/Alt+Tab shows a generic icon
# and the window is not linked to the launcher).
#
# The package is unpacked into a temporary root and put first in XDG_DATA_DIRS, so the check sees the
# package being released, not an older installed copy. A headless GNOME Shell (its own D-Bus, own HOME;
# it does not touch the running desktop) answers the questions through Eval (--unsafe-mode).
#
# Usage: tools/check-gnome-integration.sh <package.deb|package.rpm>
# Exit codes: 0 ok, 1 integration error, 77 cannot check here (no gnome-shell, foreign arch, missing tool).
set -uo pipefail

pkg=${1:?usage: $0 <package.deb|package.rpm>}
pkg=$(realpath "$pkg")
NAME=ravencommander
DESKTOP_ID=$NAME.desktop
ICON_SIZES=(48 128 256 512)

# Messages go to stdout: under the private D-Bus, stderr carries the noise of the session daemons.
skip() { echo "SKIP: $*"; exit 77; }
errors=0
fail() { echo "FAIL: $*"; errors=$((errors + 1)); }

# The live checks need their own session bus; run the whole script under one (once), the daemons' chatter
# goes to a log that is shown only when the check fails.
if [[ -z "${RC_CHECK_PRIVATE_BUS:-}" ]] && command -v gnome-shell >/dev/null && command -v dbus-run-session >/dev/null; then
    log=$(mktemp)
    RC_CHECK_PRIVATE_BUS=1 dbus-run-session -- "$0" "$pkg" 2>"$log"
    rc=$?
    if (( rc == 1 )); then echo "(session log, last lines)"; tail -15 "$log"; fi
    rm -f "$log"
    exit $rc
fi

ok() { echo "ok:   $*"; }

work=$(mktemp -d)
cleanup() {
    [[ -n "${app_pid:-}" ]] && kill "$app_pid" 2>/dev/null
    [[ -n "${shell_pid:-}" ]] && kill "$shell_pid" 2>/dev/null
    wait 2>/dev/null
    rm -rf "$work"
}
trap cleanup EXIT
root=$work/root
mkdir -p "$root"

case "$pkg" in
    *.deb) dpkg-deb -x "$pkg" "$root" || { fail "cannot unpack $pkg"; exit 1; } ;;
    *.rpm)
        command -v rpm2cpio >/dev/null || skip "rpm2cpio is needed to unpack $pkg"
        (cd "$root" && rpm2cpio "$pkg" | cpio -idm --quiet) || { fail "cannot unpack $pkg"; exit 1; } ;;
    *) echo "unknown package type: $pkg" >&2; exit 2 ;;
esac

# ── static checks (no GNOME needed) ──
desktop=$root/usr/share/applications/$DESKTOP_ID
if [[ ! -f "$desktop" ]]; then
    fail "the package has no /usr/share/applications/$DESKTOP_ID"
else
    if command -v desktop-file-validate >/dev/null; then
        # Hints count too: e.g. two main categories can list the app twice in some menus.
        if msgs=$(desktop-file-validate "$desktop" 2>&1) && [[ -z "$msgs" ]]; then
            ok "desktop-file-validate"
        else
            fail "desktop-file-validate: ${msgs//$work\/root/}"
        fi
    else
        echo "warn: desktop-file-validate not installed, skipped (apt install desktop-file-utils)"
    fi
    icon=$(sed -n 's/^Icon=//p' "$desktop" | head -1)
    wmclass=$(sed -n 's/^StartupWMClass=//p' "$desktop" | head -1)
    exec_bin=$(sed -n 's/^Exec=\([^ ]*\).*/\1/p' "$desktop" | head -1)
    [[ "$icon" == "$NAME" ]] || fail "Icon=$icon, expected $NAME (a theme name, not a path)"
    [[ "$wmclass" == "$NAME" ]] || fail "StartupWMClass=$wmclass, expected $NAME"
    [[ -e "$root$exec_bin" || -L "$root$exec_bin" ]] || fail "Exec target $exec_bin is not in the package"
    grep -q '^NoDisplay=true' "$desktop" && fail "NoDisplay=true hides the menu entry"
    grep -q '^Hidden=true' "$desktop" && fail "Hidden=true hides the menu entry"
fi
for s in "${ICON_SIZES[@]}"; do
    f=$root/usr/share/icons/hicolor/${s}x${s}/apps/$NAME.png
    if [[ ! -f "$f" ]]; then
        fail "missing icon $s x $s"
    elif ! file -b "$f" | grep -q "PNG image data, $s x $s"; then
        fail "icon ${s}x${s} is not a $s x $s PNG: $(file -b "$f")"
    fi
done
(( errors == 0 )) && ok "desktop entry and icons present"

# ── live checks in a headless GNOME Shell ──
binary=$root/usr/lib/$NAME/$NAME
if ! command -v gnome-shell >/dev/null; then
    (( errors == 0 )) || { echo "GNOME integration: $errors error(s)"; exit 1; }
    skip "gnome-shell is not installed, the menu/window checks did not run"
fi
case "$(uname -m)" in x86_64) host_elf="x86-64" ;; aarch64) host_elf="aarch64" ;; *) host_elf="$(uname -m)" ;; esac
file -bL "$binary" | grep -q "$host_elf" || skip "the packaged binary is not built for $(uname -m), it cannot run here"

home=$work/home
mkdir -p "$home/.local/share" "$home/.config" "$home/.cache"
export HOME=$home XDG_DATA_HOME=$home/.local/share XDG_CONFIG_HOME=$home/.config XDG_CACHE_HOME=$home/.cache
export XDG_DATA_DIRS="$root/usr/share:${XDG_DATA_DIRS:-/usr/local/share:/usr/share}"
display=rc-gnome-check-$$
before=$(ls /tmp/.X11-unix/ 2>/dev/null)
gnome-shell --headless --unsafe-mode --wayland --wayland-display "$display" --virtual-monitor 1280x800 \
    >"$work/shell.log" 2>&1 &
shell_pid=$!

# Eval returns e.g. (true, '"text"'); prints the text, fails when the JS threw.
ev() {
    local r
    r=$(gdbus call --session --dest org.gnome.Shell --object-path /org/gnome/Shell \
        --method org.gnome.Shell.Eval "$1" 2>/dev/null) || return 1
    [[ "$r" == "(true, "* ]] || { echo "eval error: $r" >&2; return 1; }
    r=${r#(true, \'}; r=${r%\')}; r=${r#\"}; r=${r%\"}
    printf '%s\n' "$r"
}
for _ in $(seq 1 60); do ev 1 >/dev/null && break; sleep 0.5; done
ev 1 >/dev/null || { tail -20 "$work/shell.log"; fail "headless gnome-shell did not start"; exit 1; }

# the menu: the entry must come from the package and be visible
menu=$(ev "const {Shell}=imports.gi; const a=Shell.AppSystem.get_default().lookup_app('$DESKTOP_ID');
  a ? [a.get_app_info().get_filename(), a.get_app_info().should_show(), a.get_icon().to_string()].join('|') : 'none'")
IFS='|' read -r menu_file menu_show menu_icon <<<"$menu"
if [[ "$menu" == none || -z "$menu" ]]; then
    fail "GNOME Shell does not know $DESKTOP_ID (not in the application menu)"
elif [[ "$menu_file" != "$root"/* ]]; then
    fail "GNOME Shell reads $DESKTOP_ID from $menu_file, not from the package"
elif [[ "$menu_show" != true ]]; then
    fail "$DESKTOP_ID is hidden from the menu (should_show=false)"
else
    ok "application menu lists $DESKTOP_ID (icon '$menu_icon')"
fi

# the icon: the theme lookup must land on the packaged hicolor file
before_icons=$errors
want_icon=${menu_icon:-$NAME}
for s in 32 48 64 128 256; do
    f=$(ev "const {St}=imports.gi; const i=new St.IconTheme().lookup_icon('$want_icon', $s, 0); i ? i.get_filename() : 'none'")
    if [[ "$f" != "$root"/usr/share/icons/hicolor/* ]]; then
        fail "icon lookup '$want_icon' (the menu entry's icon) at $s px gives '${f:-error}', not the packaged hicolor icon"
    fi
done
(( errors == before_icons )) && ok "icon theme resolves '$want_icon' to the packaged icons"

# the window: start the packaged binary through Xwayland and see which app GNOME ties it to
for _ in $(seq 1 40); do
    xsock=$(comm -13 <(echo "$before") <(ls /tmp/.X11-unix/ 2>/dev/null) | head -1)
    [[ -n "$xsock" ]] && break; sleep 0.5
done
auth=$(ls -t /run/user/"$(id -u)"/.mutter-Xwaylandauth.* 2>/dev/null | head -1)
[[ -n "$xsock" ]] || { fail "Xwayland did not start"; exit 1; }
XAUTHORITY=$auth WAYLAND_DISPLAY=$display DISPLAY=:${xsock#X} "$binary" --new-instance "$home" >"$work/app.log" 2>&1 &
app_pid=$!
win=""
for _ in $(seq 1 60); do
    win=$(ev "const {Shell}=imports.gi; global.get_window_actors().map(w=>w.meta_window)
      .filter(m=>m.get_pid()==$app_pid).map(m=>{const a=Shell.WindowTracker.get_default().get_window_app(m);
      return [m.get_wm_class(), a ? a.get_id() : 'null', a ? a.is_window_backed() : 'null'].join('|')})[0] ?? ''")
    [[ -n "$win" ]] && break
    kill -0 "$app_pid" 2>/dev/null || break
    sleep 0.5
done
IFS='|' read -r win_class win_app win_backed <<<"$win"
if [[ -z "$win" ]]; then
    fail "the app opened no window in 30 s (log: $(tail -5 "$work/app.log"))"
elif [[ "$win_app" != "$DESKTOP_ID" || "$win_backed" != false ]]; then
    fail "the window (WM_CLASS=$win_class) belongs to app '$win_app' (window_backed=$win_backed), not $DESKTOP_ID: the dock shows a generic icon"
else
    ok "window WM_CLASS=$win_class is tied to $DESKTOP_ID"
fi

if (( errors > 0 )); then
    echo "GNOME integration: $errors error(s)"
    exit 1
fi
echo "GNOME integration: passed"
