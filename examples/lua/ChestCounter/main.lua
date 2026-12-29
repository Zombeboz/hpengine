-- Counts the chests that Harry opens. The number is kept in the save.
hp.on("level_start", function()
  hp.saved.opened = hp.saved.opened or 0
  hp.message("Chests opened so far: " .. hp.saved.opened)
end)

hp.after("chestbronze", "turnover.BeginState", function()
  hp.saved.opened = hp.saved.opened + 1
  hp.message("Chests opened: " .. hp.saved.opened)
end)
