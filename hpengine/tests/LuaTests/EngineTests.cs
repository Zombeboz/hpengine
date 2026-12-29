// The engine's side of what mods may do, with real engine objects but without files of a game: names that a script stored and the game uses
// later, sizes that would never end, and requests that are taken back when the guard goes off (HPEngine.Lua/GameWorld.cs).
using System.Reflection;
using HP1.UEScript;
using HPEngine.Lua;

static partial class Program
{
    /// <summary>A save the game opens by a name from a URL: the travel code cuts the name out of "x:D:foo.usa" as here.</summary>
    static void SaveNames()
    {
        string saves = Path.Combine(_mod, "bodies");
        Check("a save", UELevelRuntime.SaveBodyPath(saves, "save99") == Path.Combine(saves, "save99.hp1sav"));
        string path = UELevelRuntime.SaveBodyPath(saves, Path.GetFileNameWithoutExtension("x:D:foo.usa"));
        Check("a save outside the folder", path == null, path);
        Check("the longest save name", UELevelRuntime.SaveBodyPath(saves, new string('x', 248)) != null && UELevelRuntime.SaveBodyPath(saves, new string('x', 249)) == null);
        Check("no save info for such a name", !UELevelRuntime.LoadGameSaveInfo(saves, "GameSaveInfo:D:foo", new UEObject()));
    }

    /// <summary>Files of the game that its scripts name: a map of a list, a picture and the picture of a save slot.</summary>
    static void GameFileNames()
    {
        string game = Path.Combine(_mod, "files"), system = Path.Combine(game, "System"), slot = Path.Combine(game, "Save", "Slot0"), secret = "secret-" + Guid.NewGuid().ToString("N");
        foreach (string folder in new[] { "System/Thumbnails", "Maps", "Save/Slot0" }) Directory.CreateDirectory(Path.Combine(game, folder));
        foreach (string file in new[] { "Maps/DM-a.unr", "Maps/DM-b.unr", "Save/pic.bmp", "System/pic.bmp", "Maps/pic.bmp" }) File.WriteAllText(Path.Combine(game, file), "text");
        File.WriteAllText(Path.Combine(_mod, secret + ".unr"), "text");
        File.WriteAllText(Path.Combine(_mod, secret + ".bmp"), "text");

        var ext = typeof(UEUrl).GetProperty(nameof(UEUrl.DefaultMapExt));
        object before = ext.GetValue(null);
        ext.SetValue(null, "unr");
        try
        {
            Check("a map of the list", UEInstallPath.GetMapName(game, "DM-", "", 0) is "DM-a.unr" or "DM-b.unr", UEInstallPath.GetMapName(game, "DM-", "", 0));
            Check("a map elsewhere", UEInstallPath.GetMapName(game, "..\\..\\secret", "", 0) == "", UEInstallPath.GetMapName(game, "..\\..\\secret", "", 0));
        }
        finally { ext.SetValue(null, before); }

        // A text is no picture: which of the two messages comes tells whether the file was opened.
        string Import(string name)
        {
            var log = new List<string>();
            UETextureImport.CreateTextureFromBMP(null, "Pic", name, system, log.Add);
            return log.Contains("Bad image format for texture import") ? "opened" : log.Exists(line => line.Contains("NoFindImport")) ? "not found" : string.Join("|", log);
        }
        Check("a picture", Import("..\\Save\\pic.bmp") == "opened", Import("..\\Save\\pic.bmp"));
        Check("a picture elsewhere", Import("..\\Maps\\pic.bmp") == "not found", Import("..\\Maps\\pic.bmp"));

        // One file per name in any letter case, also in a folder that is spelled with other slashes.
        string state = system.Replace('\\', '/') + "/state";
        File.WriteAllText(state, "x");
        UEFileManager.DropOtherCaseVariants(state);
        Check("the file just written stays", File.Exists(state));

        string picture = Path.Combine(slot, "Save0.bmp");
        File.WriteAllText(Path.Combine(system, "Thumbnails", "Level.bmp"), "level");
        UELevelRuntime.SetThumbnailForSaveSlot(slot, "Level.unr", system);
        Check("the picture of a slot", File.ReadAllText(picture) == "level");
        File.Delete(picture);
        UELevelRuntime.SetThumbnailForSaveSlot(slot, "x/../../../../" + secret, system);
        Check("the picture of a slot from elsewhere", !File.Exists(picture));
    }

    /// <summary>The engine's natives without a game: only the settings that they need to start.</summary>
    static UEGameEngineNatives Natives()
    {
        string system = Path.Combine(_mod, "clip", "System");
        Directory.CreateDirectory(system);
        File.WriteAllText(Path.Combine(system, "Default.ini"), "[WinDrv.WindowsClient]\nWindowedViewportX=640\nWindowedViewportY=480\n"
            + "[Galaxy.GalaxyAudioSubsystem]\nUseSurround=False\nReverseStereo=False\nAmbientFactor=0.7\nDopplerSpeed=6500\nLatency=40\nUseDigitalMusic=True\nUseCDMusic=False\n");
        return new UEGameEngineNatives(1, new List<string>(), Path.Combine(system, "Default.ini"), null);
    }

    /// <summary>SAVEPACTORS, one file for each name: a mod must not fill the disk, or write over the state of another map.</summary>
    static void StoredLevels()
    {
        string maps = Path.Combine(_mod, "stored", "Maps"), saves = Path.Combine(_mod, "stored", "Save"), cache = Path.Combine(saves, "cache");
        Directory.CreateDirectory(maps);
        foreach (string map in new[] { "Here.unr", "There.unr" }) File.WriteAllText(Path.Combine(maps, map), "");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var natives = Natives();
        typeof(UEGameEngineNatives).GetField("SaveDirOverride", hidden).SetValue(natives, saves);
        typeof(UELevelRuntime).GetField("_brushMapPath", hidden).SetValue(natives.MainRuntime, Path.Combine(maps, "Here.unr"));
        var classes = HP1.Core.UEClassRegistry.Shared;
        HP1.Core.UEClassRegistry.Shared ??= new HP1.Core.UEClassRegistry();
        var (level, chest) = (new UEObject(), new UEObject { Class = new UELib.Core.UClass { Name = new UELib.Core.UName("Chest") } });
        chest.Props.Put("bPersistent", true);
        natives.MainRuntime.SetActors(new[] { level, chest });
        var (ext, saveExt) = (typeof(UEUrl).GetProperty(nameof(UEUrl.DefaultMapExt)), typeof(UEUrl).GetProperty(nameof(UEUrl.DefaultSaveExt)));
        var before = (ext.GetValue(null), saveExt.GetValue(null), UEConsoleCommand.SaveGameHandler, UEConsoleCommand.LoadGameHandler, UEConsoleCommand.SavePActorsHandler,
            UEConsoleCommand.OpenHandler, UEConsoleCommand.ExitHandler, UEConsoleCommand.FlushHandler, UEModGuard.Refused, UEModGuard.Uncharged);
        var refused = new List<string>();
        try
        {
            ext.SetValue(null, "unr");
            saveExt.SetValue(null, "usa");
            UEModGuard.Refused = refused.Add;
            int uncharged = 0;
            UEModGuard.Uncharged = work => { uncharged++; work(); };
            natives.InstallSaveGameHandlers(new UEInterpreter());
            string Store(string name)
            {
                if (Directory.Exists(cache)) Directory.Delete(cache, true);
                level.Props.Put("LevelEnterText", name);
                UEConsoleCommand.SavePActorsHandler();
                return Directory.Exists(cache) ? string.Join("|", Directory.GetFiles(cache).Select(Path.GetFileName)) : "";
            }
            void Is(string who, string name, string expected) { string got = Store(name); Check($"{who} stores {HpShort(name)}", got == expected, got); }

            foreach (string name in new[] { "Here.unr", "Here", "HERE" }) Is("the game", name, name.Split('.')[0] + "_pa.usa");
            Is("the game", "There.unr", "There_pa.usa");
            foreach (string name in new[] { "x/../../../lua-probe", "D:lua-probe", new string('x', 249), new string('x', 4096) }) Is("the game", name, "");
            uncharged = 0;
            using (UEModGuard.Enter())
            {
                foreach (string name in new[] { "Here.unr", "here", "..\\Maps\\Here.unr" }) Is("a mod", name, name.Split('\\')[^1].Split('.')[0] + "_pa.usa");
                Check("a mod does not pay for storing a level", uncharged == 3, uncharged.ToString());
                Check("not refused", refused.Count == 0, string.Join("|", refused));
                foreach (string name in new[] { "m1", "m2", "m3", "There.unr", "", "x/../Here.unr", "Here.unr.unr" }) Is("a mod", name, "");
            }
            Check("one text for all names, so that the log has it once", refused.Count == 7 && refused.Distinct().Count() == 1, string.Join("|", refused));
            Check("nothing elsewhere", Directory.GetFileSystemEntries(Path.Combine(_mod, "stored")).Length == 2 && Directory.GetFiles(_mod, "lua-probe*").Length == 0);
        }
        finally
        {
            object mapExt, bodyExt;
            (mapExt, bodyExt, UEConsoleCommand.SaveGameHandler, UEConsoleCommand.LoadGameHandler, UEConsoleCommand.SavePActorsHandler, UEConsoleCommand.OpenHandler,
                UEConsoleCommand.ExitHandler, UEConsoleCommand.FlushHandler, UEModGuard.Refused, UEModGuard.Uncharged) = before;
            ext.SetValue(null, mapExt);
            saveExt.SetValue(null, bodyExt);
            HP1.Core.UEClassRegistry.Shared = classes;
        }
    }

    static void Clipboard()
    {
        var natives = Natives();
        var (copy, paste, console) = (UEGameEngineNatives.ClipboardCopy, UEGameEngineNatives.ClipboardPaste, UEModGuard.MayRunConsole);
        string board = "of the player";   // never the real one
        UEGameEngineNatives.ClipboardCopy = text => board = text;
        UEGameEngineNatives.ClipboardPaste = () => board;
        try
        {
            object Call(string name, params object[] args) => natives.GetByName(name)(null, null, args);
            void Both(string who, bool works)
            {
                board = "of the player";
                Check(who + ": reading the clipboard", Call("PasteFromClipboard") is string text && text == (works ? board : ""));
                Call("CopyToClipboard", "new");
                Check(who + ": writing the clipboard", board == (works ? "new" : "of the player"), board);
            }
            UEModGuard.MayRunConsole = null;
            Both("no mods", true);
            using (UEModGuard.Enter()) Both("a mod", false);

            // With mods: only while the player really holds Ctrl, whatever the game's scripts think, and not inside a hook.
            UEModGuard.MayRunConsole = CallPolicy.MayScriptsRunConsole;
            Both("no keyboard", false);
            bool ctrl = false;
            natives.MainRuntime.Input.DeviceDown = key => key == "Ctrl" && ctrl;
            Both("Ctrl is not held", false);
            ctrl = true;
            Both("Ctrl is held", true);
            var s = new Script();
            var usual = s.Usual();
            UEScriptHooks.Set(usual, (_, _, _, _, original) => original());
            s.OnBody = (_, _) => Both("inside a hook", false);
            s.Run(usual, 1, 2);
            UEScriptHooks.Clear(usual);
            Both("after the hook", true);
        }
        finally { (UEGameEngineNatives.ClipboardCopy, UEGameEngineNatives.ClipboardPaste, UEModGuard.MayRunConsole) = (copy, paste, console); }
    }

    /// <summary>While mods are loaded: what scripts of the game give the engine as console text, with the guard off, because a mod may have changed it before.</summary>
    static void ConsoleLinesWithMods()
    {
        var natives = Natives();
        var (may, refused, word) = (UEModGuard.MayRunConsole, UEModGuard.Refused, UEConsoleCommand.SaveGameHandler);
        var classes = HP1.Core.UEClassRegistry.Shared;
        var ran = new List<string>();
        var log = new List<string>();
        try
        {
            HP1.Core.UEClassRegistry.Shared = new HP1.Core.UEClassRegistry();
            UEConsoleCommand.SaveGameHandler = slot => { ran.Add("save " + slot); return ""; };
            UEModGuard.Refused = log.Add;
            var interp = new UEInterpreter();
            var console = new UEObject { Interp = interp, Class = new UELib.Core.UClass { Name = new UELib.Core.UName("Console") } };
            var player = new UEObject { Interp = interp, Class = new UELib.Core.UClass { Name = new UELib.Core.UName("PlayerPawn") } };
            void Run(UEObject self, string line) => natives.GetByName("ConsoleCommand")(interp, new UEFrame { Object = self }, new object[] { line });
            string Ran(UEObject self, string line)
            {
                ran.Clear();
                Run(self, line);
                return string.Join("|", ran);
            }
            var typed = natives.MainRuntime.Input.Typed = new UETypedLine();
            string Entered(string text, string line)
            {
                foreach (char c in text) typed.Char(c);
                typed.KeyDown("Enter", false);
                try { return Ran(console, line); }
                finally { typed.KeyDone(); }
            }

            UEModGuard.MayRunConsole = null;
            Is("without mods the console runs a line", Ran(console, "SaveGame 3"), "save 3");
            UEModGuard.MayRunConsole = CallPolicy.MayScriptsRunConsole;
            Is("a line that a mod put there", Entered("hello", "SaveGame 3"), "");
            Is("a line that nobody typed", Ran(console, "SaveGame 3"), "");
            Is("a line that the player typed", Entered("SaveGame 3", "SaveGame 3"), "save 3");
            Check("the log names the refused ones", log.Count == 2 && log.TrueForAll(line => line.Contains("SaveGame 3")), string.Join("|", log));
            natives.ConsoleWord = line => { ran.Add(line); return Array.Empty<string>(); };
            Is("words of the Lua mods have their own rule", Ran(console, "lua 1"), "lua 1");
            Is("the game's player saves", Ran(player, "SaveGame 9"), "save 9");
        }
        finally
        {
            (UEModGuard.MayRunConsole, UEModGuard.Refused, UEConsoleCommand.SaveGameHandler) = (may, refused, word);
            HP1.Core.UEClassRegistry.Shared = classes;
        }
    }

    /// <summary>SET Input as the key page of the menu makes it, and what a mod would make of it.</summary>
    static void KeyBindingsWithMods()
    {
        var input = new UEInput();
        input.LoadBindings(new Dictionary<string, string> { ["Aliases[0]"] = "(Command=\"Jump | Axis aUp\",Alias=Jump)", ["Space"] = "Jump | Set x y", ["Escape"] = "quit" });
        Func<string, bool> may = UEModGuard.MayRunConsole;
        try
        {
            UEModGuard.MayRunConsole = null;
            Check("without mods any key", !UEModGuard.RefusesBinding("SET Input F5 savegame 1", input, _ => true));
            UEModGuard.MayRunConsole = CallPolicy.MayScriptsRunConsole;
            bool Refused(string line) => UEModGuard.RefusesBinding(line, input, key => key is "F5" or "Space" or "Q");
            foreach (string line in new[] { "SET Input F5 JUMP", "SET Input Q", "SET Input  Q ", "SET Input Space JUMP | SET X Y | BUTTON BBROOMACTION", "SET Input F5  |  button bOpenMap",
                "KEYBINDING F5", "set ini:Engine.Engine.ViewportManager TextureDetail High", "SaveGame 9" })
                Check("the key page: " + line, !Refused(line));
            foreach (string line in new[] { "SET Input F5 savegame 1", "SET Input F5 Jump | savegame 1", "set\tinput F5 quit", "SET Input F5 Set x y", "SET Input Aliases[0] Jump", "SET Input F5 button a b",
                "SET Input F5 button a|quit", "SET Engine.Input F5 quit", "set ini:Engine.Input F5 quit", "set \"input\" F5 quit" })
                Check("not the key page: " + line, Refused(line));
        }
        finally { UEModGuard.MayRunConsole = may; }
    }
}
