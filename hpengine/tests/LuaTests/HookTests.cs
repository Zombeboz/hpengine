// hp.before, hp.after and hp.instead (HPEngine.Lua/HookTable.cs) against FakeHooks: order, arguments, results, errors, depth and limits.
using System.Reflection;
using System.Runtime.CompilerServices;
using HP1.Core;
using HPEngine.Lua;
using HP1.UEScript;
using UELib;
using UELib.Core;

static partial class Program
{
    /// <summary>Mods with ChestBronze.Open(a, b), which gives 1, already in the game.</summary>
    static Rig HookRig(params string[] scripts) => new(rig => rig.Hooks.Add("ChestBronze", "Open"), scripts);

    static object Open(Rig rig, params object[] args) => rig.Hooks.Run(rig.World["ChestWood0"], "Open", args.Length > 0 ? args : new object[] { 1.0, 2.0 });

    /// <summary>What the game got from the call, and what ran since the last one.</summary>
    static void Opens(string name, Rig rig, string expected, params object[] args)
    {
        object got = Open(rig, args);
        Is(name, $"{rig.Said()} | {string.Join(" ", rig.Hooks.Ran.Select(r => r.Replace("Open ", "")))} -> {got}", expected);
        rig.Hooks.Ran.Clear();
    }

    static void HookValues()
    {
        const string keep = "hp.before('ChestBronze', 'Open', function() end) hp.after('ChestBronze', 'Open', function() end) ";
        Opens("nothing returned keeps all", HookRig(keep), " | 1,2 -> 1");
        Opens("instead without original", HookRig("hp.instead('ChestBronze', 'Open', function() return 7 end)"), " |  -> 7");
        Opens("instead without a result", HookRig("hp.instead('ChestBronze', 'Open', function() end)"), " |  -> 0");
        Opens("original twice", HookRig("hp.instead('ChestBronze', 'Open', function(self, original) original() return original(5) + 1 end)"), " | 1,2 5,2 -> 2");

        // A value that does not fit: an error of that mod, and the value there was stays.
        const string error = "Lua mod A error: needs a number, got x";
        foreach (var (name, script, expected) in new[]
        {
            ("an argument", "hp.before('ChestBronze', 'Open', function() return { 5, 'x' } end)", error + " | 1,2 -> 1"),
            ("a result", "hp.after('ChestBronze', 'Open', function() return 'x' end)", error + " | 1,2 -> 1"),
            ("a result after original", "hp.instead('ChestBronze', 'Open', function(self, original) original() return 'x' end)", error + " | 1,2 -> 1"),
            ("a result without original", "hp.instead('ChestBronze', 'Open', function() return 'x' end)", error + " | 1,2 -> 1"),
            ("no table", "hp.before('ChestBronze', 'Open', function() return 5 end)", "Lua mod A error: hp.before: return nothing or a table of arguments | 1,2 -> 1"),
        })
        {
            var rig = HookRig(script);
            Opens("does not fit: " + name, rig, expected);
            Check("and the mod runs: " + name, rig.State("A") == LuaModState.Running);
        }

        // Out parameters: before sets what goes in, original gives what comes out after the result, after sees it in its place.
        var outs = new Rig(rig => rig.Hooks.Add("ChestBronze", "Open", args => { args[1] = (double)args[1] + 10; return 1.0; }, @out: 1), @"
            hp.before('ChestBronze', 'Open', function(self, a, b) return { nil, 3 } end)
            hp.instead('ChestBronze', 'Open', function(self, original, a, b) local result, out = original(a, b) hp.message(b .. ' ' .. out) return result end)
            hp.after('ChestBronze', 'Open', function(self, result, a, b) hp.message(b) end)");
        object[] given = { 1.0, 2.0 };
        Opens("out parameters", outs, "3 13|13 | 1,3 -> 1", given);
        Is("the caller gets the out value", given[1].ToString(), "13");

        // A list or struct that a script only passes on is no change, although a struct cannot be written.
        var passes = HookRig("hp.instead('ChestBronze', 'Open', function(self, original, ...) return original(...) end)");
        Opens("a struct is passed on", passes, " | System.Collections.Generic.Dictionary`2[System.String,System.Object],System.Object[] -> 1",
            new Dictionary<string, object> { ["R"] = (byte)255 }, new object[] { 1, null, 3 });
    }

    static void HookErrors()
    {
        const string healthy = "hp.before('ChestBronze', 'Open', function() hp.message('b') end) hp.instead('ChestBronze', 'Open', function(self, original) hp.message('i') return original() + 1 end) "
            + "hp.after('ChestBronze', 'Open', function() hp.message('a') end)";
        foreach (var (name, script, expected) in new[]
        {
            ("before", "hp.before('ChestBronze', 'Open', function() error('x', 0) end)", "b|Lua mod B error: x|i|a | 1,2 -> 2"),
            ("after", "hp.after('ChestBronze', 'Open', function() error('x', 0) end)", "b|i|a|Lua mod B error: x | 1,2 -> 2"),
            ("instead, before original", "hp.instead('ChestBronze', 'Open', function(self, original) error('x', 0) end)", "b|Lua mod B error: x|i|a | 1,2 -> 2"),
            ("instead, after original", "hp.instead('ChestBronze', 'Open', function(self, original) original() error('x', 0) end)", "b|i|Lua mod B error: x|a | 1,2 -> 2"),
            ("instead, a limit", "hp.instead('ChestBronze', 'Open', function(self, original) while true do end end)", "b|Lua mod B stopped: ran longer than 100 ms|i|a | 1,2 -> 2"),
        })
            Opens("an error in " + name, HookRig(healthy, script), expected);

        var strict = Rig.Strict(rig => rig.Hooks.Add("ChestBronze", "Open"), "hp.before('ChestBronze', 'Open', function() error('x', 0) end) hp.after('ChestBronze', 'Open', function() hp.message('never') end)");
        Opens("a mod that stops loses its hooks at once", strict, "Lua mod A stopped: x | 1,2 -> 1");
        Check("and the game is not hooked any more", strict.Hooks.Functions[0].Hook == null);

        // A fault of the game's own function goes on to the game, as without a hook.
        var broken = new Rig(rig => rig.Hooks.Add("ChestBronze", "Open", _ => throw new InvalidOperationException("of the game")),
            "hp.instead('ChestBronze', 'Open', function(self, original) return original() end)");
        Check("a fault of the function itself", Throws<InvalidOperationException>(() => Open(broken)) && broken.Hooks.Ran.Count == 1 && broken.Said() == "");

        var late = HookRig("hp.instead('ChestBronze', 'Open', function(self, original) if kept then kept() end kept = original return original() end)");
        Open(late);
        late.Hooks.Ran.Clear();
        Opens("original after its hook has ended", late, "Lua mod A error: main.lua:1: original: the hook it belongs to has ended | 1,2 -> 1");
    }

    /// <summary>The game's own work is neither charged to a mod nor guarded, unless the mod asked for it or changed it.</summary>
    static void HookOriginal()
    {
        const string plain = "hp.instead('ChestBronze', 'Open', function(self, original, a) return original(a) end)";
        var guarded = new List<bool>();
        Rig Guarded(params string[] scripts)
        {
            guarded.Clear();
            return new Rig(rig => rig.Hooks.Add("ChestBronze", "Open", _ => { guarded.Add(UEModGuard.Active); return 1.0; }), scripts);
        }
        Open(Guarded(plain, plain));
        Is("the game's own arguments", string.Join(" ", guarded), "False");
        Open(Guarded(plain, "hp.instead('ChestBronze', 'Open', function(self, original, a) return original(a + 1) end)"));
        Is("changed by an outer hook", string.Join(" ", guarded), "True");
        Open(Guarded("hp.before('ChestBronze', 'Open', function(self, a) return { a + 1 } end)"));
        Is("changed by a before hook", string.Join(" ", guarded), "True");
        var rig = Guarded(plain + " hp.on('key', function() hp.find('ChestWood0'):call('Open') end)");
        rig.World.OnCall = (actor, _) => rig.Hooks.Run(actor, "Open", 1.0, 2.0);
        rig.Host.LevelStart(false);
        rig.Host.Raise("key", "k", true);
        Is("called by a mod", string.Join(" ", guarded), "True");

        Open(Guarded("hp.instead('ChestBronze', 'Open', function(self, original) original() return original() end)"));
        Is("a second run is the mod's", string.Join(" ", guarded), "False True");

        using var clock = new StoppedClock();
        static double Slow(object[] _) { Pass(130); return 1; }
        Rig Slowly(string script) => new(r => r.Hooks.Add("ChestBronze", "Open", a => Slow(a)), script);
        Opens("a slow function is not the mod's time", Slowly(plain), " | 1,2 -> 1");
        Opens("but the second run is", Slowly("hp.instead('ChestBronze', 'Open', function(self, original) original() return original() + 1 end)"),
            "Lua mod A stopped: ran longer than 100 ms | 1,2 1,2 -> 1");
        rig = Slowly(plain + " hp.on('key', function() hp.find('ChestWood0'):call('Open') end)");
        rig.World.OnCall = (actor, _) => rig.Hooks.Run(actor, "Open", 1.0, 2.0);
        rig.Host.LevelStart(false);
        rig.Host.Raise("key", "k", true);
        Said("and so is one that the mod called", rig, "Lua mod A stopped: ran longer than 100 ms");
    }

    static UnrealPackage Package(string path, params UClass[] classes)
    {
        var package = (UnrealPackage)RuntimeHelpers.GetUninitializedObject(typeof(UnrealPackage));
        typeof(UnrealPackage).GetField("_FullPackageName", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(package, path);
        typeof(UnrealPackage).GetProperty("Exports").SetValue(package, classes.Select(c => new UExportTableItem { Object = c }).ToList());
        foreach (var c in classes) typeof(UObject).GetProperty("Package").SetValue(c, package);
        return package;
    }

    /// <summary>
    /// The path that a mod took to the clipboard and to the console: Ctrl put into the box's KeyDown, the pasted text read by a hook on InsertText, and another
    /// text returned by GetValue. No hook on those classes, nor through Object, from which they come.
    /// </summary>
    static void HookTextBoxes()
    {
        var s = new Script("UWindowEditBox");
        var root = new UClass { Name = new UName("Object") };
        UClass Child(string name, UClass of) => new() { Name = new UName(name), Super = of };
        var windows = Child("UWindowBase", root);
        var (box, console, own, chest) = (Child("HPMenuOptionEditBox", s.Class), Child("Console", root), Child("HPConsole", null), Child("Chest", root));
        (s.Class.Super, own.Super) = (windows, console);
        var shared = s.Add("Shared", "(a", v => Script.CallBody(v("a")).Concat(Script.Return()), owner: root);
        var insert = s.Usual("InsertText");
        var hooks = new GameHooks((GameWorld)RuntimeHelpers.GetUninitializedObject(typeof(GameWorld)), s.Interp);
        var classes = UEClassRegistry.Shared;
        try
        {
            var registry = UEClassRegistry.Shared = new UEClassRegistry();
            registry.RegisterPackage(Package("System/Core.u", root));
            registry.RegisterPackage(Package("System/UWindow.u", windows, s.Class, console));
            registry.RegisterPackage(Package("System/hgame.u", box, own, chest));
            foreach (string cls in new[] { "UWindowEditBox", "hgame.hpmenuoptioneditbox", "UWindowBase", "Console", "HPConsole" })
                Check("no hook on " + cls, Throws<CommandException>(() => hooks.Find(cls, cls.Contains("box", StringComparison.OrdinalIgnoreCase) ? "InsertText" : "Shared")));
            string why = null;
            try { hooks.Find("HPConsole", "Shared"); } catch (CommandException e) { why = e.Message; }
            Is("the reason", why, "HPConsole is a part of the game's console, menus and text boxes, and those cannot be hooked");

            var point = hooks.Find("Object", "Shared");
            hooks.Set(point, point.Covers, (_, call) => { s.Log.Add("hook"); call.Run(forMod: false); });
            Is("a text box, through Object", s.Run(shared, 1), "body 1 -> none (1)");
            s.Self.Class = chest;
            Is("another object, through Object", s.Run(shared, 1), "hook|body 1 -> none (1)");
        }
        finally
        {
            UEClassRegistry.Shared = classes;
            UEScriptHooks.Clear(shared);
            UEScriptHooks.Clear(insert);
        }
    }

    static readonly PropertyInfo ChildrenProperty = typeof(UStruct).GetProperty("Children", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    static UField Children(UStruct of) => (UField)ChildrenProperty.GetValue(of);
}
