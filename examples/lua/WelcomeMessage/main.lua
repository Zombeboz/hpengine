-- Shows the name of each level, and whether it comes from a save.
hp.on("level_start", function(level)
  if level.reloaded then
    hp.message("WelcomeMessage was loaded again")
  elseif level.from_save then
    hp.message("Welcome back to " .. level.name)
  else
    hp.message("Welcome to " .. level.name)
  end
end)
