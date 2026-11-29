# RavenCommander

![Raven Commander – rajzfilmszerű holló sárga mappával a csőrében](docs/images/raven-commander-header.png)

Billentyűzettel teljesen kezelhető, kétpaneles Linux fájlkezelő (Total Commander és Midnight Commander
munkafolyamatok), C# / .NET 10, Avalonia 12 és KD.Avalonia.Rice alapon. A követelménykatalógus: [plan.md](plan.md).

## Felépítés

| Projekt | Szerep |
| --- | --- |
| `src/RavenCommander.Core` | UI-mentes mag: helymodell (`Location`, `FileName` nyers bájtnévvel), szolgáltatói interfész, parancsregiszter és billentyűtérkép, feladatmotor, panelmodell |
| `src/RavenCommander.Linux` | Helyi fájlrendszer libc-n át (statx, readdir, renameat2), atomi írás ideiglenes fájllal, figyelés, xdg-open |
| `src/RavenCommander.Desktop` | Avalonia + Rice felület, két panel, billentyűkezelés a parancsregiszteren keresztül |
| `tests/*` | Egység-, valódi fájlrendszeres integrációs és headless UI-tesztek |

## Build és futtatás

```bash
./build.sh            # restore, build (-warnaserror), teszt
./build.sh publish    # + self-contained linux-x64 csomag az artifacts/publish alá
./build.sh packages   # + .deb és .rpm csomag (packaging/build-packages.sh)
dotnet run --project src/RavenCommander.Desktop -- ~ /tmp
```

Egyes integrációs tesztek csak akkor futnak, ha a környezet megvan hozzájuk (különben „skipped”):

| Teszt | Feltétel |
| --- | --- |
| FTP/FTPS, aktív mód, FXP | `RC_FTP_PYTHON=<python, amelyben van pyftpdlib és pyopenssl>` |
| Valódi akadálymentességi fa (AT-SPI) | `RC_TEST_ATSPI=1`, valamint Xvfb, `dbus-run-session`, at-spi2-core, python3-gi |
| Kulcstartó (Secret Service) | `RC_TEST_KEYRING=1` (a valódi kulcstartóba ír, majd töröl) |
| zsh / fish könyvtárkövetés | telepített `zsh` / `fish` |
| SFTP, ssh-agent | `/usr/sbin/sshd`, `ssh-keygen`, `ssh-agent` (saját példány a tesztben) |
| 7-Zip archívumok | telepített `7z` |

## Billentyűk

| Terület | Billentyű |
| --- | --- |
| Navigáció | Tab panelváltás · Enter belépés / megnyitás · Backspace szülő · Ctrl+\\ gyökér · Alt+Bal / Alt+Jobb vissza / előre · Ctrl+Bal / Ctrl+Jobb megnyitás a másik panelen · Ctrl+U panelcsere · Ctrl+L útvonal · Ctrl+R újraolvasás |
| Fájlműveletek | F5 másolás · F6 mozgatás · Shift+F6 / F2 átnevezés · F7 új könyvtár (a/b/c is) · F8 / Delete kukába · Shift+F8 / Shift+Delete végleges törlés |
| Kijelölés | Insert jelöl és lép · Space jelöl + könyvtárméret · Num+ / Num− maszk · Num* megfordítás · Num/ visszaállítás · Alt+Num+ azonos kiterjesztés · Ctrl+A / Ctrl+Num+ mind · Ctrl+Num− egyik sem · Ctrl+Shift+Num− kijelölés mentése fájlba · Ctrl+Shift+Num+ betöltése |
| Nézet | Ctrl+F3 név · Ctrl+F4 kiterjesztés · Ctrl+F5 dátum · Ctrl+F6 méret · Ctrl+F7 rendezetlen (ismételve: fordított irány; oszlopfejre kattintva is) · Ctrl+H rejtett fájlok · Ctrl+F12 nézetszűrő (csak fájlok, maszk `\|` kizárással) · Ctrl+F10 minden fájl · Ctrl+Q gyorsnézet / Ctrl+Shift+I információ a másik panelen (Tab bezárja) · Ctrl+F1 rövid nézet (Bal / Jobb oszloponként lép) · Ctrl+F2 részletes nézet · Ctrl+Shift+F2 oszlopok (kiterjesztés, méret, dátum, jogok, tulajdonos; a fejléc széle húzással méretez, a fejléc oldalra húzva áthelyez) · Ctrl+F8 könyvtárfa panel a másik oldalon (Tab be / ki, Esc bezár) |
| Fülek | Ctrl+T új fül · Ctrl+Fel kurzor alatti mappa új fülön · Ctrl+W bezárás · Ctrl+Tab / Ctrl+Shift+Tab váltás · Ctrl+Shift+T bezárt visszanyitása · Ctrl+Shift+L zárolás (zárolt → alkönyvtárak engedve → feloldva) · Ctrl+Shift+R átnevezés · Ctrl+Shift+S / Ctrl+Shift+O fülcsoport mentése / betöltése |
| Helyek | Ctrl+D kedvencek (hozzáadás / eltávolítás is; `csoport/név` csoportba tesz) · Alt+F1 / Alt+F2 kötet a bal / jobb panelre · Alt+Le könyvtár-előzmények · Alt+F10 könyvtárfa |
| Elrendezés | Ctrl+Shift+H egymás alatt / mellett · Ctrl+Shift+P egypaneles nézet · Ctrl+Shift+E azonos méret |
| Gépelés | betűk: ugrás az első egyezésre (F3 következő, Esc vége) · Ctrl+Shift+F váltás szűrő módra |
| Tulajdonságok, linkek | Alt+Enter jogok, tulajdonos, idő, `chattr`-jelzők (rekurzívan is) · Ctrl+Shift+F5 szimbolikus link · Ctrl+Shift+F7 kemény link · Ctrl+Shift+F6 link célja |
| Feladatok, kuka | Ctrl+Shift+B másolási sebességkorlát · Ctrl+Shift+K kuka (visszaállítás, törlés, ürítés) · indításkor a megszakadt műveletek folytatása |
| Néző, szerkesztő | F3 néző (szöveg, hexa, kép, Markdown, man-oldal; a nézőben: H hexa, W tördelés, E kódolás, F7/F3 keresés, Ctrl+G ugrás, N/P következő/előző fájl, Ctrl+B / Alt+B könyvjelzők, F követés) · F4 szerkesztő (vagy a beállított külső) · Shift+F4 új fájl · a szerkesztőben: Ctrl+S, Ctrl+F/H keresés-csere, Ctrl+G, Ctrl+F2/F2 könyvjelző, Ctrl+B zárójelpár, Ctrl+Space kiegészítés, Ctrl+] ctags, Ctrl+Shift+R/P makró, Ctrl+Shift+X szűrő, Alt+Q bekezdés, Insert felülírás, Ctrl+E kódolás/sorvég |
| Keresés, összevetés | Alt+F7 keresés (név, tartalom, regex, hexa, méret, dátum, duplikátumok; „Panelre” a találatokat panelként adja) · Shift+F2 könyvtárak összevetése · Ctrl+Shift+D két fájl összehasonlítása (blokkátvétel, mentés) |
| Fájleszközök | Ctrl+M kötegelt átnevezés · Ctrl+Shift+U eszközök (darabolás/egyesítés, ellenőrzőösszegek, UUE/XXE/Base64, lista exportálása, fájllista vagy parancs kimenete panelre, külső szerkesztő, mentési mód) · Ctrl+C / Ctrl+X / Ctrl+V fájlok vágólapon · Alt+Shift+N/P/D nevek, útvonalak, részletek a vágólapra · Ctrl+Z megjegyzés (descript.ion) · Shift+F10 megnyitás ezzel · húzd és ejtsd (Shift: mozgatás, Ctrl+Shift: link) |
| Archívumok | Enter / Ctrl+PageDown belépés (zip, tar, tar.gz/bz2/xz/zst, 7z, rar, gz…; ".." vissza) · F5/F6/F8 benne is működik (zip és tar család módosítható) · Alt+F5 csomagolás · Alt+F9 kibontás · Alt+Shift+F9 integritásteszt |
| Hálózat, szinkron | Ctrl+F kapcsolatok (mentett profilok, új `sftp://` / `ftp://` / `ftps://` cím, GVfs `smb://` `dav://` `mtp://` felcsatolás, aktív kapcsolatok bontása, napló) · Ctrl+Shift+Y könyvtárak szinkronizálása (terv, soronként módosítható művelet, profilok) |
| Parancssor, terminál | a panelek alatti parancssor (Enter: futtatás a beépített terminál shelljében, Tab kiegészítés, Fel/Le előzmények, `cd` beépítve – archívumban és távoli helyen is, MC-makrók `%f %F %d %D %s %S %t %T`) · Ctrl+O terminál be/ki (a panel követi a shell könyvtárát) · Ctrl+Enter / Ctrl+Shift+Enter név / útvonal a parancssorba · Ctrl+Shift+M (MC: F2) felhasználói menü |
| Alkalmazás | Alt+X (MC: F9) parancspaletta · F1 súgó · Ctrl+Alt+K billentyűk (TC / MC profil, egyéni hozzárendelés, ütközések, gyári visszaállítás) · Ctrl+Plusz / Ctrl+Mínusz / Ctrl+0 nagyítás · Ctrl+Alt+L kapcsolt navigáció · Ctrl+Shift+F3 hexa szerkesztés · szalag a parancsokkal |
| Egyéb | F10 / Alt+F4 kilépés |

Másoláskor a jogok, az idők, a kiterjesztett attribútumok, a POSIX ACL-ek, a ritka fájlok lyukai és a másolt fájlok közötti kemény linkek megmaradnak (az SELinux-címkét a cél rendszere adja); ami nem vihető át, arról figyelmeztetés jön.

Az archívumok kibontásakor a veszélyes bejegyzések (abszolút út, `..`, linken átvezető út, az archívumból kifelé mutató link) kimaradnak, és figyelmeztetés jelzi őket; a túl nagy vagy túl sok bejegyzést tartalmazó archívumot a program elutasítja.

A másolás/mozgatás célja lehet könyvtár, új név (egy elemnél) vagy névmaszk (pl. `*.bak`).

## Parancssor

`ravencommander [bal] [jobb]` – a két panel kezdőhelye (nélkülük az előző munkamenet fülei, ha engedélyezett). Ha már fut egy ablak, az új indítás annak adja át a helyeket (új fülekben); `--new-instance` külön ablakot nyit.

| Kapcsoló | Jelentés |
| --- | --- |
| `--view FÁJL`, `--edit FÁJL`, `--diff BAL JOBB` | csak a néző, a szerkesztő vagy az összehasonlítás ablaka |
| `--keys tc\|mc` | billentyűprofil erre a futásra |
| `--search MINTA` | a keresőablak ezzel a névmintával indul |
| `--sync PROFIL` | a szinkronablak egy mentett profillal |
| `--printwd FÁJL` | kilépéskor az aktív panel könyvtára ide íródik (shell-burkolóhoz: `cd "$(cat FÁJL)"`) |

## Bővítmények

A `~/.config/RavenCommander/plugins/<név>/plugin.json` (`{"assembly": "X.dll"}`) bővítményei külön folyamatban futnak
(`RavenCommander.PluginHost`, JSON sorok stdin/stdout-on), ezért egy összeomló vagy lefagyó bővítmény nem állítja meg a
programot: a hívás időkorlátot kap, a gazda újraindul, és sorozatos összeomlás után a bővítmény letiltódik. Szerepek a
`RavenCommander.Plugins.Abstractions` szerint: tartalmi mezők (WDX, az információs panelen), néző (WLX), archívum (WCX)
és fájlrendszer (WFX, a kapcsolatok között). Az MC extfs-szkriptek (`/usr/lib/mc/extfs.d`, `~/.config/RavenCommander/extfs.d`)
is használhatók archívumként.

## Nyelvek és szalag

A program angolul, magyarul, németül, franciául, spanyolul, portugálul, kínaiul (egyszerűsített) és japánul
beszél. Első indításkor a rendszer nyelvét követi (`LC_ALL`, `LC_MESSAGES`, `LANG`), ha az nincs a listában, angol;
a **Fájl → Beállítások → Nyelv** menüben átállítható, újraindítás után érvényes. A `RAVENCOMMANDER_LANG`
környezeti változó (pl. `de`) felülírja a beállítást.

- A szövegek kulcsa az angol forrásszöveg (`Loc.T("Copy")`, `Loc.F(…)`, `Loc.P("{0} file|{0} files", n, …)`,
  XAML-ban `{loc:T 'Search'}`); a katalógusok a `src/RavenCommander.Core/Localization/lang/<kód>.json` fájlok, a súgó
  az `src/RavenCommander.Desktop/Assets/help.<kód>.md`.
- A `LocalizationTests` minden katalógusra ellenőrzi, hogy minden szöveg le van fordítva, nincs elavult kulcs, a
  helyőrzők és a többes számú alakok egyeznek, és a forrásban nem maradt magyar szöveg.
- A nem magyar fordítások gépi minőségűek; anyanyelvi átnézés javasolt. A kínai és japán felülethez CJK betűkészlet
  kell (a csomagok ajánlják: `fonts-noto-cjk`, illetve `google-noto-sans-cjk-*-fonts`).

Képernyőképek nyelvenként: `tools/screenshots.sh <program> <kimeneti könyvtár> en de ja` (Xvfb és ffmpeg kell). Füst-teszt
fej nélküli GNOME Wayland-munkamenetben (Xwayland-en át): `dbus-run-session -- tools/smoke-wayland.sh <program> <kimenet>`.

A felső szalag (ribbon) témák szerint tartja a parancsokat (Kezdőlap, Nézet, Eszközök, Archívumok, Hálózat; a
beállítások a **Fájl** gomb alatt); klasszikus menüsor nincs. Ami a szalagon sincs (kurzormozgás, előzmények…),
billentyűvel és az Alt+X palettából érhető el. Az F9 (TC-profil) a szalag billentyűtippjeit mutatja; az F10 a kilépés
marad. A szalag a **Fájl → Szalag szerkesztése** paranccsal módosítható.

## Beállítási fájlok

| Fájl | Tartalom |
| --- | --- |
| `~/.config/RavenCommander/hotlist.json` | Kedvenc könyvtárak (`Name`, `Path64` base64 bájtútvonal, `Group`) |
| `~/.config/RavenCommander/tabsets/*.json` | Mentett fülcsoportok |
| `~/.config/RavenCommander/colors.json` | Színszabályok, sorrendben az első egyező érvényes: `[{"Mask": "*.zip;*.7z", "Color": "#B05FC9", "Kind": "File"}]`; `Kind`: `Any`, `File`, `Directory`, `Executable`, `SymbolicLink`, `BrokenLink`. Hiányában a beépített készlet. |
| `~/.config/RavenCommander/settings.json` | Külső szerkesztő, mentési mód, keresési előzmények és sablonok, néző-szűrők (pl. man-oldalak) |
| `~/.config/RavenCommander/connections.json` | Mentett kapcsolatok (jelszó nélkül; a jelszó a kulcstartóba menthető) |
| `~/.config/RavenCommander/sync.json` | Szinkronprofilok |
| `~/.config/RavenCommander/ftps-certificates.txt` | Elfogadott FTPS-tanúsítványok ujjlenyomata (SSH-nál a `~/.ssh/known_hosts`) |
| `~/.config/RavenCommander/keys.json` | Egyéni billentyűk a választott profilhoz |
| `~/.config/RavenCommander/lang/<kód>.json` | Saját fordítások: angol szöveg → fordítás; a beépített katalógus azonos kulcsait írja felül |
| `~/.config/RavenCommander/settings.json` → `Language`, `Ribbon`, `RibbonMinimized` | Nyelv (üres: a rendszeré), szerkesztett szalag |
| `~/.config/RavenCommander/settings.json` → `UserMenu`, `Sequences`, `ViewProfiles`, `FunctionBar`, `Zoom`, `KeyProfile`, `RestoreSession` | Felhasználói menü, parancssorozatok, nézetprofilok, funkciógombsor |
| `~/.config/RavenCommander/settings.json` → `ShowFileIcons` | Nerd Font fájlikonok a nevek előtt (alapból be; a szalagon: Nézet → „Fájlikonok”) |
| `~/.local/state/RavenCommander/jobs/` | Futó másolás, mozgatás, törlés naplója; a befejezett feladaté törlődik |

## Csomagolás

```bash
packaging/build-packages.sh              # teszt, self-contained publish, .deb + .rpm (amd64) az artifacts/packages alá
ARCH=arm64 packaging/build-packages.sh   # ugyanez linux-arm64-re
packaging/build-packages.sh --skip-tests
tools/check-gnome-integration.sh artifacts/packages/ravencommander_<verzió>_amd64.deb   # GNOME-ellenőrzés kézzel
sudo packaging/install.sh                # a legfrissebb csomag telepítése apt/dnf/zypper használatával
```

A program a `/usr/lib/ravencommander` alá települ, az indító a `/usr/bin/ravencommander`. A csomaghoz tartozik
`.desktop` fájl (könyvtárak megnyitására is) és ikonok; telepítés és eltávolítás után a csomag frissíti a menü- és
ikongyorsítótárat (`packaging/refresh-desktop-caches.sh`).

**GNOME-ellenőrzés:** a `build-packages.sh` a végén a friss csomagot egy fej nélküli GNOME Shellben ellenőrzi
(`tools/check-gnome-integration.sh`): érvényes-e a `.desktop` fájl, megvannak-e az ikonok, látja-e a menü a bejegyzést,
a menübejegyzés ikonja a csomag ikonjára mutat-e, és a futó ablakot a GNOME a `ravencommander.desktop`-hoz köti-e
(különben a dockban általános ikon jelenik meg). Hiba esetén a build leáll; `gnome-shell` nélkül vagy idegen
architektúrájú csomagnál figyelmeztetéssel kimarad. Kihagyás: `--skip-gnome-check`.

**Verziózás:** Nerdbank.GitVersioning, `év.hónap.<git magasság>` formában (`version.json`, jelenleg `26.11`).
Új hónapban a build-szkript emeli a verziót. Az első commit előtt a verzió `26.11.0~nocommit`.

### Kiadás

A `main` ágra érkező minden push és minden PR lefuttatja a `.github/workflows/build_n_publish.yml` workflow-t:
build, teszt, majd .deb és .rpm csomag amd64-re és arm64-re, workflow-artifactként feltöltve. GitHub release
(`v<verzió>`, a csomagokkal) a következők bármelyikével készül:

- **Tag push:** `dotnet nbgv tag` (a HEAD-et `v<a verziója>` taggel jelöli), majd `git push origin v<verzió>`.
- **github.com:** *Releases → Draft a new release*, új `v<verzió>` tag a `main` ágon. A workflow csak a csomagokat
  csatolja a már létező release-hez.
- **Kézi futtatás:** *Actions → Build and publish → Run workflow*, a `publish` bejelölésével. Ez a buildelt commitot
  `v<verzió>` taggel jelöli és létrehozza a release-t.

A tagnek egyeznie kell az NBGV által az adott commitra számolt verzióval, ezért a `dotnet nbgv tag` parancsot
használd, ne kézzel válassz számot. A CI nem emeli a hónapot (csak figyelmeztet): az új hónap első buildje előtt
futtasd helyben a `packaging/build-packages.sh` szkriptet, és commitold a módosult `version.json` fájlt.

## Licenc

A RavenCommander az [MIT licenc](LICENSE) alatt érhető el. Az ikon és a fejlécképek a szerző saját munkái.

A csomagok és a self-contained build harmadik féltől származó összetevőket is terjesztenek (.NET runtime, Avalonia,
SkiaSharp, HarfBuzzSharp, Inter betűtípus, Symbols Nerd Font, Material Design Icons, SharpCompress, FluentFTP, SSH.NET, BouncyCastle,
Tmds.DBus és mások). Ezek a saját licencük alatt maradnak, lásd [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)
és a [`licenses/`](licenses/) könyvtárat. Telepítés után: `/usr/share/doc/ravencommander/` (deb),
`/usr/share/licenses/ravencommander/` (rpm).
