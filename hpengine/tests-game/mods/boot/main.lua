-- The mod runs, the first level starts once, ticks and timers arrive.
local started, ticks, waited = 0, 0, false

hp.on("level_start", function(level)
  started = started + 1
  hp.log("level_start", level.name, level.from_save, level.reloaded)
  if level.name ~= "Entryhall_hub" or level.from_save or level.reloaded then hp.log("FAIL level") end
  hp.wait(0.1, function() waited = true end)
end)

hp.on("tick", function(dt)
  if started ~= 1 then hp.log("FAIL level_start before a tick:", started) end
  if dt <= 0 or dt > 0.101 then hp.log("FAIL dt", dt) end
  ticks = ticks + 1
  if ticks == 20 then hp.log(waited and "PASS" or "FAIL no timer") end
end)
