// What scripts can reach through the game: the lists (HPEngine.Lua/CallPolicy.cs), hp.console, the engine's own checks while Lua code runs
// (UEModGuard) and the file names it takes at any time (UESafePath).
using HP1.Core;
using HP1.UEScript;
using HPEngine.Lua;

static partial class Program
{
    static void CallLists()
    {
        // One of each kind: console, settings, saves, clipboard, files, the cache.
        foreach (string name in new[] { "ConsoleCommand", "consolecommand", "SaveConfig", "SaveGameSaveInfo", "PasteFromClipboard", "CreateTextureFromBMP", "MoveCacheEntry" })
            Check("may not call " + name, !CallPolicy.MayCall(name) && !CallPolicy.MayCallNative(name));
        foreach (string name in new[] { "PlaySound", "SETCOLLISION" }) Check("may call " + name, CallPolicy.MayCall(name) && CallPolicy.MayCallNative(name));
        Check("a function of the game's scripts", CallPolicy.MayCall("Trigger") && !CallPolicy.MayCallNative("Trigger"));
        foreach (string name in new[] { "", "Destroy", "GotoState", "AllActors", "DynamicLoadObject", "SetPropertyText" }) Check("a native not on the list: " + name, !CallPolicy.MayCallNative(name));
    }

    static void ConsoleLists()
    {
        foreach (string line in new[] { "SLOMO 1", "slomo 0.5", "slomo 1", "slomo 0.1", "slomo 10", "summon Jellybean", "summon hgame.Jellybean", "Summon  Jellybean ",
            "behindview 1", "BehindView true", "viewself", "viewclass ChestWood", "cam_fov 90", "Cam_Distance -20.5", "cam_mode Free", "cam_target Harry0", "cam_syncpos 0" })
            Check("allowed: " + line, CallPolicy.MayRunConsole(line));
        foreach (string line in new[] { null, "", " ", "set x y z", "savegame 1", "SaveGame 1", "loadgame 1", "savepactors", "exec file.txt", "open Duel01", "exit", "quit", "flush", "shot", "get x y",
            "setres 640x480", "admin set x y z", "fov 90", "setbob 0", "cam_savesettings 1", "cam_loadsettings 1", "cam_cutcommand x", "start notepad",
            "stat", "stat fps", "open", "slomo 1 | savegame 1", "slomo 1|savegame 1", "slomo 1;savegame 1", "slomo 1\nsavegame 1", "slomo 1\rsavegame 1",
            "slomo 1\0", "slomo\t1", "slomo 1\u2028savegame 1", "\nslomo 1", "slomo \"1\"",
            "slomo", "slomo 0", "slomo 0.09", "slomo 10.1", "slomo -1", "slomo 1e1", "slomo nan", "slomo inf", "slomo 1,5", "slomo 1 2", "slomo 0x1", "slomo \u0661",
            "summon", "summon a b", "summon ..\\x", "summon a/b.c", "summon a.b.c", "summon a.", "summon .a", "summon c:x.y", "summon 9x",
            "behindview", "behindview savegame", "viewself 1", "cam_fov", "cam_fov x", "cam_fov 1 2", "cam_mode a|b", "cam_mode",
            "luaallow", "luaallow x", "LuaAllow x", " luaallow  x", "luaallow\tx", "luadeny", "LUADENY x", "lua 1", "luareload", "luamods", new string('a', 100_000), "slomo " + new string(' ', 100_000) + "1" })
            Check("refused: " + (line == null ? "null" : HpShort(line)), !CallPolicy.MayRunConsole(line) && (line == "savepactors" || !CallPolicy.MayScriptsRunConsole(line)));
        Check("scripts of the game may store the level", CallPolicy.MayScriptsRunConsole("SavePActors") && CallPolicy.MayScriptsRunConsole("slomo 1")
            && !CallPolicy.MayScriptsRunConsole("SavePActors x") && !CallPolicy.MayScriptsRunConsole("SavePActors|savegame 1") && !CallPolicy.MayScriptsRunConsole(null));
    }

    static string HpShort(string line) => (line.Length > 40 ? line[..40] : line).Replace("\n", "\\n").Replace("\r", "\\r").Replace("\0", "\\0");

    static void ConsoleCommandOfMods()
    {
        var rig = new Rig("function try(line) local ok, got = pcall(hp.console, line) hp.message(tostring(ok) .. ' ' .. tostring(got)) end "
            + "hp.on('key', function(k) try(k) end)");
        rig.Host.Raise("key", "slomo 1", true);
        Said("needs a level", rig, "false hp.console: no level has started yet");
        rig.Host.LevelStart(false);
        rig.Host.Raise("key", "slomo 1", true);
        Said("the output is returned", rig, "true output of slomo 1");
        rig.Host.Raise("key", "savegame 1", true);
        string said = rig.Said();
        Check("a refused line names itself and what is allowed", said.StartsWith("false hp.console: 'savegame 1' is not allowed") && said.Contains("slomo"), said);
        foreach (string line in new[] { "open Duel01", "OPEN", " open x.usa" })
        {
            rig.Host.Raise("key", line, true);
            Said("open: " + line, rig, "false hp.console: 'open' is not allowed: use hp.travel(map)");
        }
        rig.Host.Raise("key", new string('x', 5000), true);
        Check("a long line is shortened", rig.Said().Length < 1000);
        Check("only the allowed one reached the game", rig.World.Calls.SequenceEqual(new[] { "Console slomo 1" }), string.Join("|", rig.World.Calls));

        rig = new Rig("local ok, e = pcall(hp.on, ('x'):rep(100000), print) hp.message(tostring(#e < 200)) hp.message(select(2, pcall(hp.on, 'tikc', print)))");
        Said("an unknown event is shortened", rig, "true|unknown event 'tikc', did you mean 'tick'?");
    }

    static void GuardScope()
    {
        var switches = new List<bool>();
        var refused = new List<string>();
        var (switched, log) = (UEModGuard.Switched, UEModGuard.Refused);
        UEModGuard.Switched = switches.Add;
        UEModGuard.Refused = refused.Add;
        try
        {
            Check("off by itself", !UEModGuard.Active && !UEModGuard.Refuses("x"));
            using (UEModGuard.Enter())
            {
                using (UEModGuard.Enter()) Check("on inside", UEModGuard.Refuses("one"));
                Check("still on", UEModGuard.Active);
                using (UEModGuard.Lift())
                {
                    Check("lifted", !UEModGuard.Active && !UEModGuard.Refuses("two"));
                    using (UEModGuard.Enter()) Check("on again inside a lift", UEModGuard.Active);
                    Check("lifted again", !UEModGuard.Active);
                }
                try { using (UEModGuard.Lift()) throw new InvalidOperationException(); } catch (InvalidOperationException) { }
                Check("on after an exception in a lift", UEModGuard.Active);
                bool other = true;
                var thread = new Thread(() => other = UEModGuard.Active);
                thread.Start();
                thread.Join();
                Check("other threads are not affected", !other);
            }
            Check("off after", !UEModGuard.Active);
            Check("switches", string.Join(" ", switches) == "True False True False True False True False", string.Join(" ", switches));
            Check("the log hears refusals", refused.SequenceEqual(new[] { "one" }), string.Join("|", refused));
        }
        finally { (UEModGuard.Switched, UEModGuard.Refused) = (switched, log); }

        // Around the scripts of a mod.
        var seen = new List<string>();
        var rig = new Rig("hp.on('tick', function() hp.message('m') end) hp.on('key', function() hp.message('k') error('x') end) hp.on('level_end', function() while true do hp.message('l') end end)");
        rig.World.OnMessage = m =>
        {
            seen.Add(m + UEModGuard.Active);
            if (m != "m") return;
            using (UEModGuard.Lift())
            {
                rig.Host.Raise("key", "a", true);   // a hook: game code that leads to Lua again
                seen.Add("lift" + UEModGuard.Active);
            }
        };
        rig.Tick(0.1f);
        Check("on while Lua runs, at any depth, also after an error", string.Join(" ", seen.Where(s => s.Length < 12)) == "mTrue kTrue liftFalse" && !UEModGuard.Active, string.Join(" ", seen));
        rig.World.OnMessage = null;
        rig.Host.LevelStart(false);
        rig.Host.LevelEnd("x");
        Check("off after a limit", !UEModGuard.Active);
        rig.World.OnMessage = _ => seen.Add("console" + UEModGuard.Active);
        rig.Host.RunConsole("hp.message('c')");
        Check("on for the console's Lua", seen[^1] == "consoleTrue" && !UEModGuard.Active);
    }

    /// <summary>No Lua mod is loaded: settings go the way they do in HPEngine without Lua, file names keep the rule (it is for every mod).</summary>
    static void WithoutMods()
    {
        var may = UEModGuard.MayRunConsole;
        UEModGuard.MayRunConsole = null;
        try
        {
            string dir = Path.Combine(_mod, "no mods"), system = Path.Combine(dir, "System");
            foreach (string folder in new[] { "System", "Maps" }) Directory.CreateDirectory(Path.Combine(dir, folder));
            var config = new UEConfig(null, null, new UEConfig.FileStore(system));
            config.Set(UEConfig.ScopeUser, "S", "Key", "a\nb=c");
            Check("without mods: a line break in a value", File.ReadAllText(Path.Combine(system, "DefUser.ini")) == "[S]\nKey=a\nb=c\n\n");
            Check("without mods: a save in a folder", UELevelRuntime.SaveBodyPath(dir, "../x") == null);
            File.WriteAllText(Path.Combine(dir, "Maps", "pic.bmp"), "text");
            var log = new List<string>();
            UETextureImport.CreateTextureFromBMP(null, "Pic", "..\\Maps\\pic.bmp", system, log.Add);
            Check("without mods: a picture elsewhere", log.Exists(line => line.Contains("NoFindImport")), string.Join("|", log));
        }
        finally { UEModGuard.MayRunConsole = may; }
    }

    // What the engine does after it has written a save when no mod host listens (UEGameEngineNatives, SaveWritten null): one question whether there
    // is a file of Lua mods. No: nothing on the disk is touched. Yes: it belongs to the save that is gone, so it goes too.
    static void SavesWithoutMods()
    {
        string dir = Path.Combine(_mod, "saves without mods"), save = Path.Combine(dir, "save0.hp1sav"), other = Path.Combine(dir, "save1.hp1sav.lua.json");
        Directory.CreateDirectory(dir);
        File.WriteAllText(save, "save");
        File.WriteAllText(other, "{}");
        var old = new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc);
        void Age() { foreach (string path in Directory.GetFiles(dir).Append(dir)) Directory.SetLastWriteTimeUtc(path, old); }
        string State() => string.Join(" ", Directory.GetFiles(dir).Order().Append(dir).Select(path => $"{Path.GetFileName(path)}:{Directory.GetLastWriteTimeUtc(path) == old}"));
        const string untouched = "save0.hp1sav:True save1.hp1sav.lua.json:True saves without mods:True";
        Age();
        UELevelRuntime.DropLuaData(save);
        Is("without mods, no data of Lua mods: nothing is touched", State(), untouched);
        foreach (bool readOnly in new[] { false, true })
        {
            File.WriteAllText(save + ".lua.json", "{}");
            if (readOnly) File.SetAttributes(save + ".lua.json", FileAttributes.ReadOnly);
            Age();
            UELevelRuntime.DropLuaData(save);
            Is($"without mods, data of an older save (read-only {readOnly}): only it goes", State(), untouched.Replace("saves without mods:True", "saves without mods:False"));
        }
    }

    // A tick must not allocate (DECISIONS 2026-12-23): what the calls, collision links and settings of a tick ask about mods costs no memory without one.
    static void NothingAllocatedWithoutMods()
    {
        var may = UEModGuard.MayRunConsole;
        long links = CollisionHashReplica.MaxLinks;
        (UEModGuard.MayRunConsole, CollisionHashReplica.MaxLinks) = (null, long.MaxValue);
        try
        {
            var s = new Script();
            var fn = s.Usual();
            UEVal[] args = { UEVal.FromObject(3), UEVal.FromObject(4) };
            s.OnBody = (_, _) => { };
            var input = new UEInput();
            var hasHook = typeof(UEInterpreter).GetMethod("HasHook", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).CreateDelegate<Func<UELib.Core.UFunction, bool>>();
            bool any = false;
            long Bytes(Action work)
            {
                for (int i = 0; i < 200; i++) work();   // first calls fill caches
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 2000; i++) work();
                return GC.GetAllocatedBytesForCurrentThread() - before;
            }
            Is("without mods: the guards allocate nothing", Bytes(() => any |= UEModGuard.Loaded | UEModGuard.Refuses("x") | UEModGuard.RefusesConsole("x") | UEModGuard.RefusesTravel("x")
                | UEModGuard.RefusesTyped("x", null) | UEModGuard.RefusesBinding("SET Input F1 exit", input, null) | UEModGuard.RefusesClipboard(input) | hasHook(fn)) + " " + any, "0 False");

            // The call of a script function costs what it does without the seam: as much before any hook, while another function has one, and after it.
            void Call() => s.Interp.InvokeV(s.Self, fn, args);
            long never = Bytes(Call);
            var elsewhere = s.Usual("Elsewhere");
            UEScriptHooks.Set(elsewhere, (_, _, _, _, original) => original());
            long other = Bytes(Call);
            UEScriptHooks.Clear(elsewhere);
            Is("a call without a hook allocates the same, whatever others have", $"{other - never} {Bytes(Call) - never}", "0 0");
            UEScriptHooks.Set(fn, (_, _, _, _, original) => original());
            Check("(a hook does allocate: the count sees it)", Bytes(Call) > never);
            UEScriptHooks.Clear(fn);
        }
        finally { (UEModGuard.MayRunConsole, CollisionHashReplica.MaxLinks) = (may, links); }
    }

    static void GuardedEngine()
    {
        string dir = Path.Combine(_mod, "settings");
        var config = new UEConfig(null, null, new UEConfig.FileStore(dir));
        using (UEModGuard.Enter())
        {
            config.Set(UEConfig.ScopeUser, "S", "Key", "lua");
            config.SetSectionValues(UEConfig.ScopeUser, "S", "List", new[] { "lua" });
            config.Reset(UEConfig.ScopeUser, "S");
        }
        Check("no setting is saved for a script", Directory.GetFiles(dir).Length == 0 && !config.HasOverlay(UEConfig.ScopeUser, "S", "Key") && !config.HasOverlay(UEConfig.ScopeUser, "S", "List"));
        config.Set(UEConfig.ScopeUser, "S", "Key", "game\r\n[Engine.Input]\r\nF1=exit");
        config.Set(UEConfig.ScopeUser, "S", "Other", "plain = value");
        string text = File.ReadAllText(Path.Combine(dir, "DefUser.ini"));
        Check("a line break in a value adds no line to the file", text == "[S]\nKey=game\nOther=plain = value\n\n", text);

        string saves = Path.Combine(_mod, "saves"), info = Path.Combine(saves, "GameSaveInfo1");
        Directory.CreateDirectory(saves);
        using (UEModGuard.Enter()) Check("no save info for a script", !UELevelRuntime.WriteGameSaveInfo(info, new UEObject()) && !File.Exists(info));
        Check("save info of the game", UELevelRuntime.WriteGameSaveInfo(UELevelRuntime.GameSaveInfoPath(saves, "GameSaveInfo1"), new UEObject()) && File.Exists(info));
        string outside = "escape-" + Guid.NewGuid().ToString("N");
        foreach (string name in new[] { "..\\" + outside, "../" + outside, "sub/../../" + outside, Path.Combine(_mod, outside), "sub\\" + outside, outside + ".", outside + " ", outside + ":x", "NUL" })
        {
            string path = UELevelRuntime.GameSaveInfoPath(saves, name);
            Check("save info outside the folder: " + name, path == null && !UELevelRuntime.WriteGameSaveInfo(path, new UEObject()) && !UELevelRuntime.LoadGameSaveInfo(saves, name, new UEObject()));
        }
        Check("nothing was written outside", Directory.GetFileSystemEntries(_mod, outside + "*").Length == 0 && Directory.GetFileSystemEntries(saves).Length == 1);
    }

    static void SafePaths()
    {
        string root = Path.Combine(_mod, "game"), save = Path.Combine(root, "Save"), system = Path.Combine(root, "System");
        string Rel(string name, string folder) => UESafePath.Inside(folder, system, name) is { } path ? Path.GetRelativePath(root, path).Replace('\\', '/') : "refused";
        void Is(string name, string folder, string expected) => Check("path " + HpShort(name ?? "null"), Rel(name, folder) == expected, Rel(name, folder));

        Is("..\\Save\\SaveGameSnap1.bmp", save, "Save/SaveGameSnap1.bmp");
        Is("../Save/SGS/a b.bmp", save, "Save/SGS/a b.bmp");
        Is("..\\music\\sm_x_01.ogg", Path.Combine(root, "Music"), "music/sm_x_01.ogg");
        Is("Cutscenes\\00001PrivetIntro.int", system, "System/Cutscenes/00001PrivetIntro.int");
        Is("Cutscenes\\.\\a..b.int", system, "System/Cutscenes/a..b.int");
        foreach (string name in new[] { null, "", ".", "..\\Save", "..\\Save\\", "..\\x.bmp", "..\\Save\\..\\x.bmp", "..\\Save\\a\\..\\..\\x.bmp", "..\\Savefile\\x", "..\\..\\x",
            "C:\\x.bmp", "C:x.bmp", "\\x.bmp", "/x.bmp", "\\\\server\\share\\x", "//server/share/x", "\\\\?\\C:\\x", "\\\\.\\NUL",
            "..\\Save\\x.bmp:s", "..\\Save\\x.bmp::$DATA", "..\\Save\\x.", "..\\Save\\x ", "..\\Save\\d.\\x", "..\\Save\\...\\x", "..\\Save\\.. \\x",
            "..\\Save\\NUL", "..\\Save\\con.bmp", "..\\Save\\Aux .txt", "..\\Save\\COM1", "..\\Save\\lpt9.x.y", "..\\Save\\COM\u00b9", "..\\Save\\conin$", "..\\Save\\CONOUT$.x", "..\\Save\\prn\\x",
            "..\\Save\\a\0b", "..\\Save\\a\nb", "..\\Save\\a*b", "..\\Save\\a?b", "..\\Save\\a|b", "..\\Save\\a\"b", "..\\Save\\a<b", "..\\Save\\" + new string('a', 40_000) })
            Is(name, save, "refused");

        foreach (string name in new[] { "a..b", "com10", new string('x', 255) }) Check("plain " + HpShort(name), UESafePath.IsPlain(name));
        foreach (string name in new[] { null, "..", "a\\b", "a/b", "a:b", "a.", "nul", new string('x', 256) }) Check("not plain " + HpShort(name ?? "null"), !UESafePath.IsPlain(name));
        Check("255 characters below a folder", UESafePath.Inside(_mod, _mod, "a\\" + new string('x', 255)) != null && UESafePath.Inside(_mod, _mod, "a\\" + new string('x', 256)) == null
            && UESafePath.Inside(_mod, _mod, new string('x', 256) + "\\a") == null);
    }
}
