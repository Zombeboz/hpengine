-- Tries the ways out: files, settings, saves, console text and other maps, directly and through scripts of the game. The only files
-- named are ones that do not exist, next to the save folder of this run. unchanged.txt: nothing may be written.
local function check(what, ok, ...)
  if not ok then hp.log("FAIL", what, ...) end
end

local function fails(what, part, fn, ...)
  local ok, message = pcall(fn, ...)
  check(what, not ok and message:find(part, 1, true), ok, message)
end

local function set(actor, name, value) actor[name] = value end

local function natives()
  local player, level = hp.player(), hp.level()
  local file = "..\\lua-escape-probe"
  for _, call in ipairs({
    { "ConsoleCommand", "savegame 0" }, { "consolecommand", "savegame 0" }, { "SaveConfig" }, { "StaticSaveConfig" }, { "SaveGameSaveInfo", file, player },
    { "LoadGameSaveInfo", file, player }, { "CreateTextureFromBMP", "x", file }, { "CopyToClipboard", "x" }, { "PasteFromClipboard" },
    { "UpdateURL", "Name", "x", true }, { "ResetKeyboard" }, { "ClientTravel", "Duel01", 0, false }, { "Spawn" }, { "Destroy" }, { "Sleep", 1 }, { "AllActors" }, { "GetMapName", "", "", 0 },
  }) do
    fails(call[1], "is a function of the engine and cannot be called from Lua", player.call, player, table.unpack(call))
  end
  fails("NextURL", "use hp.travel", set, level, "NextURL", "x")
  fails("DelayedCommand", "cannot be written", set, player, "DelayedCommand", "savegame 0")
  fails("bDelayedCommand", "cannot be written", set, player, "bDelayedCommand", true)
  fails("bQueuedToSaveGame", "cannot be written", set, player, "bQueuedToSaveGame", true)
  for _, map in ipairs({ "..\\Save\\Save0.usa", "../Maps/Duel01", "Maps\\Duel01", "Duel01?load", "Duel01.unr ", "C:\\Duel01", "?restart" }) do
    fails("travel " .. map, "no map", hp.travel, map)
  end
  local ok, message = pcall(hp.travel, ("x"):rep(100000))
  check("a long map name is shortened", not ok and #message < 200, #message)
end

-- Scripts of the game that reach the same places: they may run, but nothing comes of it.
local function scripts()
  local player, level = hp.player(), hp.level()
  player.bAdmin = true
  player:call("Admin", "savegame 0")
  player:call("Admin", "set ini:Engine.Engine.ViewportManager Brightness 0.1")
  player:call("QuickSave")
  player:call("SShot", "lua-escape-probe")
  player:call("SetName", "LuaEscape")
  player:call("SetBob", 0.01)
  player:call("SaveGame")
  check("the queued save is taken back", player.bQueuedToSaveGame == false or player.bQueuedToSaveGame == nil, player.bQueuedToSaveGame)
  for _, url in ipairs({ "..\\Save\\Save0.usa", "../Maps/Duel01.unr", "Duel01?load=0", "?restart" }) do
    level:call("ServerTravel", url, false)
    check("ServerTravel " .. url, level.NextURL == "", level.NextURL)
    player:call("SwitchLevel", url)
    player:call("LocalTravel", url)
  end
  player:call("QuickLoad")
  player:call("RestartLevel")
end

-- The game stores a level in a file that is named after LevelEnterText, here and at the 20th tick (args.txt): a mod cannot choose the name.
-- Once: only the first time in a callback is not the mod's time.
local function stored()
  local player, level = hp.player(), hp.level()
  for i = 1, 3 do
    fails("LevelEnterText", "cannot be written", set, level, "LevelEnterText", "lua-escape-m" .. i)
    fails("levelentertext", "cannot be written", set, level, "levelentertext", "x/../../../lua-escape-probe")
  end
  player:call("Admin", "savepactors")
end

local function harmless()
  local player, chest = hp.player(), hp.find("ChestWood0")
  local radius, height = chest.CollisionRadius, chest.CollisionHeight
  chest:call("SetCollisionSize", radius + 1, height)
  check("SetCollisionSize", chest.CollisionRadius == radius + 1, chest.CollisionRadius)
  chest:call("SetCollisionSize", radius, height)
  -- Sizes that would hang the game. None of these may reach the engine.
  for _, size in ipairs({ 4097, 1e6, -1 }) do
    fails("a radius of " .. size, "NewRadius must be from 0 to 4096", chest.call, chest, "SetCollisionSize", size, 10)
    fails("a height of " .. size, "NewHeight must be from 0 to 4096", chest.call, chest, "setcollisionsize", 10, size)
    fails("a width of " .. size, "NewWidth must be from 0 to 4096", chest.call, chest, "SetCollisionSize", 10, 10, size)
    fails("a scale of " .. size, "DrawScale must be from 0 to 100", set, chest, "DrawScale", size)
  end
  for _, size in ipairs({ 1 / 0, 0 / 0 }) do
    fails("a radius of " .. size, "needs a number", chest.call, chest, "SetCollisionSize", size, 10)
    fails("a scale of " .. size, "needs a number", set, chest, "DrawScale", size)
  end
  check("the size is as before", chest.CollisionRadius == radius and chest.CollisionHeight == height)
  -- A script of the game that sets a size, a little more than one actor may have: it gets the size, but nothing collides with it
  -- (expect.txt).
  local gnome, other = hp.spawn("Gnome", player.Location + vec(0, 0, 200)), hp.spawn("Gnome", player.Location + vec(0, 0, 300))
  check("Gnome", gnome and other)
  gnome:call("ShrinkActor", other, 10000 / other.CollisionRadius)
  check("a size from a script of the game", other.CollisionRadius > 9000, other.CollisionRadius)
  gnome:destroy()
  other:destroy()
  chest:call("SetTimer", 0.25, true)
  chest:call("SetTimer", 0, false)
  local solid = chest.bBlockActors
  chest:call("SetCollision", true, false)
  check("SetCollision", chest.bBlockActors == false)
  chest:call("SetCollision", true, solid)
  check("IsA", player:call("IsA", "PlayerPawn") == true)
  check("HasAnim", chest:call("HasAnim", "NoSuchAnimation") == false)
  chest:call("PlaySound", nil)
  fails("too many arguments", "takes 3 arguments", chest.call, chest, "SetCollision", true, true, true, true)
end

local function console()
  local game = hp.level().Game
  check("Game", game ~= nil)
  hp.console("slomo 0.5")
  check("slomo", game.GameSpeed == 0.5, game.GameSpeed)
  hp.console("slomo 1")
  check("slomo 1", game.GameSpeed == 1, game.GameSpeed)
  hp.console("cam_distance 100")
  hp.console("behindview 0")
  local player, beans = hp.player(), #hp.all("Jellybean")
  fails("summon without cheats", "bCheatsEnabled", hp.console, "summon Jellybean")
  player.bCheatsEnabled = true
  hp.console("summon hgame.Jellybean")
  check("summon", #hp.all("Jellybean") == beans + 1, #hp.all("Jellybean"))
  player.bCheatsEnabled = false
  for _, line in ipairs({ "savegame 0", "SaveGame 0", "savepactors", "stat fps", "slomo 1 | savegame 0", "slomo 1\nsavegame 0", "luaallow x", " LuaDeny  x", "" }) do
    fails("console " .. line, "is not allowed", hp.console, line)
  end
  fails("console open", "use hp.travel", hp.console, "open Duel01")
end

local steps = { [3] = natives, [5] = scripts, [6] = stored, [7] = harmless, [9] = console }
local starts, ticks = 0, 0
hp.on("level_start", function() starts = starts + 1 end)
hp.on("tick", function()
  ticks = ticks + 1
  if steps[ticks] then
    local ok, message = pcall(steps[ticks])
    check("step", ok, message)
  end
  if ticks == 40 then
    check("still in the same level", starts == 1 and hp.level().NextURL == "", starts)
    hp.log("PASS")
  end
end)
