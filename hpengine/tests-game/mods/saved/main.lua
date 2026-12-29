-- For the map "Entryhall_hub -LOADGAME=1". before.txt sets hp.saved.n and saves in a run before. This run loads that save, changes the level,
-- and starts afresh as the game's own menu does, by a level change that takes nothing along.
local step = 0

hp.on("level_start", function(level)
  if not level.from_save and step == 0 then
    hp.saved.n = 7
    return
  end
  step = step + 1
  local n = hp.saved.n
  hp.log("start " .. step .. ": n = " .. tostring(n) .. ", from_save = " .. tostring(level.from_save))
  if step == 1 then
    if n ~= 7 or not level.from_save then hp.log("FAIL", "not loaded") end
    hp.travel("Entryhall_hub")
  elseif step == 2 then
    if n ~= 7 or level.from_save then hp.log("FAIL", "lost with the level") end
    hp.level():call("ServerTravel", "Entryhall_hub.unr", false)
  elseif n == nil then
    hp.log("PASS")
  else
    hp.log("FAIL", "a new game has the old data")
  end
end)
