#!/bin/bash
# real_dump.sh [install] [map]: mirrors the T6Content sources at HEAD, builds XAnimRealDump against the mirror and
# writes Data/xanim_real_clips.json.gz (the input of real_oracle.py). No shared project is built.
set -e
HERE="$(cd "$(dirname "$0")" && pwd)"
PROJECT="$(cd "$HERE/../.." && pwd)"
REPO="$(cd "$PROJECT/../.." && pwd)"
INSTALL="${1:-C:/Program Files (x86)/Steam/steamapps/common/Call of Duty Black Ops II}"
MAP="${2:-mp_raid}"
MIRROR="$PROJECT/Intermediate/XAnimRealMirror"
rm -rf "$MIRROR"
mkdir -p "$MIRROR"
(cd "$REPO" && git archive HEAD projects/BlackOps2CSharp/Plugins/T6Content/Source/T6Content | tar -x -C "$MIRROR" --strip-components=5)
cd "$HERE"
cmd //c "start /belownormal /wait /b dotnet build XAnimRealDump.csproj -c Release -m:2 -nologo -v:q -clp:ErrorsOnly" < /dev/null
"$PROJECT/Binaries/XAnimRealDump/XAnimRealDump.exe" "$INSTALL" "$MAP" "$HERE/Data/xanim_real_clips.json.gz"
