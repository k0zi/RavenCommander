# RavenCommander-Hilfe

RavenCommander ist ein Zwei-Fenster-Dateimanager, der die Arbeitsweisen von Total Commander und Midnight Commander vereint.
Jede Aktion hat eine Taste; die Befehlspalette **Alt+X** (F9 im MC-Profil) findet jeden Befehl über seinen Namen. Das
Menüband oben enthält die Befehle nach Themen (Start, Ansicht, Werkzeuge, Archive, Netzwerk; Einstellungen und Hilfe
befinden sich unter **Datei**); der Pfeil am rechten Ende klappt es auf seine Registerkarten zusammen. Was nicht darauf ist
(Cursorbewegung, Verlauf…), hat seine Taste und steht in der Palette. F9 zeigt die Tastenkürzel des Menübands (TC-Profil).

## Panel

| Taste | Aktion |
| --- | --- |
| Tab | Panel wechseln |
| Enter | hineinwechseln, öffnen (auch Archive) |
| Backspace | übergeordnetes Verzeichnis |
| Insert / Space | markieren (Space: auch Verzeichnisgröße) |
| Num+ / Num− / Num* | nach Maske markieren, Markierung aufheben, umkehren |
| Ctrl+F3…F7 | sortieren nach Name, Erweiterung, Datum, Größe, unsortiert |
| Ctrl+H | versteckte Dateien |
| Ctrl+F1 / Ctrl+F2 / Ctrl+Shift+F1 | Kurz-, Voll-, Miniaturansicht |
| Ctrl+B | Zweigansicht: die Dateien der Unterverzeichnisse in einer Liste (erneut: zurück) |
| Ctrl+Q / Ctrl+Shift+I / Ctrl+F8 | Schnellansicht, Information, Verzeichnisbaum im anderen Panel |
| Ctrl+T / Ctrl+W | neuer Tab, Tab schließen |
| Alt+F1 / Alt+F2 | Datenträger im linken / rechten Panel |
| Ctrl+D | Hotlist |
| Ctrl+Alt+L | gekoppelte Navigation (das andere Panel folgt) |

## Dateioperationen

| Taste | Aktion |
| --- | --- |
| F3 / F4 | Lister / Editor |
| F5 / F6 | kopieren / verschieben (auch mit Zielmaske: `*.bak`; mehrere Ziele mit `;`: `/mnt/a; ~/b`) |
| Shift+F6 / F2 | umbenennen |
| F7 | neues Verzeichnis |
| F8 / Shift+F8 | in den Papierkorb / endgültig löschen |
| Ctrl+M | Mehrfach-Umbenennen (F2 Vorlagen, F3 Namensliste im externen Editor) |
| Alt+Enter | Eigenschaften (Berechtigungen, Besitzer, chattr) |
| Alt+F5 / Alt+F9 | packen / entpacken |
| Ctrl+Shift+F3 | Hex-Bearbeitung |
| Ctrl+Shift+U | Werkzeuge (Aufteilen, Prüfsummen, Kodieren in Teile, Drucken…) |

## Suche

Das Suchfenster **Alt+F7** sucht nach Name, Inhalt (Text, ganzes Wort, regulärer Ausdruck, Hex-Bytes), Größe und
Datum; die Schaltfläche „Ins Panel“ zeigt die Treffer als Panel an, in dem jede Dateioperation auf die echten Dateien
wirkt. Es findet auch Duplikate. **Shift+F2** vergleicht die Verzeichnisse der beiden Panels, **Ctrl+Shift+D**
vergleicht zwei Dateien.

## Lister

Esc schließt · Space/PageDown blättert · H Hex · W Umbruch · E Kodierung · F7 / F3 suchen · Ctrl+G gehe zu einer Zeile,
einem `0x…`-Offset oder einem Prozentwert · N / P nächste / vorige Datei · Ctrl+B / Alt+B Lesezeichen · F folgen (tail)
· T Quelltext- oder formatierte Ansicht von Markdown und HTML. Textdateien im Format `.gz`, `.bz2`, `.xz` und `.zst`
werden entpackt angezeigt.

## Editor

Ctrl+S speichern (Kodierung und Zeilenenden bleiben erhalten) · Ctrl+F / Ctrl+H suchen und ersetzen · Ctrl+G Zeile ·
Ctrl+F2 / F2 Lesezeichen · Ctrl+B passende Klammer · Ctrl+Space Vervollständigung · Ctrl+] ctags · Ctrl+Shift+R /
Ctrl+Shift+P Makro · Ctrl+Shift+X Filter · Alt+Q Absatz · Insert Überschreiben · Ctrl+E Kodierung und Zeilenenden ·
Alt+Ziehen oder Alt+Shift+Pfeiltasten: Spalten-(Rechteck-)Auswahl; Tippen, Löschen, Kopieren und Einfügen wirken auf
jede ihrer Zeilen · Ctrl+Z / Ctrl+Y rückgängig, wiederholen.

## Befehlszeile und Terminal

Die Befehlszeile unter den Panels läuft in der Shell des eingebauten Terminals; **Ctrl+O** blendet das Terminal ein
oder aus. Das eingebaute `cd` funktioniert auch in Archiven und an entfernten Orten. Makros: `%f` die Datei unter dem
Cursor, `%F` die des anderen Panels, `%d` / `%D` Verzeichnisse, `%s` / `%S` markierte Elemente, `%t` / `%T` nur die
markierten. Tab vervollständigt, Up/Down blättern im Verlauf, Ctrl+Enter fügt den Namen der Datei unter dem Cursor
ein, Ctrl+Shift+Enter ihren Pfad. Das Panel folgt dem Verzeichnis der Shell (bash, zsh, fish).

## Netzwerk und Archive

**Ctrl+F**: Verbindungen (SFTP, FTP, FTPS, GVfs), aktive Verbindungen, Protokoll. **Ctrl+Shift+Y**: synchronisieren.
Enter öffnet Archive; ZIP und die tar-Familie können auch geändert werden.

## Einstellungen

**Ctrl+Alt+K** Tasten (TC- / MC-Profil, eigene Tasten, Konflikte, Zurücksetzen auf Standardwerte). **Datei →
Einstellungen → Sprache**: English, Magyar, Deutsch, Français, Español, Português, 简体中文, 日本語 oder die Sprache des
Systems; sie wird nach einem Neustart wirksam. **Datei → Menüband bearbeiten**: das Menüband kann geändert
werden (Registerkarten, Gruppen, Schaltflächen und deren Größe). Die Einstellungen liegen in `~/.config/RavenCommander`;
der Befehl „Einstellungen“ exportiert und importiert sie. Ctrl+Plus / Ctrl+Minus / Ctrl+0: Zoom.
