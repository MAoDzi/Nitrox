#!/bin/sh
# Launches one more Subnautica instance with Nitrox on this Mac, in a 1280x720 window, so two players can be tested on one machine.
# Prerequisite: "Play multiplayer" was used at least once from the Nitrox launcher (it installs Nitrox into the game).
# The extra instance writes its Unity log to Player-client2.log (or $UNITY_LOG) and leaves the normal screen settings as they were,
# even with several instances running at once.
set -eu

GAME_APP="$HOME/Library/Application Support/Steam/steamapps/common/Subnautica/Subnautica.app"
REPO_DIR=$(cd "$(dirname "$0")/.." && pwd)
LAUNCHER_DIR="${NITROX_LAUNCHER_DIR:-$REPO_DIR/Nitrox.Launcher/bin/Release/net11.0/osx-arm64/bundle/Nitrox.app/Contents/MacOS}"
UNITY_LOG="${UNITY_LOG:-$HOME/Library/Logs/Unknown Worlds/Subnautica/Player-client2.log}"
PREFS_DOMAIN="unity.Unknown Worlds.Subnautica"

if [ ! -x "$GAME_APP/Contents/MacOS/Subnautica" ]; then
    echo "Subnautica est introuvable : $GAME_APP" >&2
    exit 1
fi
if [ ! -f "$LAUNCHER_DIR/lib/net472/NitroxPatcher.dll" ]; then
    echo "Nitrox est introuvable : $LAUNCHER_DIR" >&2
    exit 1
fi
if [ ! -f "$GAME_APP/Contents/Resources/Data/Managed/NitroxPatcher.dll" ]; then
    echo "Nitrox n'est pas installé dans le jeu : lance d'abord « Play multiplayer » depuis le lanceur Nitrox." >&2
    exit 1
fi

# Unity saves the window size in the shared preferences when it quits. The first instance keeps the original values in a file
# and the last instance to quit puts them back, so the normal game does not start in a small window next time. Each instance
# saving and restoring its own copy breaks when several run at once: a later one would save values an earlier one had changed.
SETTINGS_BACKUP="$HOME/Library/Application Support/Nitrox/second-client-screen-settings.txt"
if [ ! -f "$SETTINGS_BACKUP" ]; then
    for key in "Screenmanager Fullscreen mode" "Screenmanager Resolution Width" "Screenmanager Resolution Height" "Screenmanager Resolution Use Native"; do
        if value=$(defaults read "$PREFS_DOMAIN" "$key" 2>/dev/null); then
            printf '%s=%s\n' "$key" "$value"
        fi
    done > "$SETTINGS_BACKUP"
fi

restore_settings() {
    # Another extra instance still running restores them when it quits
    if pgrep -f -- "Subnautica.app/Contents/MacOS/Subnautica --nitrox .* -screen-width 1280" >/dev/null; then
        return
    fi
    [ -f "$SETTINGS_BACKUP" ] || return
    while IFS='=' read -r key value; do
        [ -n "$key" ] && defaults write "$PREFS_DOMAIN" "$key" -int "$value"
    done < "$SETTINGS_BACKUP"
    rm -f "$SETTINGS_BACKUP"
}
trap restore_settings EXIT

echo "Lancement d'un Subnautica supplémentaire avec Nitrox (journal Unity : $UNITY_LOG)"
NITROX_PACKET_TRACE="${NITROX_PACKET_TRACE:-1}" NITROX_LAUNCHER_PATH="$LAUNCHER_DIR" NITROX_HOST_HOME="$HOME" SteamAppId=264710 SteamGameId=264710 \
    "$GAME_APP/Contents/MacOS/Subnautica" \
    --nitrox "$LAUNCHER_DIR" --nitrox-host-home "$HOME" -vrmode none \
    -screen-fullscreen 0 -screen-width 1280 -screen-height 720 \
    -logFile "$UNITY_LOG" "$@"
