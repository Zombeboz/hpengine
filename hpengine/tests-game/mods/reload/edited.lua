-- Comes in the place of main.lua while the game runs.
local ticks, reloaded = 0, false
hp.on("level_start", function(level) reloaded = level.reloaded end)
hp.on("tick", function()
  ticks = ticks + 1
  if ticks == 60 then
    hp.message("The changed mod is running")
    hp.log(reloaded and "PASS" or "FAIL not reloaded")
  end
end)
