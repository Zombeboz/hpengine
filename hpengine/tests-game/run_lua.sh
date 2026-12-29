#!/bin/sh
# NOT ORIGINAL (Lua): one Lua case in the real game (Harry Potter 2), without a visible window.
#   sh hpengine/tests-game/run_lua.sh <case> <map> <ticks> [more HPEngine arguments]
# Runs mods/<case> and passes when its log has "[lua] [<case>] PASS" and neither "[lua] [<case>] FAIL" nor
# "[lua] internal error:".
# In the case folder:
#   args.txt    more HPEngine arguments, one per line. @CASE@: the case folder
#   expect.txt  lines the log must have
#   before.txt  arguments of a run before, on the same map and saves but without the mod, unless they name it (--lua @CASE@)
#   stale.json  the mod data that save 0 has before that run
#   window.txt  a window script (hpengine/CoreThread.cs) instead of the warm-up and the last screenshot. @OUT@: the output folder
#   mod.ini     with @PORT@ in it: a web server runs on this PC (LuaTests/TestServer.cs), and the mod is copied with its port
#   LuaNetwork.json  with that: which mods the player has allowed to use the network
#   edited.lua  the mod is put into the game's Mods folder and switched on, as a player does it, and the game runs for real, hidden,
#               for <ticks> seconds instead. Once the log has "[lua] [<case>] READY", this file is saved over the mod's main.lua
#   unchanged.txt  the run may write nothing into the game folder and the output folder except logs, pictures and the
#               stored state of <map>. Its lines: files to put into the output folder before, for the mod to aim at
# HP2_GAME: the game folder (needed). HP2_LUA_OUT: where log, screenshot and saves go (default: a new temporary folder).
# LUA_TEST_BUILD=0: use the last build. LUA_TEST_SECONDS: time limit of the run.
[ $# -ge 3 ] || { echo "usage: run_lua.sh <case> <map> <ticks> [arguments]"; exit 2; }
case=$1 map=$2 ticks=$3; shift 3
here=$(cd "$(dirname "$0")" && pwd)
game=$HP2_GAME
[ -n "$game" ] || { echo "set HP2_GAME to the folder of the game"; exit 2; }
[ -d "$game" ] || { echo "HP2_GAME: no folder $game"; exit 2; }
[ -d "$here/mods/$case" ] || { echo "no case $here/mods/$case"; exit 2; }
out=${HP2_LUA_OUT:-$(mktemp -d)}
mkdir -p "$out/save"
out=$(cygpath -m "$out" 2>/dev/null || echo "$out")
if [ "${LUA_TEST_BUILD:-1}" != 0 ]; then
  dotnet build "$here/../HPEngine.csproj" -c Release -nologo -v q > "$out/build.log" 2>&1 || { tail -20 "$out/build.log"; echo "BUILD FAIL"; exit 1; }
fi
engine() {   # <file of more arguments> <log> <arguments>
  more=$1 log=$2; shift 2
  if [ -f "$more" ]; then
    while IFS= read -r arg || [ -n "$arg" ]; do set -- "$@" "$(printf %s "$arg" | tr -d '\r' | sed "s|@CASE@|$mod|")"; done < "$more"
  fi
  timeout "${LUA_TEST_SECONDS:-180}" dotnet "$here/../bin/Release/net11.0/HPEngine.dll" --root "$game" --hp2-savedir "$out/save" --size 1280x720 "$@" > "$log" 2>&1
}
files() { find "$game" "$out" -type f ! -name '*.log' ! -name '*.png' ! -path "*/save/cache/${map%% *}_pa.usa" -exec ls -ln {} + | sort; }
mod=$here/mods/$case
if [ -f "$mod/mod.ini" ] && grep -q @PORT@ "$mod/mod.ini"; then
  dotnet build "$here/../tests/LuaTests" -c Release -nologo -v q > "$out/build-server.log" 2>&1 || { tail -20 "$out/build-server.log"; echo "BUILD FAIL"; exit 1; }
  rm -f "$out/port"
  dotnet "$here/../tests/LuaTests/bin/Release/net11.0/LuaTests.dll" serve "$out/port" & server=$!
  trap 'kill $server' EXIT
  for _ in 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20; do [ -f "$out/port" ] || sleep 0.5; done
  [ -f "$out/port" ] || { echo "the web server did not start"; exit 1; }
  cp -r "$mod" "$out"
  mod=$out/$case
  find "$mod" -type f -exec sed -i "s|@PORT@|$(cat "$out/port")|g" {} +
  if [ -f "$mod/LuaNetwork.json" ]; then mkdir -p "$out/HPEngineData"; cp "$mod/LuaNetwork.json" "$out/HPEngineData"; fi
fi
if [ -f "$mod/before.txt" ]; then
  [ ! -f "$mod/stale.json" ] || cp "$mod/stale.json" "$out/save/save0.hp1sav.lua.json"
  engine "$mod/before.txt" "$out/before.log" --hp2-cmdline "${map%% *}" --bench 0 --warm "$ticks" --shot "$out/before.png" ||
    { tail -5 "$out/before.log"; echo "FAIL $case (the run before)"; exit 1; }
fi
if [ -f "$mod/window.txt" ]; then
  { tr -d '\r' < "$mod/window.txt" | sed "s|@OUT@|$out|"; echo "$ticks quit"; } > "$out/window.txt"
  set -- --offscreen-window --window-script "$out/window.txt" "$@"
elif [ ! -f "$mod/edited.lua" ]; then
  set -- --bench 0 --warm "$ticks" --shot "$out/$case.png" "$@"
fi
if [ -f "$mod/unchanged.txt" ]; then
  while IFS= read -r bait; do echo bait > "$out/$(printf %s "$bait" | tr -d '\r')"; done < "$mod/unchanged.txt"
  files > "$out/before-files.log"
fi
if [ -f "$mod/edited.lua" ]; then
  installed=$game/Mods/$case
  [ ! -e "$installed" ] || { echo "$installed is already there"; exit 2; }
  [ -d "$game/Mods" ] && keep=1 || keep=0
  trap 'rm -rf "$installed"; [ $keep = 1 ] || rmdir "$game/Mods"' EXIT
  mkdir -p "$installed" "$out/HPEngineData"
  cp "$mod/main.lua" "$installed/main.lua"
  printf '[Mods]\nEnabled=%s\n' "$case" > "$out/HPEngineData/Mods.ini"
  engine "$mod/args.txt" "$out/$case.log" --hp2-cmdline "$map" --hidden-game --quit-after "$ticks" "$@" & pid=$!
  while kill -0 $pid 2>/dev/null && ! grep -qsF "[lua] [$case] READY" "$out/$case.log"; do sleep 0.2; done
  cp "$mod/edited.lua" "$installed/main.lua"
  wait $pid; rc=$?
else
  engine "$mod/args.txt" "$out/$case.log" --hp2-cmdline "$map" --lua "$mod" "$@"; rc=$?
fi
grep -F "[lua]" "$out/$case.log"
if [ -f "$mod/unchanged.txt" ]; then
  files > "$out/after-files.log"
  diff "$out/before-files.log" "$out/after-files.log" || { echo "FAIL $case (files were written)"; rc=1; }
fi
echo "  output: $out"
[ $rc = 0 ] || { tail -5 "$out/$case.log"; echo "FAIL $case (exit code $rc)"; exit 1; }
if grep -qF "[lua] [$case] FAIL" "$out/$case.log"; then echo "FAIL $case"; exit 1; fi
if grep -qF "[lua] internal error:" "$out/$case.log"; then echo "FAIL $case (internal error)"; exit 1; fi
grep -qF "[lua] [$case] PASS" "$out/$case.log" || { echo "FAIL $case (no PASS in the log)"; exit 1; }
if [ -f "$here/mods/$case/expect.txt" ]; then
  while IFS= read -r line; do
    line=$(printf %s "$line" | tr -d '\r')
    grep -qxF -- "$line" "$out/$case.log" || { echo "FAIL $case (not in the log: $line)"; exit 1; }
  done < "$here/mods/$case/expect.txt"
fi
echo "PASS $case"
