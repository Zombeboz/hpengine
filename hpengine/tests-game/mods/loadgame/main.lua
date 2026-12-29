-- For the map "Entryhall_hub -LOADGAME=0", the launcher's "Load Game". before.txt makes the save.
-- The map the engine starts before it loads the save must not be seen. stale.json: what a mod stored with an older save in the same place
-- must not turn up, because the newer one was made without mods.
local events, ticks = {}, 0

hp.on("level_end", function(name) table.insert(events, "end " .. name) end)
hp.on("level_start", function(level) table.insert(events, "start " .. level.name .. " " .. tostring(level.from_save)) end)
hp.on("tick", function()
  ticks = ticks + 1
  if ticks ~= 5 then return end
  local all = table.concat(events, ", ")
  if hp.saved.old then all = "old mod data" end
  hp.log(all == "start Entryhall_hub true" and "PASS" or "FAIL " .. all)
end)
