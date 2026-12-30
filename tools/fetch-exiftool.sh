#!/usr/bin/env bash
set -euo pipefail

# Reproducible ExifTool downloader and cache helper (reads tools/exiftool-manifest.json).
# Usage:
#   ./tools/fetch-exiftool.sh [platform-rid] [cache-dir]
# Examples:
#   ./tools/fetch-exiftool.sh
#   ./tools/fetch-exiftool.sh osx-arm64 .cache/exiftool

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
MANIFEST="${EXIFTOOL_MANIFEST:-$SCRIPT_DIR/exiftool-manifest.json}"

detect_rid() {
  local os arch
  os="$(uname -s)"
  arch="$(uname -m)"
  case "$os" in
    Darwin)
      case "$arch" in
        arm64|aarch64) echo "osx-arm64" ;;
        x86_64) echo "osx-x64" ;;
        *) echo "Unsupported macOS architecture: $arch" >&2; exit 1 ;;
      esac
      ;;
    Linux)
      case "$arch" in
        x86_64|amd64) echo "linux-x64" ;;
        arm64|aarch64) echo "linux-arm64" ;;
        *) echo "Unsupported Linux architecture: $arch" >&2; exit 1 ;;
      esac
      ;;
    *)
      echo "Unsupported OS: $os (use fetch-exiftool.ps1 on Windows)" >&2
      exit 1
      ;;
  esac
}

RID="${1:-$(detect_rid)}"
CACHE_ROOT="${2:-${TIDYMEMO_EXIFTOOL_CACHE:-$REPO_ROOT/.cache/exiftool}}"

if ! command -v python3 >/dev/null 2>&1; then
  echo "python3 is required to parse $MANIFEST" >&2
  exit 1
fi

read_manifest() {
  python3 - "$MANIFEST" "$RID" <<'PY'
import json, sys
manifest_path, rid = sys.argv[1], sys.argv[2]
with open(manifest_path, "r", encoding="utf-8") as f:
    data = json.load(f)
platform = data["platforms"].get(rid)
if not platform:
    sys.stderr.write(f"Platform '{rid}' not found in {manifest_path}\n")
    sys.exit(1)
print(data["version"])
print(platform["archiveName"])
print(platform["sha256"])
print(platform["executableRelativePath"])
for u in platform["urls"]:
    print("URL:" + u)
PY
}

LINES=()
while IFS= read -r line; do
  LINES+=("$line")
done < <(read_manifest)

VERSION="${LINES[0]}"
ARCHIVE_NAME="${LINES[1]}"
EXPECTED_SHA="${LINES[2]}"
EXEC_REL="${LINES[3]}"
URLS=()
for ((i=4; i<${#LINES[@]}; i++)); do
  URLS+=("${LINES[$i]#URL:}")
done

ARCHIVE_DIR="$CACHE_ROOT/archives/$VERSION"
INSTALL_DIR="$CACHE_ROOT/install/$VERSION/$RID"
ARCHIVE_PATH="$ARCHIVE_DIR/$ARCHIVE_NAME"
MARKER_PATH="$INSTALL_DIR/.verified.sha256"
EXEC_PATH="$INSTALL_DIR/$EXEC_REL"

sha256_file() {
  if command -v sha256sum >/dev/null 2>&1; then
    sha256sum "$1" | awk '{print $1}'
  else
    shasum -a 256 "$1" | awk '{print $1}'
  fi
}

if [[ -f "$EXEC_PATH" && -f "$MARKER_PATH" ]] && [[ "$(cat "$MARKER_PATH")" == "$EXPECTED_SHA" ]]; then
  echo "$EXEC_PATH"
  exit 0
fi

mkdir -p "$ARCHIVE_DIR"

if [[ -f "$ARCHIVE_PATH" ]]; then
  ACTUAL_SHA="$(sha256_file "$ARCHIVE_PATH")"
  if [[ "$ACTUAL_SHA" != "$EXPECTED_SHA" ]]; then
    echo "Cached archive checksum mismatch; re-downloading..." >&2
    rm -f "$ARCHIVE_PATH"
  fi
fi

if [[ ! -f "$ARCHIVE_PATH" ]]; then
  TMP_ARCHIVE="$ARCHIVE_PATH.download.$$"
  DOWNLOADED=0
  for URL in "${URLS[@]}"; do
    echo "Downloading ExifTool $VERSION from $URL..." >&2
    if curl -fsSL --retry 3 -o "$TMP_ARCHIVE" "$URL"; then
      ACTUAL_SHA="$(sha256_file "$TMP_ARCHIVE")"
      if [[ "$ACTUAL_SHA" == "$EXPECTED_SHA" ]]; then
        mv "$TMP_ARCHIVE" "$ARCHIVE_PATH"
        DOWNLOADED=1
        break
      else
        echo "Checksum mismatch from $URL (expected $EXPECTED_SHA, got $ACTUAL_SHA)" >&2
        rm -f "$TMP_ARCHIVE"
      fi
    else
      rm -f "$TMP_ARCHIVE"
    fi
  done
  if [[ "$DOWNLOADED" -ne 1 ]]; then
    echo "Failed to download verified ExifTool $VERSION archive." >&2
    exit 1
  fi
fi

STAGING_DIR="$INSTALL_DIR.staging.$$"
rm -rf "$STAGING_DIR"
mkdir -p "$STAGING_DIR"
tar -xzf "$ARCHIVE_PATH" --strip-components=1 -C "$STAGING_DIR"
chmod +x "$STAGING_DIR/$EXEC_REL"

if ! "$STAGING_DIR/$EXEC_REL" -ver >/dev/null 2>&1; then
  rm -rf "$STAGING_DIR"
  echo "Extracted ExifTool failed verification (-ver)." >&2
  exit 1
fi

printf '%s' "$EXPECTED_SHA" > "$STAGING_DIR/.verified.sha256"
rm -rf "$INSTALL_DIR"
mkdir -p "$(dirname "$INSTALL_DIR")"
mv "$STAGING_DIR" "$INSTALL_DIR"

echo "$EXEC_PATH"
