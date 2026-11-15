# Képességmátrix

## Helyek (szolgáltatók)

| Szolgáltató | Olvasás | Írás | Atomi írás | Linkek | Jogok, tulajdonos | Figyelés | Megjegyzés |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Helyi (`local`) | ✓ | ✓ | ✓ (ideiglenes fájl + rename) | szimbolikus, kemény | ✓ + chattr, xattr, ACL | inotify | nyers bájtnevek (nem UTF-8 nevek is) |
| SFTP (`sftp`) | ✓ | ✓ | ✓ (posix-rename) | szimbolikus (relatív is) | mód, idő, uid/gid | – | known_hosts, ssh-agent (ed25519, RSA rsa-sha2), kulcsfájl, jelszó, keyboard-interactive; folytatás helyben hozzáfűzéssel |
| FTP / FTPS (`ftp`) | ✓ | ✓ | ✓ (ideiglenes név + RNFR/RNTO) | – | mód (SITE CHMOD), idő (MFMT) | – | explicit és implicit TLS, tanúsítvány-ujjlenyomat megjegyzése, passzív/aktív; két FTP-szerver között FXP (ha a szerverek engedik, különben helyi továbbítás) |
| GVfs (SMB, WebDAV, MTP…) | ✓ | ✓ | a FUSE-on át | ahogy a GVfs | ahogy a GVfs | – | `gio mount`, a helyi szolgáltatón keresztül |
| Archívum (`archive`) | ✓ | ZIP, tar család | ✓ (új archívum, majd csere) | szimbolikus | mód, idő | – | beágyazott archívum olvasható; jelszavas ZIP és 7z olvasható; többkötetes archívum az első kötetből (`név.7z.001`, helyi lemezen) |
| Extfs (`extfs`) | ✓ | ha a szkript tudja | – | – | – | – | MC extfs.d szkriptek |
| Találati lista (`results`) | ✓ | a valódi fájlokon | – | – | – | – | keresés, fájllista, parancs kimenete |
| Bővítmény-fájlrendszer | ✓ | – | – | – | – | – | WFX szerep |

## Archívumformátumok

| Formátum | Olvasás | Írás (új) | Módosítás | Jelszó |
| --- | --- | --- | --- | --- |
| ZIP (és jar, epub, docx…) | ✓ | ✓ | ✓ | olvasás; AES-írás és kötetekre bontás a telepített `7z`-vel |
| tar | ✓ | ✓ | ✓ | – |
| tar.gz / tgz | ✓ | ✓ | ✓ | – |
| tar.bz2 | ✓ | ✓ | ✓ | – |
| tar.zst | ✓ | ✓ | ✓ | – |
| tar.xz | ✓ | – | – | – |
| 7z | ✓ | a telepített `7z`-vel | – | olvasás; írás jelszóval (fájlnevekkel együtt) és kötetekre |
| RAR | ✓ | – | – | olvasás (RAR írása zárt formátum, nincs) |
| gz, bz2, xz, zst (egy fájl) | ✓ | – | – | – |
| bővítmény (WCX) | ✓ | – | – | – |
| MC extfs (deb, rpm, iso9660…) | ✓ | szkripttől függ | szkripttől függ | – |

Biztonság: abszolút útvonal, `..`, linken átvezető bejegyzés és kifelé mutató link kimarad; elemszám-, mélység- és
méretkorlát (alapból 1 000 000 bejegyzés, 64 szint, 1 TiB kibontva).

## Bővítményszerepek

| Szerep | TC megfelelő | Hol jelenik meg |
| --- | --- | --- |
| Tartalom (`IContentPlugin`) | WDX | információs panel |
| Néző (`IViewerPlugin`) | WLX | F3 néző, ha a beépített nem ismeri a fájlt |
| Archívum (`IArchivePlugin`) | WCX | Enter a fájlon (csak olvasás) |
| Fájlrendszer (`IFileSystemPlugin`) | WFX | Ctrl+F kapcsolatok |

A bővítmény külön folyamatban fut (JSON sorok stdin/stdout-on); a hívások időkorláttal futnak, összeomlás vagy lefagyás
után a gazda újraindul, sorozatos összeomlás után a bővítmény letiltódik. Protokollverzió: 1.
