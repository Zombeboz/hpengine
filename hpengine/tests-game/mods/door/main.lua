-- The doors of the game, opened by a mod: travel to a map that one of its scripts starts is allowed, and the level stores its state as it
-- does for the player. A chest changed here is still changed when we come back.
local function open(door, map)
  door.NewMapName = map
  door:call("Trigger", door, hp.player())
end

local visits, ticks = 0, 0
hp.on("level_start", function(level)
  ticks = 0
  if level.name == "Entryhall_hub" then visits = visits + 1 end
end)
hp.on("tick", function()
  ticks = ticks + 1
  if ticks == 3 and visits == 1 and #hp.level().LevelEnterText > 0 then
    -- The level is stored, but the travel is refused: we stay, and the real door stores it anew.
    hp.player():call("LoadLevel", "..\\Save\\Save0.usa")
    if hp.level().NextURL ~= "" then hp.log("FAIL", "travel to a save", hp.level().NextURL) end
  end
  if ticks ~= 5 or hp.level().NextURL ~= "" then return end
  local door = hp.all("TriggerChangeLevel")[1]
  if hp.level().LevelEnterText:lower():find("duel01", 1, true) then
    open(door, "Entryhall_hub.unr")
  elseif visits == 1 then
    local chest = hp.find("ChestWood0")
    if not chest.bPersistent or chest.Buoyancy == 123 then hp.log("FAIL", "not a chest for this test") end
    chest.Buoyancy = 123
    open(door, "Duel01.unr")
  else
    local chest = hp.find("ChestWood0")
    hp.log(chest.Buoyancy == 123 and "PASS" or "FAIL", "the chest after the way back", chest.Buoyancy)
  end
end)
