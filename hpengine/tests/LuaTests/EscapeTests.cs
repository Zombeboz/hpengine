// What a hostile mod would try to get out of the sandbox, one method per way: compiled code, files, the game. The network's ways are in NetworkTests.cs.
using HP1.UEScript;
using HPEngine.Lua;
using UELib.Core;
using UELib.Flags;
using global::Lua;
using global::Lua.Runtime;

static partial class Program
{
    static string Repeat(string s, int n) => string.Concat(Enumerable.Repeat(s, n));

    /// <summary>
    /// The first instruction that leads outside its function, or null. The interpreter checks none of this: it would read and write foreign memory. So the
    /// code is looked at here and not run.
    /// </summary>
    static string OutOfBounds(Prototype p)
    {
        var code = p.Code;
        for (int pc = 0; pc < code.Length; pc++)
        {
            var i = code[pc];
            int registers = p.MaxStackSize, constants = p.Constants.Length, line = pc;
            string Bad(string what) => $"{p.ChunkName}, instruction {line}: {what}";
            bool Fits(int operand) => operand < 256 ? operand < registers : operand - 256 < constants;
            switch (i.OpCode)
            {
                case OpCode.Jmp or OpCode.ForLoop or OpCode.ForPrep or OpCode.TForLoop when pc + 1 + i.SBx < 0 || pc + 1 + i.SBx >= code.Length: return Bad($"jumps to {pc + 1 + i.SBx} of {code.Length}");
                case OpCode.LoadK when i.Bx >= constants: return Bad($"constant {i.Bx} of {constants}");
                case OpCode.Closure when i.Bx >= p.ChildPrototypes.Length: return Bad($"function {i.Bx}");
                case OpCode.GetUpVal or OpCode.SetUpVal or OpCode.GetTabUp when i.B >= p.UpValues.Length: return Bad($"upvalue {i.B}");
                case OpCode.Move or OpCode.Unm or OpCode.Not or OpCode.Len or OpCode.TestSet or OpCode.GetTable or OpCode.Self when i.B >= registers: return Bad($"register {i.B} of {registers}");
                case OpCode.GetTable or OpCode.GetTabUp or OpCode.Self when !Fits(i.C): return Bad($"operand {i.C}");
                case OpCode.Add or OpCode.Sub or OpCode.Mul or OpCode.Div or OpCode.Mod or OpCode.Pow or OpCode.Eq or OpCode.Lt or OpCode.Le or OpCode.SetTable or OpCode.SetTabUp
                    when !Fits(i.B) || !Fits(i.C): return Bad($"operands {i.B} {i.C}");
                case OpCode.Call or OpCode.TailCall when i.B > 0 && i.A + i.B > registers: return Bad($"arguments up to {i.A + i.B} of {registers}");
                case OpCode.Concat: return Bad("the library's own ..");
            }
            // Of these, A is no register.
            if (i.OpCode is not (OpCode.Jmp or OpCode.Eq or OpCode.Lt or OpCode.Le or OpCode.SetTabUp or OpCode.ExtraArg) && i.A >= registers) return Bad($"register {i.A} of {registers}");
        }
        foreach (var child in p.ChildPrototypes) if (OutOfBounds(child) is string bad) return bad;
        return null;
    }

    /// <summary>Source that needs larger numbers than an instruction can hold is refused before it runs.</summary>
    static void CodeFits()
    {
        using var state = LuaState.Create();
        string Look(string code)
        {
            var nothing = new LuaFunction("concat", (_, _) => new ValueTask<int>(0));
            try { return OutOfBounds(CodeRewriter.Apply(state.Load(code, "@test", state.Environment).Proto, (_, _) => nothing)) ?? "fits"; }
            catch (LuaCompileException e) { return e.Message.Contains("too complex") || e.Message.Contains("too long") ? "refused" : e.Message; }
        }
        // The same case at a size that fits must run, or the limits would be too low.
        const string concat = "local a, b = '', '' ", select = "local function f(...) return select('#', ...) end ", one = "local g = function() return 1 end ";
        foreach (var (name, make, fits, tooMany) in new (string, Func<int, string>, int, int[])[]
        {
            ("many ..", n => concat + Repeat("a = b .. b ", n) + "return 'end'", 30_000, new[] { 40_000, 70_000, 100_000 }),
            ("many f(...)", n => "local n local function f(...) " + Repeat("n = g(...) ", n) + "return 'end' end function g() end return f(1)", 20_000, new[] { 40_000, 70_000 }),
            ("many {...}", n => "local n local function f(...) " + Repeat("n = {...} ", n) + "return 'end' end return f(1)", 20_000, new[] { 40_000, 70_000 }),
            ("a long loop", n => "local a = 1 for i = 1, 2 do " + Repeat("a = i ", n) + "end return 'end'", 60_000, new[] { 140_000 }),
            ("a long loop with ..", n => concat + "for i = 1, 2 do " + Repeat("a = b .. b ", n) + "end return 'end'", 30_000, new[] { 40_000 }),
            ("many arguments", n => one + select + "f(" + Repeat("g(), ", n) + "g() + g()) return 'end'", 240, new[] { 254, 255, 256, 300, 400, 600 }),
            ("many arguments as keys", n => "local g = function() return {} end " + select + "f(" + Repeat("g(), ", n) + "g()[g()]) return 'end'", 240, new[] { 256, 300, 520 }),
            ("many arguments with ..", n => select + "local a = '' f(" + Repeat("a .. a, ", n) + "1) return 'end'", 240, new[] { 254, 255, 256, 300 }),
            ("many results", n => "local function f() return " + Repeat("1, ", n) + "1 end f() return 'end'", 240, new[] { 256, 300 }),
        })
        {
            string look = Look(make(fits));
            Check($"{name}, {fits}: fits", look == "fits", look);
            if (look == "fits") Gives(make(fits), "end", $"{name}, {fits}: runs");
            foreach (int n in tooMany)
            {
                look = Look(make(n));
                Check($"{name}, {n}", look == "refused", look);
                if (look != "refused") continue;
                string said = Error(() => New().RunString(make(n), "test"))?.Message ?? "no error";
                Check($"{name}, {n}: the sandbox says so", said.StartsWith("test:") && said.Contains("too "), said);
            }
        }
        // Everything between: no size may slip through.
        foreach (int n in Enumerable.Range(235, 40))
        {
            string look = Look(one + select + "return f(" + Repeat("g(), ", n) + "g() + g(), 'a' .. n)");
            Check($"{n} arguments", look is "fits" or "refused", look);
        }
        foreach (int n in Enumerable.Range(0, 24).Select(i => 32_000 + i * 50))
        {
            string look = Look(concat + Repeat("a = b .. b ", n));
            Check($"{n} times ..", look is "fits" or "refused", look);
        }
    }

    /// <summary>Compiled code by another door, and the ways to the library's own tables.</summary>
    static void EscapeByCode()
    {
        // The signature of compiled Lua, also behind what an editor or a shell puts at the start of a file.
        foreach (string before in new[] { "", "\ufeff", "\ufeff\ufeff", "#!lua\n", " ", "\n", "--\n" })
        {
            string code = before + "\u001bLua\u0052\0\u0001\u0004\u0008\u0004\u0008\0" + new string('\u0001', 200);
            Check("compiled Lua after " + HpShort(before), Error(() => New().RunString(code, "test")) != null);
            Write("compiled.lua", code);
            Check("a compiled file after " + HpShort(before), Error(() => New().RunString("require('compiled')", "test")) != null);
        }
        Gives("return rawget(string, 'dump'), rawget(_G, 'load'), rawget(_G, 'loadstring'), rawget(_G, 'dofile'), rawget(_G, 'setfenv'), rawget(_G, 'newproxy'), rawget(_G, 'debug')", "nil|nil|nil|nil|nil|nil|nil");
        // What a function was made from, and its registers, are out of reach.
        Gives("return getmetatable(print), getmetatable(function() end), getmetatable(nil), getmetatable(1), getmetatable(true)", "nil|nil|nil|nil|nil", "only strings have a metatable");
        Gives("local names = {} for k, v in pairs(getmetatable('')) do names[#names + 1] = k end return table.concat(names, ' ')", "__index");
        Gives("getmetatable('').__index = function(s, k) return k end return ('x').GetType, ('x').Length", "GetType|Length", "an own metatable gives own values");
        // Without globals, or with others, a function has less and not more.
        Gives("local p = pcall local _ENV = {} return p(function() return io end)", "True|nil");
        Gives("local real = _G _ENV = setmetatable({}, {__index = function(_, k) return real[k] end}) return io, debug, type(require)", "nil|nil|function");
        // Nothing of the script runs when its memory is taken back: that would be outside every limit.
        Gives("ran = 0 for i = 1, 100 do setmetatable({}, {__gc = function() ran = ran + 1 end, __close = function() ran = ran + 1 end}) end collectgarbage() collectgarbage() return ran", "0", "no finalizers");
        // pcall and coroutines do not outlive a limit that was passed (more in TimeLimit).
        Stops("a coroutine that catches its end", "local c c = coroutine.wrap(function() while true do pcall(function() while true do end end) end end) while true do pcall(c) end", "100 ms");
        // These two end at the depth of calls, which is an error like any other.
        Fails("local function again() while true do xpcall(error, again) end end again()", "stack overflow", "an error handler that goes on");
        Fails("local function f(...) return f(1, ...) end f()", "stack overflow", "arguments without end");
    }

    /// <summary>Files that are not the mod's own. The names themselves: Require and SafePaths.</summary>
    static void EscapeByFiles()
    {
        string root = Path.Combine(_mod, "escape files"), mod = Path.Combine(root, "mod"), other = Path.Combine(root, "other");
        foreach (string folder in new[] { mod, Path.Combine(mod, "sub"), other }) Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(root, "mod.lua"), "return 'escaped'");
        File.WriteAllText(Path.Combine(other, "x.lua"), "return 'escaped'");
        File.WriteAllText(Path.Combine(mod, "own.lua"), "return 'own'");
        File.WriteAllText(Path.Combine(mod, "own.txt"), "return 'text'");
        using var lua = new LuaSandbox(mod, new LuaLimits());
        string Run(string code) { try { return Show(lua.RunString(code, "test")); } catch (LuaScriptException e) { return "error: " + e.Message; } }
        Is("a file of the mod", Run("return require('own')"), "own");
        foreach (string name in new[] { "../other/x", "sub/../../other/x", "..other/x", "....//other/x", "sub/..\\\\..\\\\..\\\\other\\\\x", "\\0../other/x", "../other/x\\0", "own\\0/../../other/x", "own.txt\\0", "%2e%2e/other/x",
            "\\xc0\\xae\\xc0\\xae/other/x", "．．/other/x", "..∕other∕x", "~" + "/x", "$" + "HOME/x", "file:///x", "http://localhost/x", "\\\\\\\\?\\\\C:\\\\x", "\\\\\\\\localhost\\\\c$\\\\x", other.Replace('\\', '/') + "/x" })
        {
            string got = Run($"return require('{name}')");
            Check("require " + name, got.StartsWith("error: ") && !got.Contains("escaped"), got);
        }
        foreach (string name in new[] { "../other/x.lua", "own.lua\0", "sub/../../other/x.lua", Path.Combine(other, "x.lua") })
            Check("RunFile " + HpShort(name), Error(() => lua.RunFile(name)) != null);
        // The error of a file elsewhere must not tell whether it is there.
        Is("a file that is there and one that is not", Run("return require('../other/x')").Replace("other/x", ""), Run("return require('../other/none')").Replace("other/none", ""));

        string link = Path.Combine(mod, "linked.lua");
        try { File.CreateSymbolicLink(link, Path.Combine(other, "x.lua")); }
        catch (IOException) { Console.WriteLine("no file links here: the check of a linked script did not run"); return; }
        string answer = Run("return require('linked')");
        Check("a link to a file", answer.Contains("goes through a link"), answer);
        File.Delete(link);
        File.CreateSymbolicLink(link, "own.lua");
        answer = Run("return require('linked')");
        Check("a link inside the mod too", answer.Contains("goes through a link"), answer);
    }

    /// <summary>The way through the game with the real GameWorld: level changes, values the engine acts on later, and its functions for files and settings.</summary>
    static void EscapeByGame()
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        string maps = Path.Combine(_mod, "escape game", "Maps");
        Directory.CreateDirectory(maps);
        foreach (string file in new[] { "Here.unr", "There.unr", "save0.usa", "x.exe" }) File.WriteAllText(Path.Combine(maps, file), "");
        File.WriteAllText(Path.Combine(_mod, "escape game", "Outside.unr"), "");
        var natives = Natives();
        typeof(UELevelRuntime).GetField("_brushMapPath", hidden).SetValue(natives.MainRuntime, Path.Combine(maps, "Here.unr"));
        var before = (UEModGuard.MayRunConsole, UEModGuard.MayTravel, UEModGuard.Refused, UEModGuard.Switched, UEModGuard.Uncharged, CollisionHashReplica.MaxLinks);
        try
        {
            var script = new Script("Escape");
            var world = new GameWorld(script.Interp, natives.MainRuntime, _ => { });
            foreach (string url in new[] { "There", "there.unr", "HERE.UNR" }) Check("travel to " + url, UEModGuard.MayTravel(url));
            foreach (string url in new[] { null, "", ".", "..", "Outside", "../Outside", "..\\Outside.unr", Path.Combine(_mod, "escape game", "Outside.unr"), "save0", "save0.usa", "x.exe", "There?game=x.y", "There#a", "There.unr?load",
                "There\0", "There\nexit", "There.unr.unr", "127.0.0.1", "127.0.0.1/There", "unreal://127.0.0.1/There", "http://a.test/There.unr", "file:///x", "*", "Ther?", "?restart", "There " })
                Check("no travel to " + HpShort(url ?? "null"), !UEModGuard.MayTravel(url));

            // Texts that the engine loads, runs or names a file after when the mod is done.
            string[] acted = { "NextURL", "LevelEnterText", "DelayedCommand", "bDelayedCommand", "bQueuedToSaveGame" };
            UStrProperty next = null;
            foreach (string name in acted.Append("Title"))
                next = new UStrProperty { Name = new UName(name), ArrayDim = 1, PropertyFlags = new(0, new ulong[Enum.GetValues<PropertyFlag>().Max(f => Convert.ToInt32(f)) + 1]), DeserializationState = UObject.ObjectState.Deserialized, NextField = next };
            ChildrenProperty.SetValue(script.Class, next);
            world.Set(script.Self, "Title", "x");
            Is("(a text can be written)", script.Self.GetProp("Title")?.ToString(), "x");
            foreach (string name in acted.SelectMany(name => new[] { name, name.ToUpperInvariant() }))
                Check("cannot be written: " + name, Throws<CommandException>(() => world.Set(script.Self, name, "SAVEGAME 1")) && script.Self.GetProp(name) == null);

            // Refused as natives, and also if a class of a mod has a script function of that name.
            foreach (string name in new[] { "ConsoleCommand", "SaveConfig", "StaticSaveConfig", "ResetConfig", "UpdateURL", "SaveGameSaveInfo", "LoadGameSaveInfo", "SaveObjectAsFile", "LoadObjectAsFile", "CreateTextureFromBMP",
                "CreateTextureFromScreenShot", "CopyToClipboard", "PasteFromClipboard", "GetCacheEntry", "MoveCacheEntry" })
                foreach (int flags in new[] { 0, Script.Native })
                {
                    var own = new Script("Escape" + name + flags);
                    own.Usual(name, flags);
                    string said = "it ran";
                    try { world.Call(own.Self, name, new object[] { 1.0, 2.0 }); } catch (CommandException e) { said = e.Message; }
                    Check($"cannot be called: {name}, {(flags == 0 ? "script" : "native")}", said.EndsWith("cannot be called from Lua") && own.Take() == "", said);
                }
        }
        finally { (UEModGuard.MayRunConsole, UEModGuard.MayTravel, UEModGuard.Refused, UEModGuard.Switched, UEModGuard.Uncharged, CollisionHashReplica.MaxLinks) = before; }
    }
}
