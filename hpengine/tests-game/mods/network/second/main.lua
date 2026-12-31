-- Allowed at first. Then the player types "luadeny second".
local function ask(what)
  hp.http.get("http://localhost:@PORT@/x", function(response, err) hp.log(what, response and response.status or err) end)
end

hp.on("level_start", function() ask("first") end)
hp.on("key", function(name, pressed)
  if name == "K" and pressed then ask("then") end
end)
