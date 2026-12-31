-- Doors, written by a mod and used later, outside any call of a mod (args.txt): they lead to a save outside the save folder, to a stream, or
-- to something that is no map at all. The game must go on in the same level.
local door = nil
local names = { [5] = "x:D:foo.usa", [15] = "x:foo:bar.usa", [25] = "a.b", [35] = "http://x", [45] = "Duel01?a b", [55] = ("x"):rep(300) }
local starts, ticks = 0, 0
hp.on("level_start", function() starts = starts + 1 end)
hp.on("tick", function()
  ticks = ticks + 1
  door = door or hp.find("TriggerChangeLevel9")
  if names[ticks] then door.NewMapName = names[ticks] end
  if ticks == 70 then
    if starts ~= 1 or hp.level().NextURL ~= "" then hp.log("FAIL", "another level", starts, hp.level().NextURL) end
    hp.log("PASS")
  end
end)
