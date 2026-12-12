#!/usr/bin/env bash
# Usage: GAME="/path/to/My Summer Car" ./build.sh
set -e
GAME="${GAME:-$HOME/.steam/steam/steamapps/common/My Summer Car}"
M="$GAME/mysummercar_Data/Managed"
mcs -target:library -nostdlib -noconfig -out:FlyingBoat.dll \
  -r:"$M/mscorlib.dll" -r:"$M/System.dll" -r:"$M/System.Core.dll" \
  -r:"$M/UnityEngine.dll" -r:"$M/MSCLoader.dll" src/FlyingBoat.cs
echo "OK -> FlyingBoat.dll (copy it to \"$GAME/Mods/\")"
