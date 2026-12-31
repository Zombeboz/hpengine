-- Writes each spell to the log, and shows those that Harry casts.
hp.after("baseSpell", "InitSpell", function(spell, _, caster, target)
  local text = spell.Class.name:gsub("^spell", "")
  if target then text = text .. " at " .. target.Name end
  hp.log(caster and caster.Name or "nobody", text)
  if caster == hp.player() then hp.message(text) end
end)
