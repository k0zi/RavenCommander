#!/usr/bin/env python3
"""U06 check through the real accessibility bus: atspi_check.py APP_NAME [WAIT_SECONDS]
Finds the application on the AT-SPI desktop, walks its tree and prints one line per interactive element
("role<TAB>name"). Exit 2 when the application does not appear."""
import sys, time, gi
gi.require_version('Atspi', '2.0')
from gi.repository import Atspi

INTERACTIVE = {"push button", "button", "toggle button", "check box", "radio button", "menu item", "menu", "list item",
               "text", "entry", "combo box", "page tab", "list", "tree", "table", "tree item", "slider", "spin button", "terminal"}

def walk(node, depth, out):
    if node is None or depth > 80:
        return
    try:
        role, name = node.get_role_name(), node.get_name() or ""
    except Exception:
        return
    if role in INTERACTIVE:
        out.append(f"{role}\t{name}")
    for i in range(min(node.get_child_count(), 500)):
        walk(node.get_child_at_index(i), depth + 1, out)

app_name, wait = sys.argv[1], float(sys.argv[2]) if len(sys.argv) > 2 else 60
deadline, target = time.time() + wait, None
while time.time() < deadline and target is None:
    desktop = Atspi.get_desktop(0)
    for i in range(desktop.get_child_count()):
        child = desktop.get_child_at_index(i)
        if child is not None and child.get_name() == app_name:
            target = child
    if target is None:
        time.sleep(1)
if target is None:
    sys.exit(2)
time.sleep(3)  # let the panels finish their first listing
lines = []
walk(target, 0, lines)
print("\n".join(lines))
