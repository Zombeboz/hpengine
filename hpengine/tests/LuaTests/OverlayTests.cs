// Lua mods in the Mods folder (hpengine/packaging/ModOverlay.cs, ModOverlay.Lua.cs): which there are, and what of them the game gets.
using HPEngine.Lua;
using HPEngine.Packaging;

static partial class Program
{
    static void Overlay()
    {
        string root = Path.Combine(_mod, "overlay"), game = Path.Combine(root, "game"), data = Path.Combine(root, "data");
        void Put(string file, string text = "x")
        {
            string path = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
        }
        void On(params string[] mods) => Put("data/Mods.ini", "[Mods]\n" + string.Concat(mods.Select(mod => $"Enabled={mod}\n")));
        string Names(IEnumerable<string> names) => string.Join("|", names);
        Put("game/System/Default.ini", "[Core.System]\nPaths=../System/*.u\n");
        Put("game/Maps/Old.unr");
        foreach (string file in new[] { "Mód één/Main.LUA", "Mód één/mod.ini", "Mód één/lib/part.lua", "Mód één/readme.txt", "Mód één/docs/notes.txt",
            "Mixed/main.lua", "Mixed/mod.ini", "Mixed/Extra.u", "Mixed/Maps/New.unr", "Mixed/Maps/helper.lua", "Files/Maps/New.unr", "Files/scripts/x.lua", "Off/main.lua" }) Put("game/Mods/" + file);

        On("files", "mixed", "MÓD ÉÉN");
        Check("Lua mods in the order of the list", Names(ModOverlay.LuaMods(game, data).Select(mod => mod.Name + "=" + Path.GetFileName(mod.Dir))) == "Mixed=Mixed|Mód één=Mód één",
            Names(ModOverlay.LuaMods(game, data).Select(mod => mod.Name)));
        var result = ModOverlay.Prepare(game, data);
        Check("saves know only mods with game files", Names(result.Active) == "files|mixed", Names(result.Active));
        string Placed() => Names(Directory.EnumerateFiles(result.GameRoot, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(result.GameRoot, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
        Check("no Lua in the game copy, except what a mod without main.lua brings", Placed() == "Maps/New.unr|Maps/Old.unr|System/Default.ini|System/Extra.u|scripts/x.lua", Placed());
        Check("a conflict of the game files only", ModOverlay.Conflicts(game, data) is [("files", "mixed", ["Maps/New.unr"])]);

        On("Mód één");
        result = ModOverlay.Prepare(game, data);
        Check("only Lua: the game runs on the install", result.GameRoot == game && result.Active.Count == 0 && !Directory.Exists(Path.Combine(data, ModOverlay.WorkDirName)));
        string mods = Path.Combine(game, "Mods"), own = Path.Combine(root, "own");
        var sources = HPEngine.LuaAttach.Sources(ModOverlay.LuaMods(game, data), new[] { own + Path.DirectorySeparatorChar, Path.Combine(mods, ".", "Mód één"), own });
        Check("--lua after the list, no folder twice", Names(sources.Select(mod => mod.Name)) == "Mód één|own", Names(sources.Select(mod => mod.Name)));
        On();
        Check("none on", ModOverlay.LuaMods(game, data).Count == 0);

        var folders = ModOverlay.Folders(game, data);
        Check("folders", folders.Exists("OFF") && !folders.Exists("Nobody") && folders.Enabled.Count == 0);
    }
}
