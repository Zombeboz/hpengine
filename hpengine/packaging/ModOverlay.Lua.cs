// NOT ORIGINAL (Lua): the Lua mods of the Mods folder. Apart from ModOverlay.cs because the launcher compiles that file without HPEngine.Lua.
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HPEngine.Lua;

namespace HPEngine.Packaging
{
    public static partial class ModOverlay
    {
        // The enabled mods with a main.lua, in the order of Mods.ini, under the names of their folders.
        public static List<LuaModSource> LuaMods(string install, string dataDir) =>
            Enabled(dataDir).Select(name => FindDir(Path.Combine(install, ModsDirName), name)).Where(dir => dir is not null && IsLuaMod(dir))
                .Select(dir => new LuaModSource(Path.GetFileName(dir), dir)).ToList();

        // All mods, for what a Lua mod says it needs.
        public static ModFolders Folders(string install, string dataDir) =>
            new(Enabled(dataDir), name => FindDir(Path.Combine(install, ModsDirName), name) is not null);
    }
}
