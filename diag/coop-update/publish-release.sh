#!/bin/bash
# Publishes the Windows build of HEAD as a release of the coop fork on GitHub. Launchers of that build or later find it at startup
# (CoopUpdateService) and offer to install it.
# It also writes dist/Installer Nitrox coop.bat: double-clicked on Windows, it installs the latest release in place of the old Nitrox.
# Usage: diag/coop-update/publish-release.sh <notes file> [--dry-run <folder>]
#   <notes file>  what changed, in plain words: shown on the release page and to the player before installing.
#   --dry-run     writes the zip, the manifest and its signature into <folder> without publishing anything.
# Needs: a clean tree; dist/Nitrox-1.9-coop-Windows.zip made from HEAD by diag/windows-update/make-windows-zips.sh; HEAD pushed to the
# fork (the release's tag points at it, so the published files match published source); the signing key; gh logged in to the fork.
set -euo pipefail

REPO_DIR=$(cd "$(dirname "$0")/../.." && pwd)
FORK=MAoDzi/Nitrox
KEY="${NITROX_COOP_UPDATE_KEY:-$HOME/.config/nitrox-coop/coop-update-key.pem}"
ZIP="$REPO_DIR/dist/Nitrox-1.9-coop-Windows.zip"
NOTES_FILE=${1:?"usage: $0 <notes file> [--dry-run <folder>]"}
DRY_RUN_DIR=""
if [ "${2:-}" = "--dry-run" ]; then
    DRY_RUN_DIR=${3:?"--dry-run needs a folder"}
fi

# A dry run only warns about what would stop a real one, so it can be tried before committing
check() {
    if [ -n "$DRY_RUN_DIR" ]; then
        echo "Warning (dry run): $1" >&2
    else
        echo "$1" >&2
        exit 1
    fi
}

cd "$REPO_DIR"
[ -f "$KEY" ] || { echo "Signing key not found: $KEY" >&2; exit 1; }
[ -s "$NOTES_FILE" ] || { echo "Notes file missing or empty: $NOTES_FILE" >&2; exit 1; }
[ -f "$ZIP" ] || { echo "$ZIP is missing: run diag/windows-update/make-windows-zips.sh first" >&2; exit 1; }
[ -z "$(git status --porcelain)" ] || check "Uncommitted changes: commit first so the release matches its source"

COMMIT=$(git rev-parse HEAD)
SHORT=$(git rev-parse --short=8 HEAD)
TAG="coop-$(git rev-list --count HEAD)-$SHORT"
ASSET="Nitrox-coop-Windows-$SHORT.zip"

# The zip must hold the launcher built from HEAD: its commit is embedded in Nitrox.Launcher.dll
python3 -I - "$ZIP" "$COMMIT" <<'EOF' || check "$ZIP wasn't built from HEAD: run diag/windows-update/make-windows-zips.sh again"
import sys, zipfile
archive = zipfile.ZipFile(sys.argv[1])
launcher = next(name for name in archive.namelist() if name.count("/") == 1 and name.endswith("/Nitrox.Launcher.dll"))
sys.exit(0 if sys.argv[2].encode() in archive.read(launcher) else 1)
EOF

OUT=${DRY_RUN_DIR:-$(mktemp -d)}
mkdir -p "$OUT"
cp "$ZIP" "$OUT/$ASSET"
SHA256=$(shasum -a 256 "$OUT/$ASSET" | cut -d' ' -f1)
SIZE=$(stat -f%z "$OUT/$ASSET")
TITLE="Nitrox 1.9 coop du $(date +%d/%m/%Y) à $(date +%Hh%M)"

python3 -I - "$COMMIT" "$TITLE" "$NOTES_FILE" "https://github.com/$FORK/releases/download/$TAG/$ASSET" "$SHA256" "$SIZE" > "$OUT/coop-update.json" <<'EOF'
import json, sys
from datetime import datetime
commit, title, notes_file, url, sha256, size = sys.argv[1:]
manifest = {
    "commit": commit,
    "publishedAt": datetime.now().astimezone().isoformat(timespec="seconds"),
    "title": title,
    "notes": open(notes_file, encoding="utf-8").read().strip(),
    "downloads": {"windows-x64": {"url": url, "sha256": sha256.upper(), "size": int(size)}},
}
print(json.dumps(manifest, ensure_ascii=False, indent=2))
EOF

# Installer for a first install or a repair, also handed to the player directly; cmd needs Windows line endings
python3 -I -c 'import sys; raw = open(sys.argv[1], "rb").read().replace(b"\r\n", b"\n"); open(sys.argv[2], "wb").write(raw.replace(b"\n", b"\r\n"))' \
    "$REPO_DIR/diag/coop-update/Installer Nitrox coop.bat" "$OUT/Installer-Nitrox-coop.bat"
cp "$OUT/Installer-Nitrox-coop.bat" "$REPO_DIR/dist/Installer Nitrox coop.bat"

openssl dgst -sha256 -sign "$KEY" -out "$OUT/coop-update.json.sig" "$OUT/coop-update.json"
openssl dgst -sha256 -verify <(openssl ec -in "$KEY" -pubout 2>/dev/null) -signature "$OUT/coop-update.json.sig" "$OUT/coop-update.json" >/dev/null ||
    { echo "The signature doesn't verify" >&2; exit 1; }

if [ -n "$DRY_RUN_DIR" ]; then
    echo "Dry run, nothing published. Files in $OUT:"
    ls -la "$OUT"
    exit 0
fi

gh api "repos/$FORK/commits/$COMMIT" --silent 2>/dev/null ||
    { echo "$SHORT isn't on github.com/$FORK yet: push the branch first" >&2; exit 1; }
gh release create "$TAG" --repo "$FORK" --target "$COMMIT" --title "$TITLE" --notes-file "$NOTES_FILE" --latest \
    "$OUT/$ASSET" "$OUT/coop-update.json" "$OUT/coop-update.json.sig" "$OUT/Installer-Nitrox-coop.bat"

# What the launchers will download
if curl -fsSL "https://github.com/$FORK/releases/latest/download/coop-update.json" | cmp -s - "$OUT/coop-update.json"; then
    echo "Published $TAG: launchers will offer it at their next start"
else
    echo "Published $TAG, but the latest release on GitHub serves another manifest: check https://github.com/$FORK/releases" >&2
    exit 1
fi
