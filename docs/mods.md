# Mods

Back to the [README](../README.md).

Existing mods can be switched on and off without changing your game copy, for Philosopher's Stone and Chamber of Secrets in the same way (Prisoner of Azkaban has no Mods page). Each game
tab has a **Mods** row that opens its Mods page:

1. **Add Mod…** (or drop the mod onto the Mods page) takes the mod's folder, its `.zip`, `.7z` or `.rar` archive, or a
   single game file such as a map (`.unr`). The launcher copies it into `Mods/<mod name>/` in that game's folder; one
   wrapper folder around the mod (as in `Mod-v1.zip/Mod-v1/System/...`) is dropped. A mod's installer (`.exe`) is
   never run: unpack the mod first. You can also put the files into the folder yourself (**Open Mods Folder**). Loose
   packages such as `HPBase.u` are fine: each file goes where the game itself looks for that kind of file.
2. Switch the mod on (or add `Enabled=<mod name>` under `[Mods]` in `Mods.ini`; see [Where things are](install.md#where-things-are)).
   When two mods change the same file, the launcher numbers the enabled mods in apply order and the higher number wins;
   the Mods page names two enabled mods with the same file. **×** on a mod's row removes it (to the Trash / Recycle Bin).

Mods written in Lua (Harry Potter 2): [lua.md](lua.md).

A mod that adds its own maps: choose the map in **Start map** next to **Play** (without the launcher:
`--map <map name>`).

### Saves and mods

Your saved games stay in the same place with or without mods. Mods that only change textures, sounds or music never matter
to a save. When the script mods are not the ones the save was made with, Harry Potter 1 compares the scripts of both sides:

- **The save loads where you saved it** when nothing the saved level depends on has changed: a widescreen patch, a
  translation, a changed function that is not part of starting a level, a change to something that is not
  going on at that moment. A value you never changed (say, a character's default speed) takes the mod's new value.
- **The level restarts from its beginning**, with the progress you had when you entered it, when it could go wrong: an
  object is in the middle of a piece of script the mod changed, a class or a variable it uses is gone or of another kind, the mod
  changes what happens when a level starts, or the map itself is another file. The same happens when the mod the save was
  made with is no longer in the `Mods` folder or was replaced by another version. The game says so at the top of the screen.
- **What the game cannot tell:** a loaded save does not replay what the mod would have done earlier. If a mod adds, for
  example, a counter of the beans you pick up, it starts at 0 in an old save, because nothing counted before.

In Chamber of Secrets a save made with other script mods always restarts its level. A save made by 0.1.0 loads only with the
mods off. If a save restarts and you think it should not, attach the log: the line `load_savegame_rule` names the reason.

Mods are experimental: a mod may not work. Small mods (changed scripts, textures, translations, single maps) are the ones to
expect to work. Every map of 11 popular mods, including Restored + Free Play, loads, except two maps
named `Entry` (they have no player start; the original stops on them too) and Sofas and Armchairs, which needs a class
from Harry Potter 2. Mods made for the fan 1.55 may misbehave on 1.53. If a mod fails, the launcher shows the reason:
please report it with the mod's name. Check any other bug without mods before reporting it.

## Texture packs (.dds)

Not original. A mod whose `Textures/` folder holds `.dds` files replaces the textures of the world and of characters and
objects, without touching the game's packages. It works for Philosopher's Stone and Chamber of Secrets on Windows, macOS
and Linux (Steam Deck included). HPEngine ships no textures: you supply the pack, usually one made for the DirectX 10 or
11 renderers of these games. Add it with **Add Mod…** like any mod and switch it on; `.dds` files unpacked straight into
the game folder are not used.

The file of a texture is `Textures/<Package>/<Group>/<Name>.dds` (a texture without a group:
`Textures/<Package>/<Name>.dds`), names matched without regard to case. Read: DXT1, DXT3, DXT5, BC7 and uncompressed
32-bit with alpha; a file without mip levels gets them built as the level loads. A file in another format, or a broken one, is skipped, named in the
log (`[TextureOverrides]`), and the game's own texture is drawn. A masked texture's replacement needs an alpha channel.
Not supported yet: Prisoner of Azkaban, phones, HUD and menu pictures, bump, height and detail maps, `.flags` files,
animated fire and water. The Texture Detail option does not apply to a pack's textures. A pack's `System/tessellation.cfg` (a setting of the DirectX 11
renderer) is ignored. Large packs use more video memory and make the game start a little later. Check any graphics problem without the pack before reporting it.

HPEngine runs mods made for the original games' engines. Mods that require a different fan-made engine, such as
Metallicafan212's Harry Potter 2 engine (HP2 PC Extended and other mods built for it), are not supported: their packages
use a newer format, and the launcher shows "was made for a newer HP2 engine and does not run in HPEngine" under such a mod.
Play those in the engine they were made for.
