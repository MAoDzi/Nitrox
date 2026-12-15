#!/bin/bash
# Builds the Windows zips for the coop friend from the win-x64 Release build of the current commit:
#   dist/Nitrox-1.9-coop-Windows.zip                      full install (LISEZMOI shows the version)
#   dist/Nitrox-1.9-coop-MiseAJour-<from>-<to>-Windows.zip only the changed files, with "Mettre a jour Nitrox.bat"
# Usage: diag/windows-update/make-windows-zips.sh <previous full zip>
# The previous full zip is the one the friend has installed: the update is computed against it.
set -euo pipefail

REPO="$(cd "$(dirname "$0")/../.." && pwd)"
HERE="$REPO/diag/windows-update"
BUILD="$REPO/Nitrox.Launcher/bin/Release/net11.0/win-x64"
PREVIOUS_ZIP="${1:?usage: $0 <previous full Windows zip>}"
TO="$(git -C "$REPO" rev-parse --short=8 HEAD)"
[ -z "$(git -C "$REPO" status --porcelain)" ] || { echo "Uncommitted changes: commit first so the version matches the files" >&2; exit 1; }
[ -f "$BUILD/Nitrox.Launcher.exe" ] || { echo "No win-x64 build in $BUILD" >&2; exit 1; }
LC_ALL=C grep -q -a "$TO" "$BUILD/Nitrox.Launcher.dll" || { echo "The win-x64 build isn't from $TO: rebuild it" >&2; exit 1; }

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

# Previous version, as installed by the friend
mkdir "$WORK/old"
ditto -x -k "$PREVIOUS_ZIP" "$WORK/old"
FROM="$(grep -a -o -m1 '([0-9a-f]\{8\})' "$WORK/old/Nitrox-1.9-coop/LISEZMOI.txt" | tr -d '()')"
[ -n "$FROM" ] || { echo "No version in the previous zip's LISEZMOI" >&2; exit 1; }
[ "$FROM" != "$TO" ] || { echo "The previous zip is already $TO" >&2; exit 1; }

# New version: the build plus its LISEZMOI
mkdir -p "$WORK/new/Nitrox-1.9-coop"
ditto "$BUILD" "$WORK/new/Nitrox-1.9-coop"
python3 -I - "$HERE/LISEZMOI.txt" "$WORK/new/Nitrox-1.9-coop/LISEZMOI.txt" "$TO" <<'EOF'
import sys
template, target, version = sys.argv[1:]
raw = open(template, "rb").read()
assert raw.count(b"__VERSION__") == 1
# Windows line endings, whatever git did to the template
raw = raw.replace(b"\r\n", b"\n").replace(b"\n", b"\r\n")
open(target, "wb").write(raw.replace(b"__VERSION__", version.encode()))
EOF

# Update: files that are new or differ from the previous version
PKG="$WORK/update/Nitrox-MiseAJour-$TO"
mkdir -p "$PKG/maj/fichiers"
(cd "$WORK/new/Nitrox-1.9-coop" && find . -type f) | sed 's|^\./||' | sort | while IFS= read -r file; do
    if ! cmp -s "$WORK/new/Nitrox-1.9-coop/$file" "$WORK/old/Nitrox-1.9-coop/$file"; then
        mkdir -p "$PKG/maj/fichiers/$(dirname "$file")"
        cp "$WORK/new/Nitrox-1.9-coop/$file" "$PKG/maj/fichiers/$file"
    fi
done
removed="$(cd "$WORK/old/Nitrox-1.9-coop" && find . -type f | sed 's|^\./||' | while IFS= read -r file; do [ -e "$WORK/new/Nitrox-1.9-coop/$file" ] || echo "$file"; done)"
[ -z "$removed" ] || echo "Warning: files gone since $FROM, left in place by the update: $removed" >&2

python3 -I - "$HERE" "$PKG" "$FROM" "$TO" <<'EOF'
import sys
here, pkg, old, new = sys.argv[1:]
script = open(f"{here}/update.ps1", "rb").read()
assert script.startswith(b"\xef\xbb\xbf") and script.count(b"__FROM__") == 1 and script.count(b"__TO__") == 1
open(f"{pkg}/maj/update.ps1", "wb").write(script.replace(b"__FROM__", old.encode()).replace(b"__TO__", new.encode()))
readme = open(f"{here}/LISEZMOI - mise a jour.txt.in", encoding="utf-8").read().replace("__FROM__", old).replace("__TO__", new)
open(f"{pkg}/LISEZMOI - mise a jour.txt", "wb").write(b"\xef\xbb\xbf" + readme.replace("\n", "\r\n").encode("utf-8"))
EOF
# cmd needs Windows line endings, whatever git did to the file
python3 -I -c 'import sys; raw = open(sys.argv[1], "rb").read().replace(b"\r\n", b"\n"); open(sys.argv[2], "wb").write(raw.replace(b"\n", b"\r\n"))' \
    "$HERE/Mettre a jour Nitrox.bat" "$PKG/Mettre a jour Nitrox.bat"

mkdir -p "$REPO/dist"
rm -f "$REPO/dist/Nitrox-1.9-coop-Windows.zip" "$REPO"/dist/Nitrox-1.9-coop-MiseAJour-*-Windows.zip
(cd "$WORK/new" && ditto -c -k --keepParent Nitrox-1.9-coop "$REPO/dist/Nitrox-1.9-coop-Windows.zip")
(cd "$WORK/update" && ditto -c -k --keepParent "Nitrox-MiseAJour-$TO" "$REPO/dist/Nitrox-1.9-coop-MiseAJour-$FROM-$TO-Windows.zip")
echo "Update $FROM -> $TO: $(find "$PKG/maj/fichiers" -type f | wc -l | tr -d ' ') files"
find "$PKG/maj/fichiers" -type f | sed "s|$PKG/maj/fichiers/||" | sort
ls -lh "$REPO/dist"
