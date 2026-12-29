-- Each object that a chest throws out comes with one more bean.
hp.after("chestbronze", "turnover.generateobject", function(chest)
  hp.spawn("Jellybean", chest.Location + vec(0, 0, 40))
end)

hp.on("level_start", function(level)
  hp.message("Welcome to " .. level.name)
end)
