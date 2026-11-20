#!/usr/bin/env bash
# Puts the current build into the test server and (re)starts it.
# The server gets a copy, because Jellyfin rewrites meta.json in its plugin folder and dist/ must stay
# exactly as built.
#
#   PLAYLIST_TOOLKIT_BUILD=<unpacked Playlist Toolkit build folder> ./testserver/deploy.sh
# installs that plugin as well (coexistence checks); without it the checks report SKIP.
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(dirname "$HERE")"
VERSION="${PLUGIN_VERSION:-$(sed -n 's:.*<PluginVersion[^>]*>\(.*\)</PluginVersion>.*:\1:p' "$ROOT/Directory.Build.props")}"
SOURCE="$ROOT/dist/Dislike_${VERSION}"
TARGET="$HERE/.state/plugin"
SECOND="$HERE/.state/playlisttoolkit"

if [ ! -f "$SOURCE/Jellyfin.Plugin.Dislike.dll" ]; then
    echo "No build found in $SOURCE - run ./build.sh first." >&2
    exit 1
fi

mkdir -p "$TARGET" "$HERE/config"
find "$HERE/config/data/plugins" -maxdepth 1 -type d -name 'Dislike_*' -empty -delete 2>/dev/null || true
find "$TARGET" -maxdepth 1 -type f -name '*.dll' -delete
cp "$SOURCE"/* "$TARGET"/

COMPOSE=(docker compose --project-directory "$HERE" -f "$HERE/docker-compose.yml")
if [ -n "${PLAYLIST_TOOLKIT_BUILD:-}" ]; then
    if ! ls "$PLAYLIST_TOOLKIT_BUILD"/*.dll >/dev/null 2>&1 || [ ! -f "$PLAYLIST_TOOLKIT_BUILD/meta.json" ]; then
        echo "PLAYLIST_TOOLKIT_BUILD must name a folder with the DLL and meta.json." >&2
        exit 1
    fi
    mkdir -p "$SECOND"
    find "$SECOND" -maxdepth 1 -type f -name '*.dll' -delete
    cp "$PLAYLIST_TOOLKIT_BUILD"/* "$SECOND"/
    COMPOSE+=(-f "$HERE/docker-compose.coexist.yml")
fi
# One fresh start that picks up the copied build (a second restart right after the first start
# interrupts the first-run setup).
"${COMPOSE[@]}" up -d --force-recreate
python3 "$HERE/setup.py"
