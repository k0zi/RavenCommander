# RavenCommander súgó

A RavenCommander kétpaneles fájlkezelő: a Total Commander és a Midnight Commander munkamódját egyesíti. Minden
művelet elérhető billentyűvel; az **Alt+X** (MC-profilban F9) parancspaletta minden parancsot név szerint is megtalál.
A felső szalag (ribbon) témák szerint tartja a parancsokat (Kezdőlap, Nézet, Eszközök, Archívumok, Hálózat; a beállítások
és a súgó a **Fájl** gomb alatt); a jobb szélén lévő nyíl fülekre csukja. Ami nincs rajta (kurzormozgás, előzmények…),
annak billentyűje van, és a palettában is megtalálható. Az F9 a szalag billentyűtippjeit mutatja (TC-profil).

## Panel

| Billentyű | Művelet |
| --- | --- |
| Tab | panelváltás |
| Enter | belépés, megnyitás (archívumba is) |
| Backspace | szülőkönyvtár |
| Insert / Space | kijelölés (Space: könyvtárméret is) |
| Num+ / Num− / Num* | kijelölés maszkkal, megszüntetés, megfordítás |
| Ctrl+F3…F7 | rendezés név, kiterjesztés, dátum, méret szerint, rendezetlen |
| Ctrl+H | rejtett fájlok |
| Ctrl+F1 / Ctrl+F2 / Ctrl+Shift+F1 | rövid, részletes, bélyegkép-nézet |
| Ctrl+B | ágnézet: az alkönyvtárak fájljai is egy listában (újra: vissza) |
| Ctrl+Q / Ctrl+Shift+I / Ctrl+F8 | gyorsnézet, információ, könyvtárfa a másik panelen |
| Ctrl+T / Ctrl+W | új fül, fül bezárása |
| Alt+F1 / Alt+F2 | kötet a bal / jobb panelre |
| Ctrl+D | kedvencek |
| Ctrl+Alt+L | kapcsolt navigáció (a másik panel követi) |

## Fájlműveletek

| Billentyű | Művelet |
| --- | --- |
| F3 / F4 | néző / szerkesztő |
| F5 / F6 | másolás / mozgatás (célmaszk is: `*.bak`; több cél `;`-vel: `/mnt/a; ~/b`) |
| Shift+F6 / F2 | átnevezés |
| F7 | új könyvtár |
| F8 / Shift+F8 | kukába / végleges törlés |
| Ctrl+M | kötegelt átnevezés (F2 sablonok, F3 névlista a külső szerkesztőben) |
| Alt+Enter | tulajdonságok (jogok, tulajdonos, chattr) |
| Alt+F5 / Alt+F9 | csomagolás / kibontás |
| Ctrl+Shift+F3 | hexa szerkesztés |
| Ctrl+Shift+U | eszközök (darabolás, ellenőrzőösszeg, kódolás részekre is, nyomtatás…) |

## Keresés

Az **Alt+F7** keresőablak név, tartalom (szöveg, egész szó, reguláris kifejezés, hexa bájtok), méret és dátum szerint
keres; a „Panelre” gomb a találatokat panelként adja, ahol minden fájlművelet a valódi fájlokon fut. Duplikátumot is
keres. A **Shift+F2** a két panel könyvtárát veti össze, a **Ctrl+Shift+D** két fájlt hasonlít össze.

## Néző

Esc bezár · Szóköz/PageDown lapoz · H hexa · W tördelés · E kódolás · F7 / F3 keresés · Ctrl+G ugrás sorra, `0x…` címre
vagy százalékra · N / P következő / előző fájl · Ctrl+B / Alt+B könyvjelzők · F követés (tail) · T a Markdown és HTML
forrása vagy formázott nézete. A `.gz`, `.bz2`, `.xz` és `.zst` szövegfájlokat kicsomagolva mutatja.

## Szerkesztő

Ctrl+S mentés (a kódolás és a sorvég megmarad) · Ctrl+F / Ctrl+H keresés és csere · Ctrl+G sor · Ctrl+F2 / F2 könyvjelző ·
Ctrl+B zárójelpár · Ctrl+Space kiegészítés · Ctrl+] ctags · Ctrl+Shift+R / Ctrl+Shift+P makró · Ctrl+Shift+X szűrő ·
Alt+Q bekezdés · Insert felülírás · Ctrl+E kódolás és sorvég · Alt+húzás vagy Alt+Shift+nyilak: oszlopos (téglalap)
kijelölés; a gépelés, törlés, másolás és beillesztés minden sorára hat · Ctrl+Z / Ctrl+Y visszavonás, ismétlés.

## Parancssor és terminál

A panelek alatti parancssor a beépített terminál shelljében futtat; a **Ctrl+O** megmutatja vagy elrejti a terminált.
A `cd` beépített parancs archívumban és távoli helyen is működik. Makrók: `%f` kurzorfájl, `%F` a másik panelé,
`%d` / `%D` könyvtárak, `%s` / `%S` kijelöltek, `%t` / `%T` csak a kijelöltek. Tab kiegészít, Fel/Le az előzmények,
Ctrl+Enter a kurzorfájl nevét, Ctrl+Shift+Enter az útvonalát szúrja be. A shell könyvtárát a panel követi (bash, zsh, fish).

## Hálózat és archívumok

**Ctrl+F**: kapcsolatok (SFTP, FTP, FTPS, GVfs), aktív kapcsolatok, napló. **Ctrl+Shift+Y**: szinkronizálás.
Az archívumokba Enterrel lehet belépni; a ZIP és a tar család módosítható is.

## Beállítások

**Ctrl+Alt+K** billentyűk (TC / MC profil, egyéni hozzárendelés, ütközések, gyári visszaállítás). **Fájl → Beállítások →
Nyelv**: English, Magyar, Deutsch, Français, Español, Português, 简体中文, 日本語 vagy a rendszer nyelve; újraindítás után
érvényes. **Fájl → Szalag szerkesztése**: a szalag módosítható (fülek, csoportok, gombok és méretük). A beállítások a
`~/.config/RavenCommander` könyvtárban vannak; a paletta „Beállítások” parancsa exportálja és importálja őket.
Ctrl+Plusz / Ctrl+Mínusz / Ctrl+0: nagyítás.
