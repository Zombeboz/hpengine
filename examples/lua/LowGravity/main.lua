-- Harry and everything else falls slowly.
local STRONGEST = -200   -- the game's own value is -512; a stronger one applies from the next level

hp.on("level_start", function()
  for _, zone in ipairs(hp.all("ZoneInfo")) do
    local gravity = zone.ZoneGravity
    -- A save keeps the changed value, so this must give the same result twice.
    zone.ZoneGravity = vec(gravity.x, gravity.y, math.max(gravity.z, STRONGEST))
  end
  hp.message("Low gravity")
end)
