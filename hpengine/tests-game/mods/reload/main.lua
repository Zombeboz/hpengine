-- For 20 seconds, from the Mods folder as a player uses it. While the game runs, edited.lua is saved over this file.
local ticks = 0
hp.on("tick", function()
  ticks = ticks + 1
  if ticks == 30 then hp.log("READY") end
end)
