-- Finds, spawns, moves, changes and destroys actors on Entryhall_hub, and hears the events. The mistakes must name what is wrong.
local function check(what, ok, ...)
  if not ok then hp.log("FAIL", what, ...) end
end

local function fails(what, part, fn, ...)
  local ok, message = pcall(fn, ...)
  check(what, not ok and message:find(part, 1, true), ok, message)
end

local function set(actor, name, value) actor[name] = value end

local spawned, destroyed, persistent = {}, {}, nil
hp.on("actor_spawned", function(actor)
  table.insert(spawned, actor)
  persistent = actor.bPersistent
end)
hp.on("actor_destroyed", function(actor) table.insert(destroyed, actor.Name .. " " .. tostring(actor.Location.z > -1e6)) end)

local function search()
  check("ChestWood", #hp.all("ChestWood") == 11, #hp.all("ChestWood"))
  local kinds, chests = {}, hp.all("chestbronze")
  for _, chest in ipairs(chests) do kinds[chest.Class.name] = true end
  check("subclasses", kinds.ChestWood and kinds.ChestIron and kinds.ChestGold and #chests > 11)
  check("package", #hp.all("engine.Pawn") == #hp.all("Pawn") and #hp.all("Pawn") > 0)
  fails("wrong package", "unknown class 'Engine.ChestWood'", hp.all, "Engine.ChestWood")
  fails("not an actor", "Texture", hp.all, "Texture")
  check("player", hp.player():is_a("Harry") and hp.player() == hp.find(hp.player().Name))
  check("level", hp.level():is_a("LevelInfo") and hp.player().Level == hp.level() and hp.level().TimeSeconds >= 0)
  check("find", hp.find("chestwood0"):is_a("ChestWood") and hp.find("NoSuchActor") == nil)
end

local function jellybean()
  local chest = hp.find("ChestWood0")
  local place = chest.Location + vec(0, 0, 40)
  spawned, destroyed = {}, {}   -- the game itself makes actors too
  local bean = hp.spawn("Jellybean", place, rot(0, 90, 0))
  check("spawned event", #spawned == 1 and spawned[1] == bean, #spawned)
  check("bPersistent in actor_spawned", persistent == false)
  check("rotation", bean.Rotation.yaw == 90, bean.Rotation)
  local found = false
  for _, actor in ipairs(hp.near(place, 60, "Jellybean")) do found = found or actor == bean end
  check("near", found)
  check("not near", #hp.near(place + vec(0, 0, 20000), 60, "Jellybean") == 0)
  check("bPersistent", bean.bPersistent == false, bean.bPersistent)
  local higher = bean.Location + vec(0, 0, 16)
  check("move_to", bean:move_to(higher) and (bean.Location - higher):length() < 8, bean.Location, higher)
  bean.Location = bean.Location + vec(0, 0, 8)
  check("Location =", (bean.Location - higher).z > 1, bean.Location, higher)
  check("turn_to", bean:turn_to(rot(0, 45, 0)) and bean.Rotation.yaw == 45, bean.Rotation)
  bean.Location, bean.Rotation = bean.Location, bean.Rotation   -- a move to where it is succeeds
  fails("part of a place", "a vec cannot be changed", function() bean.Location.z = 0 end)
  local solid = hp.find("ChestWood0").Location
  local light = hp.all("Light")[1]
  check("move_to refused", light:move_to(solid) == false)
  fails("Location = refused", "the game refused to move " .. light.Class.name .. " there", set, light, "Location", solid)
  fails("Rotation = refused", "the game refused to turn " .. light.Class.name .. " that way", set, light, "Rotation", rot(0, 10, 0))
  bean:destroy()
  check("destroyed", not bean:is_valid() and #destroyed == 1 and destroyed[1]:find("true"), destroyed[1])
  fails("use after destroy", "this Jellybean no longer exists", function() return bean.Location end)
  fails("misspelt class", "unknown class 'Jelybean', did you mean 'Jellybean'?", hp.spawn, "Jelybean", place)
  fails("abstract or placed only", "cannot be spawned", hp.spawn, "LevelInfo", place)
end

local function values()
  local chest, player = hp.find("ChestWood0"), hp.player()
  fails("misspelt property", "ChestWood has no property 'Lcation', did you mean 'Location'?", function() return chest.Lcation end)
  chest.bHidden = true
  check("bool", chest.bhidden == true)
  chest.bHidden = false
  chest.DrawScale = 1.5
  check("float", chest.DrawScale == 1.5)
  chest.DrawScale = 1
  hp.level().Title = ("x"):rep(4096)
  check("string", #hp.level().Title == 4096)
  fails("long string", "LevelInfo.Title (string) needs a string of at most 4096 characters", set, hp.level(), "Title", ("x"):rep(4097))
  hp.level().Title = ""
  chest.Tag = "LuaTag"
  check("name", chest.Tag == "LuaTag", chest.Tag)
  chest.Style = "STY_Translucent"
  check("enum by name", chest.Style == "STY_Translucent", chest.Style)
  chest.Style = 1
  check("enum by number", chest.Style == "STY_Normal", chest.Style)
  chest.Target = player
  check("actor", chest.Target == player)
  chest.Target = nil
  check("nil", chest.Target == nil)
  chest.Velocity = chest.Velocity
  chest.Mesh = chest.Mesh
  chest.Skin = chest.Skin
  check("object", chest.Mesh == nil or chest.Mesh.name ~= "", chest.Mesh)
  chest.MultiSkins = chest.MultiSkins
  check("array", type(chest.Touching) == "table")
  check("struct", type(chest.Region.ZoneNumber) == "number", chest.Region)
  fails("wrong type", "ChestWood.bHidden (bool)", set, chest, "bHidden", 1)
  fails("wrong enum", "did you mean 'STY_Normal'", set, chest, "Style", "STY_Norma")
  fails("enum out of range", "ChestWood.Style (enum ERenderStyle)", set, chest, "Style", 200)
  fails("not whole", "whole number", set, chest, "AmbientGlow", 1.5)
  fails("byte range", "from 0 to 255", set, chest, "AmbientGlow", 256)
  fails("not finite", "ChestWood.DrawScale (float)", set, chest, "DrawScale", 0/0)
  fails("wrong class", "ChestWood.Instigator (Pawn)", set, chest, "Instigator", hp.level())
  fails("wrong kind of object", "ChestWood.Skin (Texture)", set, chest, "Skin", chest.Class)
  fails("struct", "ChestWood.Region (struct PointRegion)", set, chest, "Region", {})
  fails("const", "ChestWood.Physics (enum EPhysics) is read-only", set, chest, "Physics", 1)
  for _, name in ipairs({ "Class", "Name", "Outer", "Level" }) do fails(name, "is read-only", set, chest, name, chest[name]) end
  fails("NextURL", "hp.travel", set, hp.level(), "NextURL", "Duel01")
end

local function calls()
  local chest = hp.find("ChestWood0")
  for _, name in ipairs({ "Spawn", "ConsoleCommand", "consolecommand", "SaveConfig", "StaticSaveConfig", "Destroy", "GotoState" }) do
    fails(name, "cannot be called from Lua", chest.call, chest, name)
  end
  local long = ("x"):rep(2 ^ 20)
  for what, fn in pairs({
    class = function() hp.all(long) end, package = function() hp.all(long .. ".Pawn") end, property = function() return chest[long] end,
    fn = function() chest:call(long) end,
  }) do
    local ok, message = pcall(fn)
    check("long name: " .. what, not ok and message:find(("x"):rep(40) .. "...", 1, true) and #message < 200, #message)
  end
  fails("function of another state", "ChestWood has no function 'generateobject' in the state it is in now", chest.call, chest, "GenerateObject")
  fails("misspelt function", "ChestWood has no function 'Triger', did you mean 'Trigger'?", chest.call, chest, "Triger")
  fails("argument", "Trigger: argument 1, Other (Actor)", chest.call, chest, "Trigger", 5)
  fails("too few", "Trigger: argument 1", chest.call, chest, "Trigger")
  fails("too many", "Trigger takes 2 arguments", chest.call, chest, "Trigger", chest, nil, 3)
  check("no result", chest:call("Trigger", nil, nil) == nil)
  check("result", chest:call("GetItemName", "Art.Props.Chest") == "Chest", chest:call("GetItemName", "Art.Props.Chest"))
  hp.find("ChestIron0"):trigger()
end

local old
local finished = 0   -- an error ends a part early
hp.on("level_start", function(level)
  if level.name == "Duel01" then
    check("wrapper of the old level", not old:is_valid())
    fails("use of it", "no longer exists", function() return old.Name end)
    check("a new one", hp.player():is_valid() and hp.player() ~= old)
    check("all parts ran to their end", finished == 5, finished)
    hp.log("PASS")
    return
  end
  check("no events for the actors the level loads with", #spawned == 0 and #destroyed == 0, #spawned, #destroyed)
  old = hp.player()
end)

-- One part per tick: a callback has 100 ms, and the first use of a command is slow.
local parts = { search, jellybean, values, calls, function() hp.travel("Duel01") end }
hp.on("tick", function()
  local part = table.remove(parts, 1)
  if part then part() finished = finished + 1 end
end)
