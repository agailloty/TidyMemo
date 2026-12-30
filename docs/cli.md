# TidyMemo — Guide complet de l'interface en ligne de commande (CLI)

TidyMemo dispose d'une interface en ligne de commande à **parité complète** avec son interface graphique Studio. Toutes les fonctionnalités des 4 ateliers (**Médias & Renommage**, **EXIF & GPS**, **Vidéos**, **SlideTune**) ainsi que la configuration des moteurs locaux (**FFmpeg** et **ExifTool**) peuvent être exécutées depuis un terminal ou un script.

> [!TIP]
> Dans l'interface graphique, le menu **Outils → Copier la commande CLI équivalente** (ou le bouton `>_ CLI` dans la barre de menus) génère automatiquement la commande correspondant aux réglages actuels de votre atelier.

---

## Utilisation générale & Conventions

```shell
# Sans argument : ouvre l'interface graphique Studio
TidyMemo

# Aide générale ou par commande
TidyMemo --help
TidyMemo <commande> --help
TidyMemo --version

# Syntaxe générale
TidyMemo <commande> <sous-commande> [chemins...] [options]
```

### Options transversales
| Option | Effet |
|---|---|
| `--help`, `-h` | Affiche l'aide de la commande courante. |
| `--version`, `-V` | Affiche la version de TidyMemo. |
| `--json` | Sortie structurée au format JSON (compatible scripts, `jq`, CI). |
| `--dry-run` | Simule l'opération et affiche les résultats sans modifier aucun fichier. |
| `--quiet`, `-q` | Réduit la sortie standard (utile en script). |
| `--recursive`, `-r` | Parcourt également les sous-dossiers. |

### Codes de sortie
| Code | Signification |
|---|---|
| `0` | Succès |
| `1` | Erreur d'exécution (ex. échec FFmpeg/ExifTool, aucun média trouvé, élément introuvable) |
| `2` | Arguments invalides ou outil requis non configuré |
| `130` | Opération annulée par l'utilisateur (`Ctrl+C`) |

---

## 1. `images` — Renommage, organisation en dossiers & Explorateur EXIF

Alias : `rename`.

### Lister les modèles intégrés
```shell
TidyMemo images patterns
TidyMemo images patterns --json
```

### Lister les jetons EXIF disponibles (parité Explorateur EXIF)
```shell
TidyMemo images exif-tokens ./Vacances --recursive
TidyMemo images exif-tokens ./Vacances --recursive --json
```

### Prévisualiser ou appliquer un renommage
```shell
# Aperçu sans modification
TidyMemo images preview ./Vacances --recursive --pattern YYYY-MM-DD_HHMMSS

# Renommage réel + classement automatique par Année/Mois
TidyMemo images rename ./Vacances --recursive \
  --date-source taken \
  --pattern YYYY-MM-DD_HHMMSS \
  --organize \
  --folder-pattern "%year%/%month%"

# Format personnalisé avec jetons EXIF & date (simulation --dry-run)
TidyMemo images rename ./Vacances \
  --pattern "%datetaken,YYYY-MM-DD%_%camera_model%" \
  --dry-run --json
```

#### Options `images preview` / `images rename`
| Option | Valeurs / Défaut | Description |
|---|---|---|
| `--recursive`, `-r` | flag | Inclut les sous-dossiers. |
| `--date-source` | `taken` (défaut), `created`, `modified` | Date utilisée (repli automatique sur la date de création si l'EXIF est absent). |
| `--pattern` | `YYYY-MM-DD_HHMMSS` (défaut) | Nom d'un modèle intégré (`images patterns`) ou chaîne de jetons (`%datetaken%`, `%year%`, `%month%`, `%monthname%`, tout jeton EXIF). |
| `--custom-date-format` | ex. `YYYY-MM-DD_HHMMSS` | Format de date personnalisé. |
| `--organize` | flag | Déplace les fichiers dans une arborescence générée. |
| `--folder-pattern` | `%year%/%month%` (défaut) | Modèle de sous-dossiers (supporte dates & jetons EXIF). |
| `--dry-run` | flag | Prévisualise sans déplacer ni renommer (toujours actif sur `preview`). |
| `--json` | flag | Retourne le rapport JSON complet. |

---

## 2. `exif` — Métadonnées EXIF/IPTC/XMP, GPS, Favoris & Synchronisation de traces

Alias : `gps`. Fonctionne sur **photos et vidéos** (EXIF, XMP, IPTC, QuickTime Keys/UserData).

### Inspecter les métadonnées
```shell
# Résumé de tous les médias d'un dossier
TidyMemo exif inspect ./Photos --recursive

# Uniquement les fichiers sans GPS, sortie JSON
TidyMemo exif inspect ./Photos --filter missing-gps --json

# Rechercher des tags spécifiques (ex. GPS, QuickTime, Model)
TidyMemo exif inspect ./Photos/IMG_001.JPG --tag-filter GPS
```

### Définir des coordonnées GPS et/ou la localisation IPTC/XMP
Accepte les coordonnées décimales, DMS ou une URL Google Maps via `--coords`, ou `--lat`/`--lon` séparés.
```shell
TidyMemo exif set-gps ./Photos --recursive \
  --coords "48.858370, 2.294481" --alt 35 --direction 142 \
  --sublocation "Champ de Mars" --city "Paris" --state "Île-de-France" \
  --country "France" --country-code "FRA"

# Ou depuis un lien Google Maps
TidyMemo exif set-gps ./IMG_001.JPG --coords "https://maps.google.com/?q=48.8584,2.2945"
```

### Copier ou supprimer les coordonnées GPS
```shell
TidyMemo exif copy-gps --from ./ref.jpg --to ./lot1.jpg ./lot2.jpg --include-location
TidyMemo exif remove-gps ./Photos --recursive --dry-run
```

### Définir ou décaler les dates de prise de vue
```shell
# Définir une date exacte
TidyMemo exif set-date ./Photos --date "2026-08-14 16:30:00"

# Corriger un décalage d'horloge d'appareil (+2h -15m)
TidyMemo exif shift-date ./Photos --hours 2 --minutes -15 --seconds 0
```

### Éditer les métadonnées descriptives et des tags ExifTool personnalisés
```shell
TidyMemo exif set-meta ./Photos \
  --title "Été en Bretagne" \
  --description "Coucher de soleil sur la côte" \
  --artist "Alex" \
  --copyright "© 2026 Alex" \
  --keywords "vacances,bretagne,mer" \
  --rating 5 \
  --tag "EXIF:UserComment=Boîtier principal"
```

### Synchroniser avec une trace GPS (GPX / KML / NMEA)
```shell
# Aperçu des correspondances sans écriture
TidyMemo exif sync-track ./Rando --track ./trace.gpx --tz 2 --max-gap 15 --dry-run

# Application réelle (interpolation linéaire, uniquement fichiers sans GPS)
TidyMemo exif sync-track ./Rando --track ./trace.gpx \
  --tz 2 --clock-offset -30 \
  --interpolation linear \
  --only-missing-gps
```

#### Options spécifiques `exif sync-track`
| Option | Défaut | Description |
|---|---|---|
| `--track <fichier>` | *(requis, répétable)* | Chemin vers un fichier `.gpx`, `.kml` ou `.nmea`. |
| `--tz <heures>` | fuseau local | Décalage UTC du boîtier (ex. `2`, `-5`, `5.5`). |
| `--clock-offset <sec>` | `0` | Correction fine de l'horloge en secondes. |
| `--max-gap <min>` | `10` | Écart maximum autorisé avec un point de trace. |
| `--ignore-max-gap` | flag | Ignore la limite d'écart temporel. |
| `--interpolation` | `linear` | `linear` ou `nearest`. |
| `--no-exif-offset` | flag | Ignore le fuseau horaire déjà stocké dans l'EXIF. |
| `--only-missing-gps` | flag | Ne touche qu'aux fichiers sans coordonnées GPS. |

### Gérer les lieux GPS favoris (`exif favorites`)
```shell
TidyMemo exif favorites add --name "Tour Eiffel" --coords "48.85837, 2.29448" --city "Paris" --country "France" --category "Repères"
TidyMemo exif favorites list --search Paris --json
TidyMemo exif favorites apply ./Photos --name "Tour Eiffel"
TidyMemo exif favorites export ./favoris.json
TidyMemo exif favorites import ./favoris.json
TidyMemo exif favorites delete --name "Tour Eiffel"
```

#### Options communes d'écriture `exif`
`--exiftool <chemin>`, `--backups` (conserve `_original`), `--no-preserve-date` (désactive `-P`), `--dry-run`, `--json`, `--quiet`.

---

## 3. `video` — Boîte à outils vidéo par lots

Alias : `videos`. Les originaux ne sont jamais modifiés ; les fichiers générés sont placés dans le sous-dossier configuré (`Final` par défaut).

### Lister les préréglages et codecs
```shell
TidyMemo video presets
TidyMemo video presets --json
```

### Compresser
```shell
# Avec un préréglage (auto, compact, very-high, high, balanced, reduced, minimum, 1080p, 720p, social)
TidyMemo video compress ./Videos --recursive --preset balanced --codec h265

# Réglages FFmpeg avancés (CRF + preset encodeur)
TidyMemo video compress ./clip.mp4 --crf 24 --encoder-preset slow --codec h264 --output-subfolder Compresses --suffix "_opt"
```

### Accélérer (audio synchronisé)
```shell
TidyMemo video speed ./timelapse.mp4 --factor 2.5
```

### Convertir de format (`mp4`, `mkv`, `mov`, `webm`, `avi`)
```shell
TidyMemo video convert ./Videos --format mp4 --recursive
```

### Exporter en GIF (avec accélération optionnelle)
```shell
TidyMemo video gif ./clip.mp4 --width 640 --fps 12
TidyMemo video gif ./clip.mp4 --width 480 --fps 15 --speed 2
```

#### Options communes `video`
`--recursive` (`-r`), `--output-subfolder <nom>`, `--suffix <texte>`, `--no-suffix`, `--ffmpeg <chemin>`, `--dry-run`, `--json`, `--quiet`.

---

## 4. `slideshow` — Diaporamas SlideTune (projets & création directe)

Alias : `slidetune`.

### Lister les transitions FFmpeg et les effets Photo Motion
```shell
TidyMemo slideshow transitions
TidyMemo slideshow motions --json
```

### Rendre un projet `.slidetune` existant
```shell
TidyMemo slideshow render ./vacances.slidetune
TidyMemo slideshow render ./vacances.slidetune --output ./export/vacances.mp4 --ffmpeg /usr/local/bin/ffmpeg

# Syntaxes historiques toujours prises en charge :
TidyMemo ./vacances.slidetune
TidyMemo --render ./vacances.slidetune --output ./export/vacances.mp4
```

### Créer un diaporama directement depuis des images/dossiers (et/ou sauvegarder un `.slidetune`)
```shell
TidyMemo slideshow create ./Photos --recursive \
  --output ./vacances.mp4 \
  --save-project ./vacances.slidetune \
  --sort exif-date \
  --resolution 1080p \
  --duration 3.5 --fps 30 --quality 18 --encoder-preset medium \
  --mode background --bg-type gradient --bg-color "#16181B" --bg-end-color "#173F33" --bg-gradient-dir diagonal \
  --scale 0.85 --border --border-width 8 --border-color "#FFFFFF" --shadow \
  --transition-mode native --transition fade --transition-duration 0.8 \
  --motion-mode random-kenburns --motion-intensity normal --motion-easing ease-in-out --motion-seed 42 \
  --audio ./musique.mp3 --volume 0.6
```

#### Résolutions raccourcies (`--resolution`)
`1080p` (`1920x1080`), `720p` (`1280x720`), `portrait` (`1080x1920`), `square` (`1080x1080`), `4k` (`3840x2160`), ou personnalisée `LargeurxHauteur` (ex. `2560x1440`).

---

## 5. `config` — Configuration & installation des moteurs locaux

Alias : `settings`.

```shell
# Consulter la configuration actuelle
TidyMemo config show
TidyMemo config show --json

# Modifier les paramètres
TidyMemo config set \
  --language fr \
  --theme dark \
  --output-subfolder Final \
  --exiftool-preserve-date true \
  --exiftool-backups false \
  --video-enabled true

# Télécharger ou détecter les moteurs automatiquement
TidyMemo config setup-ffmpeg
TidyMemo config setup-exiftool            # Téléchargement vérifié SHA-256 via le manifeste
TidyMemo config setup-exiftool --detect   # Détection d'un ExifTool déjà installé/en cache
```
