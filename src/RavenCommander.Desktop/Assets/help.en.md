# RavenCommander help

RavenCommander is a two-panel file manager that combines the ways of working of Total Commander and Midnight Commander.
Every action has a key; the **Alt+X** command palette (F9 in the MC profile) finds every command by name. The ribbon
at the top holds the commands by topic (Home, View, Tools, Archives, Network; settings and help are under **File**);
the arrow at its right end folds it down to its tabs. What is not on it (cursor movement, history…) has its key
and is in the palette. F9 shows the key tips of the ribbon (TC profile).

## Panel

| Key | Action |
| --- | --- |
| Tab | switch panel |
| Enter | enter, open (archives too) |
| Backspace | parent directory |
| Insert / Space | mark (Space: directory size too) |
| Num+ / Num− / Num* | mark by mask, unmark, invert |
| Ctrl+F3…F7 | sort by name, extension, date, size, unsorted |
| Ctrl+H | hidden files |
| Ctrl+F1 / Ctrl+F2 / Ctrl+Shift+F1 | brief, full, thumbnail view |
| Ctrl+B | branch view: the files of the subdirectories in one list (again: back) |
| Ctrl+Q / Ctrl+Shift+I / Ctrl+F8 | quick view, information, directory tree in the other panel |
| Ctrl+T / Ctrl+W | new tab, close tab |
| Alt+F1 / Alt+F2 | volume in the left / right panel |
| Ctrl+D | hotlist |
| Ctrl+Alt+L | linked navigation (the other panel follows) |

## File operations

| Key | Action |
| --- | --- |
| F3 / F4 | viewer / editor |
| F5 / F6 | copy / move (target mask too: `*.bak`; several targets with `;`: `/mnt/a; ~/b`) |
| Shift+F6 / F2 | rename |
| F7 | new directory |
| F8 / Shift+F8 | to the trash / delete permanently |
| Ctrl+M | multi-rename (F2 templates, F3 name list in the external editor) |
| Alt+Enter | properties (permissions, owner, chattr) |
| Alt+F5 / Alt+F9 | pack / unpack |
| Ctrl+Shift+F3 | hex editing |
| Ctrl+Shift+U | tools (split, checksums, encoding into parts, printing…) |

## Search

The **Alt+F7** search window searches by name, content (text, whole word, regular expression, hex bytes), size and
date; the “Feed to panel” button shows the hits as a panel where every file operation works on the real files. It
finds duplicates too. **Shift+F2** compares the directories of the two panels, **Ctrl+Shift+D** compares two files.

## Viewer

Esc closes · Space/PageDown pages · H hex · W wrap · E encoding · F7 / F3 search · Ctrl+G go to a line, a `0x…`
offset or a percentage · N / P next / previous file · Ctrl+B / Alt+B bookmarks · F follow (tail) · T source or
formatted view of Markdown and HTML. `.gz`, `.bz2`, `.xz` and `.zst` text files are shown unpacked.

## Editor

Ctrl+S save (the encoding and the line endings are kept) · Ctrl+F / Ctrl+H find and replace · Ctrl+G line ·
Ctrl+F2 / F2 bookmark · Ctrl+B matching bracket · Ctrl+Space completion · Ctrl+] ctags · Ctrl+Shift+R / Ctrl+Shift+P
macro · Ctrl+Shift+X filter · Alt+Q paragraph · Insert overwrite · Ctrl+E encoding and line endings · Alt+drag or
Alt+Shift+arrows: column (rectangular) selection; typing, deleting, copying and pasting act on every line of it ·
Ctrl+Z / Ctrl+Y undo, redo.

## Command line and terminal

The command line below the panels runs in the shell of the built-in terminal; **Ctrl+O** shows or hides the
terminal. The built-in `cd` also works in archives and remote places. Macros: `%f` the cursor file, `%F` the one of
the other panel, `%d` / `%D` directories, `%s` / `%S` marked items, `%t` / `%T` only the marked ones. Tab completes,
Up/Down browse the history, Ctrl+Enter inserts the name of the cursor file, Ctrl+Shift+Enter its path. The panel
follows the directory of the shell (bash, zsh, fish).

## Network and archives

**Ctrl+F**: connections (SFTP, FTP, FTPS, GVfs), active connections, log. **Ctrl+Shift+Y**: synchronize. Enter opens
archives; ZIP and the tar family can be changed too.

## Settings

**Ctrl+Alt+K** keys (TC / MC profile, own keys, conflicts, factory reset). **File → Settings → Language**: English,
Magyar, Deutsch, Français, Español, Português, 简体中文, 日本語, or the language of the system; it takes effect after a
restart. **File → Edit ribbon**: the ribbon can be changed (tabs, groups, buttons and their size). The
settings are in `~/.config/RavenCommander`; the “Settings” command exports and imports them. Ctrl+Plus / Ctrl+Minus /
Ctrl+0: zoom.
