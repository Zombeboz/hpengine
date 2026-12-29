-- Hooks on the console and the windows of the game are refused. Those still work as without mods: window.txt types a line in the console, tries to
-- run it again from the lines before, and gives an action another key on the page for keys (expect.txt).
local places = {
  { "UWindowEditBox", "KeyDown" }, { "UWindowEditBox", "InsertText" }, { "HPMenuOptionEditBox", "Notify" }, { "UWindowEditControl", "GetValue" },
  { "UWindowComboControl", "GetValue2" }, { "UWindowWindow", "KeyDown" }, { "UWindowRootWindow", "WindowEvent" }, { "UWindowConsoleClientWindow", "Notify" },
  { "FEInputPage", "AddActionToKey" }, { "FEInputPage", "RemoveTokenFromString" }, { "FEBook", "OpenBook" }, { "UWindowEditBoxHistory", "Insert" },
  { "Console", "Message" }, { "WindowConsole", "KeyEvent" }, { "HPConsole", "UWindow.KeyEvent" },
}

hp.on("level_start", function()
  for _, place in ipairs(places) do
    for _, kind in ipairs({ "before", "instead", "after" }) do
      local ok, message = pcall(hp[kind], place[1], place[2], print)
      if ok or not message:find("cannot be hooked", 1, true) then hp.log("FAIL", kind, place[1], place[2], ok, message) end
    end
  end
end)

local ran = 0
hp.on("tick", function()
  local player = hp.player()
  if player.Buoyancy == 321 then
    ran = ran + 1
    player.Buoyancy = 100
  end
end)

hp.on("key", function(name, pressed)
  if name == "J" and pressed then hp.log(ran == 1 and "PASS" or "FAIL: the console ran the line " .. ran .. " times") end
end)
