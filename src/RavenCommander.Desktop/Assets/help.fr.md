# Aide de RavenCommander

RavenCommander est un gestionnaire de fichiers à deux panneaux qui réunit les façons de travailler de Total Commander et
de Midnight Commander. Chaque action a son raccourci ; la palette de commandes **Alt+X** (F9 dans le profil MC) trouve
n’importe quelle commande par son nom. Le ruban en haut regroupe les commandes par thème (Accueil, Affichage, Outils,
Archives, Réseau ; les paramètres et l’aide se trouvent sous **Fichier**) ; la flèche à son extrémité droite le réduit
à ses onglets. Ce qui n’y figure pas (déplacement du curseur, historique…) a son raccourci et se trouve dans la palette. F9 affiche les touches d’accès du ruban (profil TC).

## Panneau

| Touche | Action |
| --- | --- |
| Tab | changer de panneau |
| Enter | entrer, ouvrir (archives comprises) |
| Backspace | répertoire parent |
| Insert / Space | sélectionner (Space : calcule aussi la taille du répertoire) |
| Num+ / Num− / Num* | sélectionner par masque, désélectionner, inverser |
| Ctrl+F3…F7 | trier par nom, extension, date, taille, non trié |
| Ctrl+H | fichiers cachés |
| Ctrl+F1 / Ctrl+F2 / Ctrl+Shift+F1 | vue brève, complète, en miniatures |
| Ctrl+B | vue à plat : les fichiers des sous-répertoires dans une seule liste (à nouveau : retour) |
| Ctrl+Q / Ctrl+Shift+I / Ctrl+F8 | vue rapide, informations, arborescence dans l’autre panneau |
| Ctrl+T / Ctrl+W | nouvel onglet, fermer l’onglet |
| Alt+F1 / Alt+F2 | volume dans le panneau gauche / droit |
| Ctrl+D | répertoires favoris |
| Ctrl+Alt+L | navigation liée (l’autre panneau suit) |

## Opérations sur les fichiers

| Touche | Action |
| --- | --- |
| F3 / F4 | visionneuse / éditeur |
| F5 / F6 | copier / déplacer (masque de cible possible : `*.bak` ; plusieurs cibles avec `;` : `/mnt/a; ~/b`) |
| Shift+F6 / F2 | renommer |
| F7 | nouveau répertoire |
| F8 / Shift+F8 | mettre à la corbeille / supprimer définitivement |
| Ctrl+M | renommage multiple (F2 modèles, F3 liste des noms dans l’éditeur externe) |
| Alt+Enter | propriétés (permissions, propriétaire, chattr) |
| Alt+F5 / Alt+F9 | compresser / décompresser |
| Ctrl+Shift+F3 | édition hexa |
| Ctrl+Shift+U | outils (découpage, sommes de contrôle, encodage en parties, impression…) |

## Recherche

La fenêtre de recherche **Alt+F7** cherche par nom, contenu (texte, mot entier, expression régulière, octets hexa),
taille et date ; le bouton « Envoyer au panneau » affiche les résultats dans un panneau où toutes les opérations sur les
fichiers portent sur les vrais fichiers. Elle trouve aussi les doublons. **Shift+F2** compare les répertoires des deux
panneaux, **Ctrl+Shift+D** compare deux fichiers.

## Visionneuse

Esc ferme · Space/PageDown page suivante · H hexa · W retour à la ligne · E encodage · F7 / F3 recherche · Ctrl+G aller
à une ligne, à un décalage `0x…` ou à un pourcentage · N / P fichier suivant / précédent · Ctrl+B / Alt+B signets ·
F suivi (tail) · T vue source ou mise en forme du Markdown et du HTML. Les fichiers texte `.gz`, `.bz2`, `.xz` et `.zst`
sont affichés décompressés.

## Éditeur

Ctrl+S enregistrer (l’encodage et les fins de ligne sont conservés) · Ctrl+F / Ctrl+H rechercher et remplacer ·
Ctrl+G ligne · Ctrl+F2 / F2 signet · Ctrl+B parenthèse correspondante · Ctrl+Space complétion · Ctrl+] ctags ·
Ctrl+Shift+R / Ctrl+Shift+P macro · Ctrl+Shift+X filtre · Alt+Q paragraphe · Insert écrasement · Ctrl+E encodage et
fins de ligne · Alt+glisser ou Alt+Shift+flèches : sélection en colonne (rectangulaire) ; la saisie, la suppression, la
copie et le collage s’appliquent à chacune de ses lignes · Ctrl+Z / Ctrl+Y annuler, rétablir.

## Ligne de commande et terminal

La ligne de commande sous les panneaux s’exécute dans le shell du terminal intégré ; **Ctrl+O** affiche ou masque le
terminal. La commande intégrée `cd` fonctionne aussi dans les archives et les emplacements distants. Macros : `%f` le
fichier sous le curseur, `%F` celui de l’autre panneau, `%d` / `%D` répertoires, `%s` / `%S` éléments sélectionnés,
`%t` / `%T` uniquement les éléments sélectionnés. Tab complète, Up/Down parcourent l’historique, Ctrl+Enter insère le
nom du fichier sous le curseur, Ctrl+Shift+Enter son chemin. Le panneau suit le répertoire du shell (bash, zsh, fish).

## Réseau et archives

**Ctrl+F** : connexions (SFTP, FTP, FTPS, GVfs), connexions actives, journal. **Ctrl+Shift+Y** : synchroniser. Enter
ouvre les archives ; les ZIP et la famille tar peuvent aussi être modifiés.

## Paramètres

**Ctrl+Alt+K** raccourcis (profil TC / MC, raccourcis personnels, conflits, retour aux réglages d’usine).
**Fichier → Paramètres → Langue** : English, Magyar, Deutsch, Français, Español, Português, 简体中文, 日本語, ou la langue
du système ; le changement prend effet après un redémarrage. **Fichier → Modifier le ruban** : le ruban peut être
modifié (onglets, groupes, boutons et leur taille). Les paramètres se trouvent dans
`~/.config/RavenCommander` ; la commande « Paramètres » permet de les exporter et de les importer. Ctrl+Plus /
Ctrl+Minus / Ctrl+0 : zoom.
