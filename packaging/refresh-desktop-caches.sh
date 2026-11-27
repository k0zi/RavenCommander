#!/bin/sh
# Package postinstall/postremove: refreshes the menu and icon caches so GNOME (and other desktops) show the
# entry and the icon right away. Debian/Ubuntu triggers and Fedora file triggers usually do this too; this
# covers the systems where they do not. Never fails the package operation.
if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database -q /usr/share/applications || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1 && [ -f /usr/share/icons/hicolor/index.theme ]; then
    touch --no-create /usr/share/icons/hicolor 2>/dev/null || true
    gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
fi
exit 0
