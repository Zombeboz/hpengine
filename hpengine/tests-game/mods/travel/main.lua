-- hp.travel in a tick callback: later callbacks of the old level do not run, each level event comes once.
local events, travelled, ticks = {}, false, 0

local function seen(event)
  table.insert(events, event)
  hp.log(event)
end

hp.on("level_start", function(level)
  seen("start " .. level.name)
  if level.name == "Duel01" then travelled = false end
end)
hp.on("level_end", function(name) seen("end " .. name) end)

hp.on("tick", function()
  ticks = ticks + 1
  if ticks == 5 then
    hp.travel("Duel01")
    travelled = true
  elseif ticks == 25 then
    local all = table.concat(events, ", ")
    hp.log(all == "start Entryhall_hub, end Entryhall_hub, start Duel01" and "PASS" or "FAIL " .. all)
  end
end)
hp.on("tick", function()
  if travelled then hp.log("FAIL a callback of the old level ran after hp.travel") end
end)
