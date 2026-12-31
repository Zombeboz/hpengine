-- The sample of the design, counted: for each object that a chest throws out there is one bean more.
local thrown, beans, asked = 0, 0, 0

hp.before("chestbronze", "turnover.generateobject", function() thrown = thrown + 1 end)
hp.on("actor_spawned", function(actor)
  if asked > 0 and actor.Class.name == "Jellybean" then beans = beans + 1 end
end)

hp.after("chestbronze", "turnover.generateobject", function(chest)
  asked = asked + 1
  hp.spawn("Jellybean", chest.Location + vec(0, 0, 40))
  asked = asked - 1
end)

hp.on("level_start", function(level)
  hp.message("Welcome to " .. level.name)
end)

local ticks = 0
hp.on("tick", function()
  ticks = ticks + 1
  -- What the unlocking spell calls when it hits the chest. a:call may not use GotoState, which is native.
  if ticks == 5 then
    local chest = hp.find("ChestWood0")
    chest.iNumberOfBeans = 4
    chest:call("HandleSpellAlohomora")
  end
  if ticks == 900 then hp.log(thrown == 4 and beans == thrown and "PASS" or "FAIL", "thrown", thrown, "extra", beans) end
end)
