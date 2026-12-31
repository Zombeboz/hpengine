// The Lua sandbox (HPEngine.Lua/LuaSandbox.cs): what scripts can reach, the limits, require, and values passed both ways.
// Mods come from strangers, so most cases here are attacks. Exit code: 0 if all checks passed, 1 with a FAIL line each.
using System.Diagnostics;
using HPEngine.Lua;
using global::Lua;

static partial class Program
{
    const int StopMs = 5000;   // room for slow machines; without the limits these take far longer
    static int _fail, _pass;
    static string _mod;

    static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "serve") return TestServer.Serve(args[1]);
        MemoryGuard.Clock = () => _now;
        _mod = Path.Combine(Path.GetTempPath(), "LuaTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_mod);
        HP1.UEScript.UEModGuard.MayRunConsole = CallPolicy.MayScriptsRunConsole;   // as with a mod host: the stricter rules hold
        // HPENGINE_LUATESTS_NO_NETWORK=1: the cases that make web requests (hp.http) or start TestServer are not run, and named. A mod's request in
        // HostLogLimit is refused before any connection, but it is one all the same.
        var network = new Action[] { HostLogLimit, NetworkReplies, NetworkRefusals, NetworkApproval, NetworkTypedLines, NetworkDialogs, NetworkRedirects, NetworkLimits, NetworkCertificates };
        bool offline = Environment.GetEnvironmentVariable("HPENGINE_LUATESTS_NO_NETWORK") == "1";
        int skipped = 0;
        try
        {
            foreach (var test in new Action[] { Whitelist, NoDotNetObjects, Isolation, Require, Errors, TimeLimit, MemoryLimit,
                StringLimit, SlowCalls, DeepRecursion, HostileSource, CodeFits, EscapeByCode, EscapeByFiles, EscapeByGame, GreedyAndModest,
                HostEvents, HostTimers, HostKeepsRunning, HostLogLimit, HostSlowMods, HostTravel, HostReload, HostConsole,
                NestedLimits, HostCaps,
                ActorProperties, ActorMethods, ActorSearch, ActorEvents, ActorAttacks,
                DriverConsole,
                WithoutMods, SavesWithoutMods, NothingAllocatedWithoutMods, CallLists, ConsoleLists, ConsoleCommandOfMods, GuardScope, GuardedEngine, SafePaths,
                SaveNames, GameFileNames, Clipboard, ConsoleLinesWithMods, KeyBindingsWithMods, StoredLevels,
                SeamCalls,
                HookValues, HookErrors, HookOriginal, HookTextBoxes,
                Manifests, HostRequires, HostLiveReload, Overlay,
                SavedValues, SavedRefusals, SavedDamage, SavedFiles,
                NetworkReplies, NetworkRefusals, NetworkApproval, NetworkTypedLines, NetworkDialogs, NetworkRedirects, NetworkLimits, NetworkCertificates, Json, Docs })
            {
                if (offline && Array.IndexOf(network, test) >= 0) { skipped++; Console.WriteLine($"  not run (network): {test.Method.Name}"); continue; }
                try { test(); }
                catch (Exception e) { Check(test.Method.Name, false, e.ToString()); }
            }
        }
        finally { Directory.Delete(_mod, true); }
        string without = skipped > 0 ? $", {skipped} network cases NOT RUN" : "";
        Console.WriteLine(_fail == 0 ? $"LuaTests PASS ({_pass}{without}{(System.Runtime.GCSettings.IsServerGC ? ", server GC" : "")})" : $"LuaTests FAIL ({_fail} of {_pass + _fail}{without})");
        return _fail == 0 ? 0 : 1;
    }

    static void Check(string name, bool ok, string detail = "")
    {
        if (ok) { _pass++; return; }
        _fail++;
        Console.WriteLine($"FAIL {name}{(detail.Length > 0 ? ": " + detail : "")}");
    }

    /// <summary>The time limits of scripts then count only what Pass adds. No endless loop inside: nothing would stop it.</summary>
    sealed class StoppedClock : IDisposable
    {
        public StoppedClock() => MemoryGuard.TestTime = Stopwatch.GetTimestamp();
        public void Dispose() => MemoryGuard.TestTime = -1;
    }

    static void Pass(int ms) => MemoryGuard.TestTime += ms * Stopwatch.Frequency / 1000;

    static LuaSandbox New(LuaLimits limits = null) => new(_mod, limits ?? new LuaLimits());
    static void Write(string name, string text)
    {
        string path = Path.Combine(_mod, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
    }

    static string Show(object[] values) => string.Join("|", values.Select(v => v == null ? "nil" : Convert.ToString(v,
        System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>The script's results, joined with |.</summary>
    static void Gives(string code, string expected, string name = null)
    {
        using var lua = New();
        string got;
        try { got = Show(lua.RunString(code, "test")); } catch (LuaScriptException e) { got = "error: " + e.Message; }
        Check(name ?? code, got == expected, $"expected {expected}, got {got}");
    }

    static LuaScriptException Error(Action run)
    {
        try { run(); } catch (LuaScriptException e) { return e; }
        return null;
    }

    static void Fails(string code, string part, string name = null)
    {
        using var lua = New();
        var e = Error(() => lua.RunString(code, "test"));
        Check(name ?? code, e != null && e.Message.Contains(part), e == null ? "no error" : e.Message);
    }

    /// <summary>The script must be ended by a limit: quickly, without using much memory, and leaving the sandbox usable.</summary>
    static void Stops(string name, string code, string part, LuaLimits limits = null, long maxMb = 700)
    {
        using var lua = New(limits);
        long before = GC.GetAllocatedBytesForCurrentThread();
        string message = "no error";
        // `escaped` is set by code after the violation: reaching it means the script survived.
        lua.SetGlobal("escaped", new Func<object[], object[]>(_ => { message = "the script went on"; return null; }));
        var e = Error(() => lua.RunString(code + "\nescaped()", "test"));
        long mb = (GC.GetAllocatedBytesForCurrentThread() - before) >> 20;
        if (e != null && message == "no error") message = e.Message;
        bool usable = Show(lua.RunString("return 1+1", "test")) == "2";
        Check(name, message.StartsWith("stopped: ") && message.Contains(part) && mb < maxMb && usable, $"{message}, {mb} MB, usable after: {usable}");
    }

    static bool Throws<T>(Action run) where T : Exception
    {
        try { run(); } catch (T) { return true; }
        return false;
    }

    static void Whitelist()
    {
        foreach (string gone in new[] { "io", "debug", "package", "module", "bit32", "load", "loadstring", "loadfile", "dofile", "os.execute", "os.remove",
            "os.rename", "os.getenv",
            "os.exit", "os.tmpname", "os.setlocale", "string.dump" })
            Gives($"return {gone}", "nil");
        Gives("return type(os.time()), type(os.clock()), type(os.date()), os.date('!%Y-%m-%d', 0)", "number|number|string|1970-01-01");
        // The complete list, so an update of the library cannot add a function unnoticed.
        Gives(@"local names = {}
            for k, v in pairs(_G) do
                if type(v) == 'table' and v ~= _G then for k2 in pairs(v) do names[#names+1] = k .. '.' .. k2 end else names[#names+1] = k end
            end
            table.sort(names) return table.concat(names, ' ')",
            "_G _VERSION assert collectgarbage coroutine.create coroutine.resume coroutine.running coroutine.status coroutine.wrap coroutine.yield error getmetatable ipairs "
            + "math.abs math.acos math.asin math.atan math.atan2 math.ceil math.cos math.cosh math.deg math.exp math.floor math.fmod math.frexp math.huge math.ldexp math.log "
            + "math.max math.min math.modf math.pi math.pow math.rad math.random math.randomseed math.sin math.sinh math.sqrt math.tan math.tanh next os.clock os.date os.time "
            + "pairs pcall print rawequal rawget rawlen rawset require select setmetatable string.byte string.char string.find string.format string.gmatch string.gsub string.len "
            + "string.lower string.match string.rep string.reverse string.sub string.upper table.concat table.insert table.pack table.remove table.sort table.unpack "
            + "tonumber tostring type xpcall", "complete list of globals");
        Gives("return getmetatable('').__index == string, next(getmetatable(''), '__index')", "True|nil", "string metatable");
    }

    static void NoDotNetObjects()
    {
        using var lua = New();
        foreach (object bad in new object[] { new object(), typeof(File), new Uri("http://x"), DateTime.Now, new[] { 1 }, new Action(() => { }) })
            Check($"refused: {bad.GetType().Name}", Throws<ArgumentException>(() => lua.SetGlobal("x", bad)));
        lua.SetGlobal("bad", new Func<object[], object[]>(_ => new object[] { typeof(File) }));
        Check("refused as a result", Show(lua.RunString("local ok, e = pcall(bad) return ok, type(e)", "test")) == "False|string");
        // Reachable values of every kind: none is a userdata (the only way a .NET object could appear).
        Gives(@"local seen, found = {}, 0
            local function walk(v)
                if type(v) == 'userdata' then found = found + 1 end
                if type(v) ~= 'table' or seen[v] then return end
                seen[v] = true walk(getmetatable(v)) for k, x in pairs(v) do walk(k) walk(x) end
            end
            math.random() walk(_G) walk(getmetatable('')) return found", "0", "no userdata");
        Fails("string.format('%d', {})", "number expected");
    }

    static void Isolation()
    {
        using var a = New();
        using var b = New();
        a.RunString("x = 1 string.len = nil getmetatable('').__index = nil math.pi = 3 pairs = nil", "test");
        Check("sandboxes share nothing", Show(b.RunString("return x, ('ab'):len(), math.pi > 3.1, pairs ~= nil", "test")) == "nil|2|True|True");
    }

    static void Require()
    {
        Write("a.lua", "loads = (loads or 0) + 1 return { name = 'a' }");
        Write("lib/my file é.lua", "return ...");
        Write("bom.lua", "\ufeffreturn 5");
        Write("nothing.lua", "touched = true");
        Write("loop1.lua", "return require('loop2')");
        Write("loop2.lua", "return require('loop1')");
        Write("bad.lua", "local x = 1\nlocal y = = 2");
        Write("fails.lua", "\n\nerror('boom')");
        Write("binary.lua", "\u001bLua");
        Write("main.lua", "return require('a').name");
        string outside = Path.GetDirectoryName(_mod);
        File.WriteAllText(Path.Combine(outside, "LuaTests-outside.lua"), "return 'escaped'");
        try
        {
            using var lua = New();
            Check("RunFile", Show(lua.RunFile("main.lua")) == "a");
            Gives("return require('a').name, require('a') == require('a'), loads", "a|True|1");
            Gives("return require('lib/my file é'), require('lib.my file é')", "lib/my file é|lib/my file é");
            Gives("return require('bom'), require('nothing'), touched", "5|True|True");
            foreach (string bad in new[] { "../x", "../LuaTests-outside", "..\\\\LuaTests-outside", "..", "a/../../LuaTests-outside", "C:/x", "C:x", "/x",
                "\\\\\\\\server\\\\share\\\\x", "//server/share/x", "",
                ".", "a.lua:stream", "nul", "a\\0", "lib//a", _mod.Replace('\\', '/') + "/a" })
                Check($"require {bad}", Error(() => New().RunString($"require('{bad}')", "test")) != null);
            foreach (string bad in new[] { "../LuaTests-outside.lua", Path.Combine(outside, "LuaTests-outside.lua"), "missing.lua", "main.lua:x" })
                Check($"RunFile {bad}", Error(() => lua.RunFile(bad)) != null);
            Fails("require('missing')", "missing");
            Fails("require('loop1')", "loop");
            Fails("require('bad')", "bad.lua:2:");
            Fails("require('fails')", "fails.lua:3: boom");
            Fails("require('binary')", "binary.lua");
            Fails("require({})", "bad argument #1 to 'require'");
            Gives("package = { loaded = {} } return pcall(require, 'missing')", "False|module 'missing' not found: no file 'missing.lua' in this mod");

            // A link inside the mod folder must not lead out of it.
            Check("a link to a folder", LinkFolder(Path.Combine(_mod, "link"), outside));
            string answer = Error(() => lua.RunString("require('link/LuaTests-outside')", "test"))?.Message ?? "it loaded";
            Check("require through a link", answer.Contains("goes through a link"), answer);
            Directory.Delete(Path.Combine(_mod, "link"));
        }
        finally { File.Delete(Path.Combine(outside, "LuaTests-outside.lua")); }
    }

    static void Errors()
    {
        using var lua = New();
        Write("syntax.lua", "local x = 1\n\nif x then");
        var e = Error(() => lua.RunFile("syntax.lua"));
        Check("syntax error has file and line", e != null && e.Message.StartsWith("syntax.lua:3:"), e?.Message ?? "none");
        Write("run.lua", "local function inner()\n  local t = nil\n  t.x = 1\nend\nfunction outer() inner() end\nouter()");
        e = Error(() => lua.RunFile("run.lua"));
        Check("error has file and line", e != null && e.Message.StartsWith("run.lua:3: attempt to index a nil value"), e?.Message ?? "none");
        Check("trace", e != null && e.Trace.StartsWith(e.Message) && e.Trace.Contains("run.lua:6"), e?.Trace ?? "none");
        Fails("error('boom')", "test:1: boom");
        Fails("error({})", "table");
        Fails("error()", "nil");
        Gives("return pcall(error, 'x', 0)", "False|x");
        Gives("return pcall(error, {1})".Replace("{1}", "7"), "False|7");
        Gives("return xpcall(function() error('x', 0) end, function(m) return m .. '!' end)", "False|x!");
        Fails("local a = 'x' local b return a .. b", "attempt to concatenate");
        Fails("coroutine.yield(1)", "outside a coroutine");
        Fails("return coroutine.create(function() end)", "coroutine");
        // Errors inside the library's own C# must not show .NET names or stack traces.
        foreach (string code in new[] { "table.unpack({}, 1, 2^31-2)", "table.unpack({}, -2^31, 2^31-1)", "os.date('%c', 1e300)",
            "os.time({year=1e9, month=1, day=1})", "os.date('%Ez')",
            "('x'):rep(-1/0)", "('x'):rep(0/0)", "math.random(0)", "math.random(2, 1)", "table.insert({}, 5, 5, 5)", "table.concat({{}})",
                "setmetatable(1, {})" })
        {
            var x = Error(() => lua.RunString(code, "test"));
            Check(code, x != null && !x.Message.Contains("System.") && !x.Message.Contains("   at ") && !x.Message.StartsWith("stopped"),
                x?.Message ?? "no error");
        }
    }

    static void TimeLimit()
    {
        const string Spin = "while true do end";
        foreach (var (name, code) in new[]
        {
            ("loop", Spin), ("goto loop", "::a:: goto a"), ("for loop", "for i = 1, math.huge do end"), ("iterator", "for x in function() return 1 end do end"),
            ("pcall", $"pcall(function() {Spin} end)"), ("pcall loop", $"while true do pcall(function() {Spin} end) end"), ("pcall nested",
            $"pcall(pcall, pcall, function() {Spin} end)"),
            ("xpcall", $"xpcall(function() {Spin} end, function() {Spin} end)"), ("xpcall handler", $"xpcall(error, function() {Spin} end)"),
            ("coroutine", $"coroutine.resume(coroutine.create(function() {Spin} end))"), ("coroutine wrap",
            $"pcall(coroutine.wrap(function() pcall(function() {Spin} end) end))"),
            ("coroutine after yield", $"local c = coroutine.create(function() coroutine.yield() {Spin} end) coroutine.resume(c) coroutine.resume(c)"),
            ("short coroutines", "while true do local c = coroutine.create(function() coroutine.yield() end) coroutine.resume(c) coroutine.resume(c) end"),
            ("yield loop", "local c = coroutine.create(function() while true do coroutine.yield() end end) while true do coroutine.resume(c) end"),
            ("metamethod", $"local t = setmetatable({{}}, {{__index = function() {Spin} end}}) pcall(function() return t.x end)"),
            ("tostring", $"pcall(tostring, setmetatable({{}}, {{__tostring = function() {Spin} end}}))"),
            ("sort", $"pcall(table.sort, {{1, 2, 3}}, function() {Spin} end)"), ("gsub", $"pcall(string.gsub, 'a', 'a', function() {Spin} end)"),
            ("format", $"pcall(string.format, '%s', setmetatable({{}}, {{__tostring = function() {Spin} end}}))"),
            ("pcall recursion", "local function f() pcall(f) pcall(f) end f()"), ("xpcall recursion", "local function g() xpcall(g, g) error(1) end pcall(g)"),
        })
            Stops(name, code, "100 ms");
        Stops("short limit", Spin, "20 ms", new LuaLimits(CallbackMs: 20));

        Write("spin.lua", Spin);
        using var lua = New();
        Check("RunFile", Error(() => lua.RunFile("spin.lua"))?.Message.StartsWith("stopped") == true);
        var fn = (LuaFn)lua.RunString("return function() while true do end end", "test")[0];
        Check("Call", Error(() => lua.Call(fn))?.Message.StartsWith("stopped") == true);
        Check("the trace shows where", Error(() => lua.RunString("\n\nwhile true do end", "test"))?.Trace.Contains("test:3") == true);
        using var several = New(new LuaLimits(CallbackMs: 400));
        LuaScriptException late = null;
        for (int i = 0; i < 30; i++) late ??= Error(() => several.RunString("local t = os.clock() while os.clock() - t < 0.02 do end", "test"));
        Check("the limit is per callback", late == null, late?.Message ?? "");
    }

    static void MemoryLimit()
    {
        var slow = new LuaLimits(CallbackMs: 5000);
        Stops("growing table", "local t = {} while true do t[#t+1] = {1, 2, 3} end", "", slow);
        Stops("growing table, pcall", "local t, n = {}, 0 while true do pcall(function() while true do n = n + 1 t[n] = ('x'):rep(1000) .. n end end) end", "256 MB", slow);
        Stops("growing table, small limit", "local t, n = {}, 0 while true do n = n + 1 t[n] = {} end", "16 MB", new LuaLimits(5000, 16 << 20));
        var brief = new LuaLimits(CallbackMs: 1000);
        Stops("doubling tables", "local t = {} for i = 1, 64 do t[i] = {} end while true do for i = 1, 64 do local x = t[i] for j = 1, 1000 do x[#x+1] = 1 end end end", "", brief);
        Stops("big varargs", "local function g(...) return {...} end local function f(n, ...) local k = {} for i = 1, n do k[i] = g(...) end return f(n, 1, 1, 1, 1, 1, 1, 1, 1, ...) end f(500, table.unpack({}, 1, 50000))",
            "", brief);
        Stops("many string.upper", "local s, t = ('x'):rep(2^22), {} while true do t[#t+1] = s:upper() end", "256 MB", slow);
        Stops("many substrings", "local s, t = ('x'):rep(2^22), {} for i = 1, 1e9 do t[#t+1] = s:sub(2) end", "256 MB", slow);
    }

    static void StringLimit()
    {
        const string Big = "local s = ('x'):rep(2^24) ";
        foreach (var (name, code) in new[]
        {
            ("rep", "string.rep('x', 2^30)"), ("rep pcall", "pcall(string.rep, 'x', 2^30)"), ("rep separator", "('x'):rep(3, ('y'):rep(2^23))"), ("rep 2^31",
            "('x'):rep(2^31 - 1)"),
            ("doubling", "local s = 'x' while true do s = s .. s end"), ("doubling pcall", "local s = 'x' while true do pcall(function() s = s .. s end) end"),
            ("wide concat", Big + "local a = " + string.Join("..", Enumerable.Repeat("s", 150))), ("concat in coroutine",
            Big + "pcall(coroutine.wrap(function() return s .. s end))"),
            ("table.concat", Big + "table.concat({s, s})"), ("table.concat separator", Big + "table.concat({1, 2, 3}, s)"),
            ("format %s", Big + "string.format('%s%s', s, s)"), ("format literal", Big + "string.format(s .. '%s', 'xx')".Replace("s ..", "s:sub(3) ..")),
            ("format %q", "local s = ('\\n'):rep(2^23) string.format('%q', s)"),
            ("format __tostring", Big + "local t = setmetatable({}, {__tostring = function() return s end}) string.format('%s%s', t, t)"),
            ("gsub", "('a'):rep(2^13):gsub('a', ('b'):rep(2^13))"), ("gsub captures", "local s = ('a'):rep(2^12) s:gsub('.*', ('%0'):rep(2^13))"),
            ("gsub function", "local b, a = ('b'):rep(2^20), ('a'):rep(100) a:gsub('a', function() return b end)"), ("gsub table",
            "local b, a = ('b'):rep(2^20), ('a'):rep(100) a:gsub('a', {a = b})"),
        })
            Stops("string " + name, code, "16 MB", new LuaLimits(CallbackMs: 5000));
        Gives("return #('x'):rep(2^24), #(('x'):rep(2^23) .. ('y'):rep(2^23))", "16777216|16777216", "exactly the limit is allowed");
        using var lua = New(new LuaLimits(MaxString: 1000));
        Check("host string", Throws<CommandException>(() => lua.SetGlobal("s", new string('x', 1001))));
    }

    static void SlowCalls()
    {
        foreach (var (name, code) in new[]
        {
            ("pattern backtracking", "local s = ('a'):rep(28) s:find(('a?'):rep(28) .. s)"), ("pattern .-", "('a'):rep(3000):find('.-.-.-.-b')"),
            ("pattern match", "('a'):rep(3000):match('.*.*.*.*b')"),
            ("pattern gmatch", "for x in ('a'):rep(3000):gmatch('.-.-.-.-b') do end"), ("pattern gsub", "('a'):rep(3000):gsub('.-.-.-.-b', '')"),
            ("pattern pcall", "pcall(string.find, ('a'):rep(3000), '.-.-.-.-b')"),
            ("pattern balance", "('('):rep(2^20):find('%b()')"), ("plain find",
            "local a = ('a'):rep(2^21) local s = a .. a .. a s:find(a .. 'b' .. a, 1, true)"),
            ("plain find without magic", "local a = ('a'):rep(2^21) local s = a .. a .. a s:find(a .. 'b' .. a)"), ("rep of nothing",
            "(''):rep(2^31 - 1) while true do end"),
            ("rep of nothing loop", "while true do (''):rep(2^31 - 1) end"), ("sort",
            "local t = {} for i = 1, 200000 do t[i] = (i * 7919) % 1000003 end while true do table.sort(t) end"),
            ("table.insert at front", "local t = {} for i = 1, 300000 do t[i] = i end while true do table.insert(t, 1, 0) end"), ("table.concat range",
            "pcall(table.concat, setmetatable({}, {__index = function() return '' end}), '', 1, 2^53) while true do end"),
            ("table.concat empty", "local t = {} for i = 1, 200000 do t[i] = '' end while true do table.concat(t) end"),
            ("coerce big number", "local s = ('1'):rep(2^24) while true do local x = s + 1 end"), ("tonumber",
            "local s = ('1'):rep(2^24) while true do tonumber(s) end"),
            ("hash big string", "local s, t = ('x'):rep(2^24), {} while true do t[s] = 1 end"), ("compare big strings",
            "local a, b = ('x'):rep(2^23) .. 'a', ('x'):rep(2^23) .. 'b' while true do local x = a < b end"),
            ("big string in coroutine", "local s = '1' local c = coroutine.wrap(function() while true do local x = s + 1 coroutine.yield() end end) c() s = ('1'):rep(2^24) while true do c() end"),
            ("reverse", "local s = ('x'):rep(2^23) while true do s:reverse() end"), ("collectgarbage", "while true do collectgarbage() end"),
            ("next over holes", "local t = {} for i = 1, 200000 do t['k' .. i] = 1 end for i = 1, 200000 do t['k' .. i] = nil end while true do next(t) end"),
        })
            Stops("slow " + name, code, "");
        Fails("os.date(('%c'):rep(1000))", "too long");
    }

    static void DeepRecursion()
    {
        // Each of these would end the whole process if it overflowed the C# stack. Run on a 1 MB stack: the game's threads have at least that.
        var cases = new[]
        {
            "local function f() return 1 + f() end f()", "local function f() return pcall(f) end f()", "local function f() string.gsub('a', 'a', f) end f()",
                "local function f() table.sort({1, 2, 3}, f) end f()",
            "local t = setmetatable({}, {__index = function(t, k) return t[k] end}) return t.x",
                "local t = setmetatable({}, {__add = function(a, b) return a + b end}) return t + t",
            "local t = setmetatable({}, {__concat = function(a, b) return a .. b end}) return t .. t",
                "local t = setmetatable({}, {}) getmetatable(t).__tostring = function() return tostring(t) end tostring(t)",
            "local t = setmetatable({}, {}) getmetatable(t).__tostring = function() return string.format('%s', t) end tostring(t)",
                "local t = {} setmetatable(t, {__index = t}) return t.x",
            "local t = {} setmetatable(t, {__newindex = t}) t.x = 1", "local t t = setmetatable({}, {__concat = function(a, b) return 'x' .. t .. 'y' end}) return 'a' .. t .. 'b'",
            "local t = setmetatable({}, {__newindex = function(t, k, v) t[k] = v end}) t.x = 1", "local t = setmetatable({}, {__len = function(t) return #t end}) return #t",
            "local t = setmetatable({}, {__unm = function(t) return -t end}) return -t", "local t = setmetatable({}, {__call = function(t) return 1 + t() end}) return t()",
            "local m = {} m.__le = function(a, b) return a <= b end return setmetatable({}, m) <= setmetatable({}, m)", "local function f() for x in f do end end f()",
            "local t = setmetatable({}, {}) getmetatable(t).__pairs = function() return pairs(t) end pairs(t)", "local t = {} setmetatable(t, {__call = t}) t()",
                "local m = {} m.__eq = function(a, b) return a == b end return setmetatable({}, m) == setmetatable({}, m)",
            "local m = {} m.__lt = function(a, b) return a < b end table.sort({setmetatable({}, m), setmetatable({}, m)})",
            "local function f() return coroutine.resume(coroutine.create(f)) end f()", "local function f() return coroutine.wrap(f)() end f()",
                "local function f(...) return f(1, ...) end f()",
            "local function f(d) if d > 0 then return 1 + f(d - 1) end string.gsub('a', 'a', function() f(48) end) return 1 end while true do pcall(f, 1) end",
            "local function f() return again(f) end f()", "local function f() return pcall(again, f) end f()",
                "local function f() return coroutine.wrap(function() return again(f) end)() end f()",
            "('a'):rep(1000000):find(('a?'):rep(1000000))", "('a'):rep(1000000):find(('(a)'):rep(1000))", "('a'):rep(1000000):find(('a-'):rep(100000) .. 'b')",
            "local c c = coroutine.create(function() return coroutine.resume(c) end) coroutine.resume(c)",
        };
        int done = 0;
        var failed = new List<string>();   // took too long, or the state was unusable after it
        void Run()
        {
            foreach (string code in cases)
            {
                using var lua = New();
                lua.SetGlobal("again", new Func<object[], object[]>(a => lua.Call((LuaFn)a[0])));
                var time = Stopwatch.StartNew();
                Error(() => lua.RunString(code, "test"));
                long ms = time.ElapsedMilliseconds;
                if (ms >= StopMs || Show(lua.RunString("return 1", "test")) != "1") failed.Add($"{code}: {ms} ms");
                done++;
            }
        }
        // A large stack must not allow deeper nesting: ending 2600 nested calls took 14 seconds.
        foreach (int mb in new[] { 1, 64 })
        {
            var thread = new Thread(Run, mb << 20);
            thread.Start();
            thread.Join();
        }
        Check("recursion", done == cases.Length * 2 && failed.Count == 0, $"{done} ran; {string.Join("\n", failed)}");
        Gives("local function f(n) if n == 0 then return 0 end return 1 + f(n - 1) end return f(4000), pcall(f, 6000)",
            "4000|False|test:1: stack overflow");
        Gives("local function g(n) if n == 0 then return 0 end local _, x = pcall(g, n - 1) return x + 1 end return g(90)", "90", "90 nested pcalls");
    }

    static void HostileSource()
    {
        string R(string s, int n) => string.Concat(Enumerable.Repeat(s, n));
        foreach (var (name, code) in new[]
        {
            ("parentheses", "return " + R("(", 100000) + "1" + R(")", 100000)), ("braces", "return " + R("{", 100000)), ("unary", "return " + R("- ",
            100000) + "1"), ("blocks", R("do ", 100000)),
            ("functions", R("return function() ", 50000)), ("elseif", "if x then " + R("elseif x then ", 60000) + "end"), ("and", "return x" + R(" and x",
            150000)), ("labels", string.Concat(Enumerable.Range(0, 50000).Select(i => $"::a{i}:: goto a{i} "))),
            ("huge", "x = '" + new string('x', 5 << 20) + "'"),
        })
        {
            using var lua = New();
            var time = Stopwatch.StartNew();
            var e = Error(() => lua.RunString(code, "test"));
            Check("source " + name, e != null && time.ElapsedMilliseconds < StopMs, $"{e?.Message} {time.ElapsedMilliseconds} ms");
            Write("hostile.lua", code);
            Check("file " + name, Error(() => lua.RunFile("hostile.lua")) != null);
        }
        Gives("return #'" + new string('x', 70000) + "' .. 'a'", "70000a", "long literal");
        Fails("\u001bLua", "test");
    }

    // ---- scripts that could end the process: each runs in a child process ----

    /// <summary>Only memory is tested with these: a small heap growth, and plenty of time.</summary>
    static readonly LuaLimits SmallHeap = new(CallbackMs: 5000, HeapGrowth: 300L << 20);
    static long _now = 1_000_000;
    /// <summary>Moves the memory guard's clock on, so that it may force a collection again.</summary>
    static void Later() => _now += 31_000;
    const string Closed = "stopped: the game is using too much memory";

    static void GreedyAndModest()
    {
        // Every callback of the greedy one stays under its own limit but keeps 16 MB. The modest one makes as much garbage and keeps nothing.
        Later();
        long before = GC.GetTotalMemory(true);
        using LuaSandbox modest = New(SmallHeap), greedy = New(SmallHeap);
        var small = (LuaFn)modest.RunString("return function() last = ('x'):rep(2^22) return 1 end", "test")[0];
        var big = (LuaFn)greedy.RunString("keep = {} return function() keep[#keep+1] = #keep .. ('x'):rep(2^23) end", "test")[0];
        LuaScriptException e = null, other = null;
        for (int i = 0; i < 100 && e == null; i++) { e = Error(() => greedy.Call(big)); other ??= Error(() => modest.Call(small)); }
        Check("greedy sandbox closed", e?.Message == Closed && Error(() => greedy.RunString("return 1", "test"))?.Message == Closed && Error(() => greedy.SetGlobal("x", 1))?.Message == Closed
            && Error(() => greedy.RunFile("main.lua"))?.Message == Closed, e?.Message ?? "no error");
        long live = (GC.GetTotalMemory(true) - before) >> 20;
        Check("its memory is released", live < 50, $"{live} MB live");
        for (int i = 0; i < 300; i++) { Later(); other ??= Error(() => modest.Call(small)); }
        Check("modest sandbox goes on", other == null, other?.Message ?? "");
        GC.KeepAlive(big);
        GC.KeepAlive(e);

        // Closed while it is running, when a callback of another one inside it ends: it stops at its next step.
        using LuaSandbox running = New(SmallHeap), inside = New(SmallHeap);
        var little = (LuaFn)inside.RunString("return function() return 1 end", "test")[0];
        bool wentOn = false;
        running.SetGlobal("trigger", new Func<object[], object[]>(_ => { other ??= Error(() => inside.Call(little)); return null; }));
        running.SetGlobal("last", new Func<object[], object[]>(_ => { wentOn = true; return null; }));
        e = Error(() => running.RunString("keep = {} function step() for i = 1, 14 do keep[#keep+1] = #keep .. ('x'):rep(2^22) end end step()", "test"));
        var step = (LuaFn)running.RunString("return step", "test")[0];
        for (int i = 0; i < 3; i++) e ??= Error(() => running.Call(step));
        for (int i = 0; i < 30 && e == null; i++) { wentOn = false; e = Error(() => running.RunString("step() pcall(trigger) last()", "test")); }
        Check("closed while running", e?.Message == Closed && other == null && !wentOn, $"{e?.Message} {other?.Message}");
    }

    /// <summary>Sandboxes that call each other through the host, within one outermost callback.</summary>
    static void NestedLimits()
    {
        using var a = New();
        using var b = New();
        var errors = new List<string>();   // "A: message" for every call that failed
        LuaFn Fn(LuaSandbox lua, string code) => (LuaFn)lua.RunString("return " + code, "test")[0];
        void Run(LuaSandbox lua, LuaFn fn, params object[] args)
        {
            try { lua.Call(fn, args); }
            catch (LuaScriptException e) { errors.Add((lua == a ? "A: " : "B: ") + e.Message); }
        }
        Func<object[], object[]> Host(Action<object[]> action) => values => { action(values); return null; };
        foreach (var lua in new[] { a, b })
        {
            lua.SetGlobal("busy", Host(v => Pass((int)(double)v[0])));
            lua.SetGlobal("alloc", Host(v => GC.KeepAlive(new byte[(int)(double)v[0] << 20])));
        }
        // What runs next, and lets the check see it: a library call is checked.
        LuaFn first = null, second = null;
        a.SetGlobal("other", Host(_ => Run(b, first)));
        b.SetGlobal("other", Host(_ => Run(a, second)));
        void Case(string name, string outer, string inB, string innerA, string expected)
        {
            errors.Clear();
            first = Fn(b, $"function() {inB} type(1) end");
            second = Fn(a, $"function() {innerA} type(1) end");
            Run(a, Fn(a, $"function() {outer} type(1) end"));
            string got = string.Join("|", errors);
            // The inner and the outer call of A both fail: every failure must be of the expected sandbox and limit.
            bool ok = expected == null ? got == ""
                : errors.Count > 0 && errors.All(e => e.StartsWith(expected.Substring(0, 3) + "stopped: ") && e.Contains(expected.Substring(3)));
            Check(name, ok, got);
            Check(name + ": usable after", Show(a.RunString("return 1", "test")) == "1" && Show(b.RunString("return 2", "test")) == "2");
        }
        using (new StoppedClock())
        {
            Case("B's time is not A's", "busy(60) other() busy(5)", "busy(80)", "", null);
            Case("A, B, A: A's time adds up", "busy(60) other()", "other()", "busy(60)", "A: 100 ms");
        }
        Case("B's memory is not A's", "alloc(100) other() alloc(5)", "alloc(200)", "", null);
        Case("A, B, A: A's memory adds up", "alloc(150) other()", "alloc(150) other()", "alloc(150)", "A: 256 MB");

        // Endless: A calls B calls A...
        errors.Clear();
        first = Fn(b, "function() other() end");
        second = Fn(a, "function() other() end");
        var time = Stopwatch.StartNew();
        Run(a, second);
        Check("endless A, B chain ends", errors.Count > 0 && time.ElapsedMilliseconds < 2000, $"{time.ElapsedMilliseconds} ms {errors.Count}");
        Check("endless A, B chain: usable after", Show(a.RunString("return 1", "test")) == "1" && Show(b.RunString("return 2", "test")) == "2");
    }

    sealed class Link { public Link Next; public object Pad; }
}
