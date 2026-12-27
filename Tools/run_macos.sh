#!/bin/sh
# Launch the managed retail-content client from any working directory.
set -eu

PROJECT_ROOT="$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)"
ENGINE_ROOT="$(CDPATH= cd -- "$PROJECT_ROOT/../.." && pwd)"

if [ "${1:-}" = --help ]; then
    echo "Usage: $0 [launcher arguments]"
    echo "  No arguments: retail multiplayer front end."
    echo "  +map mp_raid: launch Raid directly."
    echo "  T6_GAME_DIR overrides main/GameDirectory.txt and the Desktop default."
    echo "  DOTNET_ROOT overrides automatic .NET discovery."
    echo "  FERRITE_LAUNCHER overrides the launcher (default bin/posix/Release/FerriteLauncher)."
    exit 0
fi

if [ "$(uname -s)" != Darwin ]; then
    echo "This entry point requires macOS." >&2
    exit 1
fi

if [ -n "${DOTNET_ROOT:-}" ]; then
    if [ ! -x "$DOTNET_ROOT/dotnet" ]; then
        echo "DOTNET_ROOT has no executable dotnet: $DOTNET_ROOT" >&2
        exit 1
    fi
    PATH="$DOTNET_ROOT:$PATH"
elif ! command -v dotnet >/dev/null 2>&1; then
    for sdk_root in "$HOME/.dotnet" /usr/local/share/dotnet /opt/homebrew/share/dotnet; do
        if [ -x "$sdk_root/dotnet" ]; then
            DOTNET_ROOT="$sdk_root"
            PATH="$DOTNET_ROOT:$PATH"
            export DOTNET_ROOT
            break
        fi
    done
fi
export PATH
if ! command -v dotnet >/dev/null 2>&1; then
    echo "Install the native .NET 11 SDK, or set DOTNET_ROOT to its directory." >&2
    exit 1
fi
if ! dotnet --list-runtimes | grep -q '^Microsoft.NETCore.App 10\.'; then
    echo "The selected dotnet installation needs Microsoft.NETCore.App 10." >&2
    exit 1
fi

if [ -z "${T6_GAME_DIR:-}" ]; then
    if [ -f "$PROJECT_ROOT/main/GameDirectory.txt" ]; then
        T6_GAME_DIR="$(head -n 1 "$PROJECT_ROOT/main/GameDirectory.txt" | tr -d '\r')"
        case "$T6_GAME_DIR" in
            /*) ;;
            *) T6_GAME_DIR="$PROJECT_ROOT/main/$T6_GAME_DIR" ;;
        esac
    else
        T6_GAME_DIR="$HOME/Desktop/Call of Duty Black Ops II"
    fi
fi
export T6_GAME_DIR
if [ ! -d "$T6_GAME_DIR/zone/all" ]; then
    echo "BO2 content directory has no zone/all: $T6_GAME_DIR" >&2
    exit 1
fi

# FerriteLauncher is the generic .femproj launcher the platform checklist names. FERRITE_LAUNCHER overrides it.
LAUNCHER="${FERRITE_LAUNCHER:-$ENGINE_ROOT/bin/posix/Release/FerriteLauncher}"
if [ ! -x "$LAUNCHER" ] || [ ! -f "$PROJECT_ROOT/Binaries/Managed/BlackOps2CSharp.dll" ] ||
   [ ! -f "$PROJECT_ROOT/Binaries/Managed/libnethost.dylib" ]; then
    echo "Build the native Release launcher and this project's managed modules first; see main/README.md." >&2
    exit 1
fi
cd "$(dirname -- "$LAUNCHER")"
exec "$LAUNCHER" "--project=$PROJECT_ROOT/BlackOps2CSharp.femproj" "--engine-root=$ENGINE_ROOT" "$@"
