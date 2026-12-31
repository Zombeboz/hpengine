-- The rules for hooks that depend on the real engine: which function a name means, values, a hook without end, a chest that is destroyed in its hook,
-- and a level change.
local function check(what, ok, ...)
  if not ok then hp.log("FAIL", what, ...) end
end

local function refused(what, part, class, name)
  local ok, message = pcall(hp.after, class, name, print)
  check(what, not ok and message:find(part, 1, true), ok, message)
end

local arrivals, levels = 0, 0
hp.after("harry", "PostBeginPlay", function(player) arrivals = arrivals + 1 end)
hp.after("Actor", "Tick", function() end)   -- the log says that few actors get it

local function names()
  refused("native", "Actor.Spawn is a function of the engine and cannot be hooked", "ChestWood", "Spawn")
  refused("state", "turnover is a state of ChestWood", "ChestWood", "turnover")
  refused("state code", "the code of a state cannot be hooked", "ChestWood", "turnover.Begin")
  refused("misspelt function", "did you mean 'generateobject'?", "ChestWood", "turnover.generateobjekt")
  refused("misspelt state", "did you mean 'turnover'?", "ChestWood", "turnovr.generateobject")
  refused("not in that state", "has no function 'GetMaxEjectedObjects'", "ChestWood", "turnover.GetMaxEjectedObjects")
end

local function values()
  local wood, iron = hp.find("ChestWood0"), hp.find("ChestIron0")
  local h = hp.after("ChestWood", "GetMaxEjectedObjects", function(_, most) return most - 3 end)
  check("result", wood:call("GetMaxEjectedObjects") == 5)
  check("not of that class", iron:call("GetMaxEjectedObjects") == 8)
  hp.off(h)
  h = hp.after("ChestWood", "GetMaxEjectedObjects", function() return 1.5 end)
  check("a result that does not fit", wood:call("GetMaxEjectedObjects") == 8)
  hp.off(h)
  h = hp.before("ChestWood", "GetItemName", function(_, name) return { name .. "A" } end)
  local h2 = hp.instead("ChestWood", "GetItemName", function(_, original, name) return original(name .. "B") .. "C" end)
  check("arguments", wood:call("GetItemName", "Art.Chest") == "ChestABC", wood:call("GetItemName", "Art.Chest"))
  hp.off(h)
  hp.off(h2)
end

-- Each level goes through the script, a:call and original.
local function depth()
  local wood, n = hp.find("ChestWood0"), 0
  local h = hp.instead("ChestWood", "GetMaxEjectedObjects", function(chest, original)
    n = n + 1
    pcall(chest.call, chest, "GetMaxEjectedObjects")
    return original()
  end)
  check("a hook that calls itself", wood:call("GetMaxEjectedObjects") == 8 and n == 32, n)
  hp.off(h)
end

local function destroyed()
  local iron, valid = hp.find("ChestIron0"), nil
  hp.before("ChestIron", "waitforspell.HandleSpellAlohomora", function(chest) chest:destroy() end)
  hp.after("ChestIron", "waitforspell.HandleSpellAlohomora", function(chest) valid = chest:is_valid() end)
  iron:call("HandleSpellAlohomora")
  check("destroyed in its hook", valid == false and not iron:is_valid(), valid)
end

local parts, finished = { names, values, depth, destroyed, function() hp.travel("Duel01") end }, 0
hp.on("level_start", function()
  levels = levels + 1
  if levels == 2 then hp.log(arrivals >= 2 and finished == 5 and "PASS" or "FAIL", "after the level change", arrivals, finished) end
end)
hp.on("tick", function()
  local part = table.remove(parts, 1)
  if part then part() finished = finished + 1 end
end)
