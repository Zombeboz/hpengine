-- run_lua.sh starts a web server and puts its port in here, in mod.ini and in LuaNetwork.json, where the player has allowed this mod and "second". window.txt types:
--   luaallow network   refused, because this run has no window to ask the player
--   the same line, taken from the lines before: refused, it was not typed
--   luadeny second     second is denied
-- At the end a request is still open.
local url = "http://localhost:@PORT@/"

local function fails(what, fn, ...)
  local ok, message = pcall(fn, ...)
  if ok or not message:find("not allowed", 1, true) and not message:find("cannot be called", 1, true) then hp.log("FAIL", what, ok, message) end
end

hp.on("level_start", function()
  for _, word in ipairs({ "luaallow", "luadeny" }) do
    fails("hp.console " .. word, hp.console, word .. " network")
    fails("ConsoleCommand " .. word, hp.player().call, hp.player(), "ConsoleCommand", word .. " network")
  end
end)

hp.on("key", function(name, pressed)
  if name ~= "K" or not pressed then return end
  hp.http.get(url .. "x", function(response, err)
    hp.http.get(url .. "slow", function(_, late) hp.log("FAIL", "the slow request ended", late) end)
    hp.log(response and response.status == 404 and response.body == "no" and "PASS" or "FAIL " .. tostring(err))
  end)
end)
