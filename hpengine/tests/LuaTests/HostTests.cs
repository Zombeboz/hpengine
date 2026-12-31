// The mod host (HPEngine.Lua/LuaHost.cs): mods, hp.*, events, timers, errors, reload and the console, against FakeWorld.
using HPEngine.Lua;

static partial class Program
{
    /// <summary>A host with one mod per script, named A, B, C... Scripts report with hp.message.</summary>
    sealed class Rig
    {
        public readonly FakeWorld World = new();
        public readonly FakeHooks Hooks = new();
        public readonly List<string> Log = new();
        public readonly LuaHost Host;
        readonly List<LuaModSource> _sources = new();

        /// <summary>The host's real time, in milliseconds.</summary>
        public long Now = 1_000_000;

        /// <summary>The mods whose files have changed, for the next tick.</summary>
        public readonly List<string> Changed = new();

        public Rig(params string[] scripts) : this(false, null, scripts) { }

        /// <summary>The setup comes before the mods load.</summary>
        public Rig(Action<Rig> setup, params string[] scripts) : this(false, setup, scripts) { }

        /// <summary>Mods that stop at their first error.</summary>
        public static Rig Strict(params string[] scripts) => new(true, null, scripts);
        public static Rig Strict(Action<Rig> setup, params string[] scripts) => new(true, setup, scripts);

        public Rig(ModFolders folders, Action<Rig> setup, params string[] scripts) : this(false, setup, scripts, folders) { }

        /// <summary>permissions: the file with the mods that may use the network.</summary>
        public Rig(string permissions, Action<Rig> setup, string script) : this(false, setup, new[] { script }, null, permissions) { }

        Rig(bool stopOnError, Action<Rig> setup, string[] scripts, ModFolders folders = null, string permissions = null)
        {
            // Spaces and non-English letters in the folder names, as mod folders may have.
            string root = Path.Combine(_mod, "host " + Guid.NewGuid().ToString("N") + " é ü");
            for (int i = 0; i < scripts.Length; i++)
            {
                string name = ((char)('A' + i)).ToString(), dir = Path.Combine(root, "mod " + name);
                Directory.CreateDirectory(dir);
                _sources.Add(new LuaModSource(name, dir, stopOnError));
                if (scripts[i] != null) File.WriteAllText(Path.Combine(dir, "main.lua"), scripts[i]);
            }
            Host = new LuaHost(World, Hooks, _sources, Log.Add, () => Now) { Changes = TakeChanged, Folders = folders, Permissions = permissions == null ? null : new(permissions, Log.Add) };
            setup?.Invoke(this);
            Host.Start();
        }

        IReadOnlyList<string> TakeChanged()
        {
            var changed = Changed.ToArray();
            Changed.Clear();
            return changed;
        }

        public void Edit(string mod, string script) => Write(mod, "main.lua", script);
        public void Ini(string mod, string text) => Write(mod, "mod.ini", text);
        void Write(string mod, string file, string text) => File.WriteAllText(Path.Combine(_sources.Single(s => s.Name == mod).Dir, file), text);
        /// <summary>Lets a mod that says so (Obey) run code: a new file of its own.</summary>
        public void Do(string mod, string code)
        {
            string file = mod + _done++;
            Write(mod, file + ".lua", code);
            Host.Raise("key", file, true);
        }
        int _done;
        /// <summary>Loads a mod again, in a tick of no length.</summary>
        public void Reload(string mod) { Host.Reload(mod); Tick(0); }
        public void Tick(float dt, int times = 1) { for (int i = 0; i < times; i++) Host.Tick(dt); }
        public LuaModState State(string mod) => Host.Mods.Single(m => m.Name == mod).State;

        /// <summary>The messages so far, joined with |, and forgotten.</summary>
        public string Said()
        {
            string said = string.Join("|", World.Messages);
            World.Messages.Clear();
            return said;
        }
    }

    static void Said(string name, Rig rig, string expected)
    {
        string got = rig.Said();
        Check(name, got == expected, $"expected {expected}, got {got}\n{string.Join("\n", rig.Log)}");
    }

    static void HostEvents()
    {
        var rig = new Rig("h = hp.on('tick', function(dt) hp.message(dt) end) hp.on('key', function(name, pressed) if name == 'off' then hp.off(h) else hp.message(name .. ' ' .. tostring(pressed)) end end)");
        rig.Tick(0.25f);
        Said("tick gets dt", rig, "0.25");
        rig.Host.Raise("KEY", "F5", true);
        Said("raise, any case", rig, "F5 true");
        rig.Host.Raise("key", "off", true);
        rig.Tick(0.25f);
        Said("off stops an event", rig, "");
        rig.Host.Raise("actor_spawned", 1);
        Said("nobody listens", rig, "");
        Check("raise of an unknown event", Throws<ArgumentException>(() => rig.Host.Raise("tikc")));
        Check("state", rig.State("A") == LuaModState.Running && rig.Host.Mods[0].Error == null);

        rig = new Rig("hp.on('Level_Start', function(l) hp.message(l.name .. ' ' .. tostring(l.from_save) .. ' ' .. tostring(l.reloaded)) l.name = 'x' end) "
            + "hp.on('level_start', function(l) hp.message(l.name) end) hp.on('level_end', function(n) hp.message('end ' .. n) end)");
        rig.Host.LevelStart(true);
        Said("level_start", rig, "Entryhall_hub true false|Entryhall_hub");
        rig.Host.LevelEnd("Old");
        Said("level_end", rig, "end Old");

        rig = new Rig("hp.on('level_start', function() hp.message('start') end)");
        int before = MemoryGuard.ForcedCollections, atCallback = -1;
        rig.World.OnMessage = _ => atCallback = MemoryGuard.ForcedCollections;
        rig.Host.LevelStart(false);
        Check("level start takes a new memory baseline first", atCallback == before + 1, $"{before} {atCallback}");
    }

    static void HostTimers()
    {
        var rig = new Rig("hp.wait(1, function() hp.message('once') end) hp.every(0.5, function() hp.message('often') end)");
        Said("no ticks, no timers", rig, "");
        rig.Tick(0.1f, 4);
        Said("not yet", rig, "");
        rig.Tick(0.1f);
        Said("every 0.5", rig, "often");
        rig.Tick(0.1f, 5);
        Said("wait 1", rig, "once|often");
        rig.Tick(0.1f, 10);
        Said("every fires twice a second, wait once", rig, "often|often");

        rig = new Rig("hp.every(0.1, function() hp.message('e') end)");
        rig.Tick(1);
        rig.Tick(0.01f, 5);
        Said("no backlog", rig, "e");
        rig.Tick(1);
        rig.Tick(1);
        Said("at most once a tick", rig, "e|e");

        rig = new Rig("hp.on('tick', function() hp.message('tick') end) hp.wait(0, function() hp.message('zero') hp.wait(0, function() hp.message('next') end) end)");
        rig.Tick(0.1f);
        Said("wait 0 is the next tick, timers before tick events", rig, "zero|tick");
        rig.Tick(0.1f);
        Said("added in a pass runs in the next", rig, "next|tick");

        rig = new Rig("h = hp.every(1, function() hp.message('never') end) hp.off(h) hp.off(h) hp.off(12345) local w = hp.wait(1, function() hp.message('never') end) hp.off(w)");
        rig.Tick(2, 2);
        Said("off stops timers", rig, "");

        rig = new Rig("hp.wait(1, function() hp.message('once') end) hp.every(0.5, function() hp.message('often') end) "
            + "hp.on('level_end', function() hp.wait(0, function() hp.message('late') end) end) hp.on('tick', function() hp.message('tick') end)");
        rig.Host.LevelStart(false);
        rig.Host.LevelEnd("x");
        rig.Tick(2, 2);
        Said("level end clears timers, not events", rig, "tick|tick");
    }

    static void HostKeepsRunning()
    {
        var rig = new Rig("hp.on('tick', function() hp.message('first') error('boom\\nsecond line') end) hp.on('tick', function() hp.message('second') end)");
        rig.Tick(0.1f);
        Said("an error ends only its callback", rig, "first|Lua mod A error: main.lua:1: boom|second");
        rig.Tick(0.1f);
        Said("it runs again, one message a minute", rig, "first|second");
        Check("an error leaves the mod running", rig.State("A") == LuaModState.Running && rig.Host.Mods[0].Error == "main.lua:1: boom\nsecond line", rig.Host.Mods[0].Error);
        Check("every error is logged in full", rig.Log.Count == 2 && rig.Log.All(l => l.StartsWith("[lua] [A] ") && l.Contains("second line") && l.Contains("traceback")),
            string.Join("\n", rig.Log));
        rig.Now += 59_999;
        rig.Tick(0.1f);
        Said("still within the minute", rig, "first|second");
        rig.Now += 1;
        rig.Tick(0.1f);
        Said("a message again after a minute", rig, "first|Lua mod A error: main.lua:1: boom|second");

        rig = new Rig("hp.every(0.5, function() hp.message('every') error('e', 0) end) hp.wait(0.5, function() hp.message('wait') error('w', 0) end)");
        rig.Tick(0.5f);
        Said("failing timers", rig, "every|Lua mod A error: e|wait");
        rig.Tick(0.25f);
        Said("a failing every keeps its time", rig, "");
        rig.Tick(0.25f);
        Said("a failing every goes on, a failing wait is gone", rig, "every");

        const string counts = "n = 0 hp.on('tick', function() n = n + 1 error('e' .. n, 0) end) hp.on('key', function() hp.message('alive') end)";
        rig = new Rig(counts, "hp.on('tick', function() hp.message('B') end)");
        rig.Tick(0.1f, 9);
        Check("nine errors", rig.State("A") == LuaModState.Running);
        rig.Said();
        rig.Now += 60_000;
        rig.Tick(0.1f);
        Check("the tenth within 60 seconds", rig.State("A") == LuaModState.Failed && rig.Host.Mods[0].Error == "e10", rig.Host.Mods[0].Error);
        Said("switched off is shown", rig, "Lua mod A switched off after 10 errors in a minute: e10|B");
        rig.Tick(0.1f);
        rig.Host.Raise("key", "k", true);
        Said("switched off: nothing left", rig, "B");
        Check("switched off: every error logged", rig.Log.Count == 10, rig.Log.Count.ToString());

        rig = new Rig(counts);
        rig.Tick(0.1f, 5);
        rig.Said();
        rig.Now += 1;
        rig.Tick(0.1f, 5);
        Said("switched off is shown within the minute of a message", rig, "Lua mod A switched off after 10 errors in a minute: e10");

        rig = new Rig(counts);
        rig.Tick(0.1f);
        rig.Now += 1000;
        rig.Tick(0.1f, 8);
        rig.Now += 60_000;   // 61 seconds after the first
        rig.Tick(0.1f);
        Check("an error older than 60 seconds is not counted", rig.State("A") == LuaModState.Running, rig.Host.Mods[0].Error);
        rig.Tick(0.1f);
        Check("the others still are", rig.State("A") == LuaModState.Failed);

        rig = new Rig(counts);
        rig.Tick(0.1f, 9);
        rig.Said();
        rig.Host.Reload("A");
        rig.Tick(0.1f, 9);
        Check("reload clears the count", rig.State("A") == LuaModState.Running, rig.Host.Mods[0].Error);
        Said("and the next error is shown", rig, "Lua mod A error: e1");

        rig = Rig.Strict(counts);
        rig.Tick(0.1f, 3);
        Check("StopOnError: the first error", rig.State("A") == LuaModState.Failed && rig.Host.Mods[0].Error == "e1" && rig.Log.Count == 1, rig.Host.Mods[0].Error);
        Said("StopOnError: message", rig, "Lua mod A stopped: e1");

        foreach (var make in new Func<string, Rig>[] { s => new Rig(s), s => Rig.Strict(s) })
        {
            rig = make("hp.on('tick', function() end) error('at load', 0)");
            Said("an error in main.lua", rig, "Lua mod A stopped: at load");
            Check("an error in main.lua switches off", rig.State("A") == LuaModState.Failed);

            rig = make("hp.on('key', function() while true do end end)");
            rig.Host.Raise("key", "k", true);
            Said("a limit stop", rig, "Lua mod A stopped: ran longer than 100 ms");
            Check("a limit stop switches off at once", rig.State("A") == LuaModState.Failed);

            rig = make("hp.on('tick', function() local ok = pcall(error, 'x') hp.message(tostring(ok)) end)");
            rig.Tick(0.1f, 12);
            Check("a caught error is neither logged nor counted", rig.State("A") == LuaModState.Running && rig.Log.Count == 0
                && rig.Said() == string.Join("|", Enumerable.Repeat("false", 12)), string.Join("\n", rig.Log));
        }

        // The message about a limit is shown although one about an error was shown just before.
        rig = new Rig("hp.on('tick', function() error('e', 0) end) hp.on('key', function() while true do end end)");
        rig.Tick(0.1f);
        rig.Said();
        rig.Host.Raise("key", "k", true);
        Said("a limit stop after an error", rig, "Lua mod A stopped: ran longer than 100 ms");
        Check("a limit stop after an error switches off", rig.State("A") == LuaModState.Failed);

        rig = new Rig("hp.on('tick', function() error('stopped: says the script', 0) end)");
        rig.Tick(0.1f);
        Said("a script's own 'stopped: ' is an ordinary error", rig, "Lua mod A error: stopped: says the script");
        Check("and leaves it running", rig.State("A") == LuaModState.Running);

        // A's callback leads to B's failing one: only B's count goes up.
        rig = new Rig("hp.on('tick', function() hp.message('go') end) hp.on('actor_spawned', function() error('a', 0) end)", "hp.on('key', function() error('b', 0) end)");
        for (int i = 0; i < 9; i++) rig.Host.Raise("actor_spawned", 1);
        rig.World.OnMessage = m => { if (m == "go") rig.Host.Raise("key", "k", true); };
        rig.Tick(0.1f, 10);
        Check("nested: only the failing mod is counted", rig.State("A") == LuaModState.Running && rig.State("B") == LuaModState.Failed,
            $"A {rig.Host.Mods[0].Error}, B {rig.Host.Mods[1].Error}");
    }

    static void HostCaps()
    {
        var rig = Rig.Strict("local function f() hp.wait(0, f) hp.wait(0, f) end hp.wait(0, f)", "hp.on('tick', function() hp.message('B') end)");
        rig.Tick(0.1f, 12);
        string error = rig.Host.Mods[0].Error ?? "no error";
        Check("timers that multiply fail the mod", rig.State("A") == LuaModState.Failed && error.Contains("hp.wait: ") && error.Contains("1000"), error);
        Check("timers that multiply: the rest runs", rig.State("B") == LuaModState.Running);

        rig = new Rig("local h for i = 1, 1000 do h = hp.on('tick', function() end) end hp.off(h) hp.every(1, function() end) "
            + "for _, register in ipairs({function() hp.on('key', print) end, function() hp.wait(1, print) end, function() hp.every(1, print) end}) do "
            + "local ok, e = pcall(register) hp.message(tostring(ok) .. ' ' .. e) end");
        Check("1000 is the most", rig.State("A") == LuaModState.Running && rig.World.Messages.Count == 3
            && rig.World.Messages.Zip(new[] { "hp.on: ", "hp.wait: ", "hp.every: " }).All(p => p.First.StartsWith("false ") && p.First.Contains(p.Second) && p.First.Contains("1000")),
            rig.Host.Mods[0].Error ?? rig.Said());

        rig = new Rig("for i = 1, 1000 do hp.wait(0, function() end) end hp.on('tick', function() hp.wait(1, function() end) hp.message('ok') end)");
        Check("1001", rig.State("A") == LuaModState.Failed);
        rig = new Rig("for i = 1, 999 do hp.wait(0, function() end) end hp.on('tick', function() hp.wait(1, function() end) hp.message('ok') hp.off(1) end)");
        rig.Tick(0.1f);
        Said("fired timers free their places", rig, "ok");

        string console = rig.Host.RunConsole("for i = 1, 1001 do hp.on('key', print) end");
        Check("the console has the same cap", console.Contains("hp.on: ") && console.Contains("1000"), console);
    }

    /// <summary>The log is a file: a mod must not fill the disk with it, whoever writes the lines.</summary>
    static void HostSlowMods()
    {
        using var clock = new StoppedClock();
        var rig = new Rig("hp.on('tick', function() hp.message('work') end)", "hp.on('tick', function() end)");
        int cost = 5;
        rig.World.OnMessage = _ => Pass(cost);
        string Tick(int ms, int after = 16)
        {
            cost = ms;
            rig.Now += after;
            rig.Log.Clear();
            rig.Tick(0.016f);
            rig.Host.ReportTime();
            return string.Join("|", rig.Log);
        }
        string got = Tick(3);
        Check("a quick mod", got == "", got);
        got = Tick(5);
        Check("a slow mod", got == "[lua] [A] slow: 5.0 ms of one tick, which has 16.7 ms", got);
        got = Tick(20) + Tick(3) + Tick(7);
        Check("not again at once", got == "", got);
        got = Tick(6, after: 10_000);
        Check("the slowest since", got == "[lua] [A] slow: 20.0 ms of one tick, which has 16.7 ms (the slowest of 3 slow ticks since the last such line)", got);
        rig.World.OnMessage = null;
    }

    static void HostLogLimit()
    {
        var rig = new Rig("hp.on('key', function(what) if what == 'one' then print(('x'):rep(1000000)) elseif what == 'few' then print('few') else "
            + "for i = 1, 1000 do if what == 'lines' then hp.log(i) elseif what == 'long' then print(('é'):rep(3000)) else error('e' .. i) end end end end)", "hp.on('key', function() print('B') end)");
        string Of(string mod) => string.Join("|", rig.Log.Where(line => line.StartsWith($"[lua] [{mod}] ")));
        void Press(string what, int after = 1000)
        {
            rig.Now += after;
            rig.Log.Clear();
            rig.Host.Raise("key", what, true);
        }
        Press("one");
        Check("a line is cut", Of("A").Length == "[lua] [A] ".Length + 4000 && Of("A").EndsWith("x ... (cut)"), $"{Of("A").Length}");
        Press("lines");
        Check("lines in a second", rig.Log.Count == 202 && rig.Log[199] == "[lua] [A] 200" && rig.Log[200].StartsWith("[lua] [A] too much output"), $"{rig.Log.Count}");
        Check("the others can still write", Of("B") == "[lua] [B] B", Of("B"));
        Press("few", after: 999);
        Check("told once", Of("A") == "", Of("A"));
        Press("few", after: 1);
        Check("the next second", Of("A") == "[lua] [A] few", Of("A"));
        Press("long");
        Check("bytes in a second", Of("A").Count(c => c == 'é') is > 25_000 and <= 32 << 10, $"{Of("A").Count(c => c == 'é')}");

        // What the player must be able to find is not lost in the output: requests, errors and why a mod was stopped.
        rig = new Rig("hp.on('key', function() for i = 1, 1000 do print(i) end hp.http.get('https://example.com/', print) error('first') end) "
            + "for i = 1, 100 do hp.on('key', function() error(i .. ('é'):rep(4000)) end) end");
        rig.Host.Raise("key", "k", true);
        for (int i = 0; i < 3; i++) rig.Tick(0.1f);
        Check("a request after a flood", rig.Log.Count(line => line.StartsWith("[lua] [A] GET example.com: ")) == 1, string.Join("|", rig.Log.TakeLast(12).Select(HpShort)));
        Check("an error after a flood, with its call stack", rig.Log.Any(line => line.StartsWith("[lua] [A] main.lua:1: first\n")));
        Check("the error that stops the mod", rig.State("A") == LuaModState.Failed && rig.Log.Any(line => line.StartsWith("[lua] [A] main.lua:1: 9é")));
        int errors = rig.Log.Where(line => line.Contains("main.lua:1: ")).Sum(System.Text.Encoding.UTF8.GetByteCount);
        Check("a flood of errors", errors < 80_000, $"{errors}");
    }

    static void HostTravel()
    {
        const string travels = "hp.on('tick', function() hp.message('one') hp.travel('Grounds_hub') hp.message('goes on') end) hp.on('tick', function() hp.message('two') end) ";
        var rig = new Rig(travels + "hp.wait(0, function() hp.message('timer') end) hp.on('key', function() hp.message('key') end)", "hp.on('tick', function() hp.message('B') end)");
        rig.Tick(0.1f);
        Said("travel ends the tick", rig, "timer|one|goes on");
        Check("travel", rig.World.Travels.SequenceEqual(new[] { "Grounds_hub" }));
        rig.Host.Raise("key", "k", true);
        Said("the next call runs again", rig, "key");

        rig = new Rig("hp.every(1, function() hp.travel('x') end) hp.every(1, function() hp.message('old level') end) hp.on('tick', function() hp.message('old level') end)");
        rig.Tick(1);
        Said("travel from a timer", rig, "");

        rig = new Rig("hp.on('key', function() hp.travel('x') end) hp.on('key', function() hp.message('two') end)", "hp.on('key', function() hp.message('B') end)");
        rig.Host.Raise("key", "k", true);
        Said("travel ends the raise", rig, "");

        // A level that ends from inside travel still tells the mods; the pass that travelled stays ended.
        rig = new Rig(travels + "hp.on('level_end', function(n) hp.message('end ' .. n) end)");
        rig.World.OnTravel = _ => rig.Host.LevelEnd("Old");
        rig.Tick(0.1f);
        Said("level end inside travel", rig, "one|end Old|goes on");

        rig = new Rig("hp.travel('x') hp.on('tick', function() hp.message('t') end)");
        rig.Tick(0.1f);
        Said("travel while loading does not stick", rig, "t");
    }

    static void HostReload()
    {
        const string script = "hp.on('level_start', function(l) hp.message('v1 ' .. tostring(l.from_save) .. ' ' .. tostring(l.reloaded)) end) "
            + "hp.on('tick', function() hp.message('v1 tick') end) hp.every(0.1, function() hp.message('v1 timer') end)";
        var rig = new Rig(script, "hp.on('level_start', function() hp.message('B start') end)");
        rig.Edit("A", script.Replace("v1", "v2"));
        rig.Host.Reload("a");
        Said("a reload waits for the tick", rig, "");
        rig.Tick(0.1f);
        Said("no level: no level_start", rig, "v2 timer|v2 tick");
        rig.Host.LevelStart(true);
        rig.Said();
        rig.Edit("A", script.Replace("v1", "v3"));
        rig.Reload("A");
        Said("level_start for that mod only", rig, "v3 true true|v3 tick");
        rig.Host.LevelEnd("x");
        rig.Reload("A");
        Said("level over: no level_start", rig, "v3 tick");
        Check("unknown mod", Throws<ArgumentException>(() => rig.Host.Reload("nobody")));

        rig = new Rig("error('broken')");
        rig.Said();
        rig.Edit("A", "hp.on('tick', function() hp.message('fixed') end)");
        rig.Host.Reload("A");
        rig.Tick(0.1f);
        Said("reload after a failure", rig, "fixed");
        Check("reload after a failure: state", rig.State("A") == LuaModState.Running && rig.Host.Mods[0].Error == null);

        rig = new Rig("hp.on('tick', function() hp.message('in') hp.message('old out') end)", "hp.on('tick', function() hp.message('B') end)");
        rig.World.OnMessage = m =>
        {
            if (m != "in") return;
            rig.Edit("A", "hp.on('tick', function() hp.message('new') end)");
            rig.Host.Reload("A");
            rig.Host.Reload("A");
        };
        rig.Tick(0.1f);
        Said("reload in a callback waits", rig, "in|old out|B");
        rig.Tick(0.1f);
        Said("then applies", rig, "new|B");
    }

    static void HostConsole()
    {
        var rig = new Rig("x = 'from A' hp.on('tick', function() hp.message('A') end)");
        foreach (var (code, expected) in new[]
        {
            ("return 1+1", "2"), ("1+1", "2"), ("1, 'a', nil, true", "1\ta\tnil\ttrue"), ("y = 5", ""), ("y", "5"), ("x", "nil"), ("local a = 1", ""),
        })
        {
            string got = rig.Host.RunConsole(code);
            Check("console: " + code, got == expected, got);
        }
        Check("console: tables", rig.Host.RunConsole("{}").StartsWith("table: "));
        string syntax = rig.Host.RunConsole("x="), runtime = rig.Host.RunConsole("error('oops')");
        Check("console: errors", syntax.Contains("console:1:") && runtime.Contains("oops"), syntax + " / " + runtime);
        rig.Host.RunConsole("n = (n or 0) + 1 error('once')");
        Check("console: runs once", rig.Host.RunConsole("n") == "1");
        Check("console: not a mod", rig.Host.Mods.Count == 1 && rig.State("A") == LuaModState.Running && rig.World.Messages.Count == 0);
        Check("console: limits", rig.Host.RunConsole("while true do end").StartsWith("stopped: ") && rig.Host.RunConsole("y") == "5");
        rig.Host.RunConsole("hp.log('hi')");
        Check("console: log", rig.Log.Contains("[lua] [console] hi"), string.Join("\n", rig.Log));

        rig.Host.RunConsole("hp.on('tick', function() hp.message('con') end) hp.on('key', function() error('bad') end)");
        rig.Tick(0.1f);
        Said("console callbacks", rig, "A|con");
        rig.Host.Raise("key", "k", true);
        Said("console failure", rig, "Lua console callback error: console:1: bad");
        rig.Tick(0.1f);
        Said("console failure keeps the callbacks", rig, "A|con");
        for (int i = 0; i < 8; i++) rig.Host.Raise("key", "k", true);
        Said("console: nine errors, one message", rig, "");
        rig.Host.Raise("key", "k", true);
        Said("console: the tenth", rig, "Lua console callback switched off after 10 errors in a minute: console:1: bad");
        rig.Tick(0.1f);
        rig.Host.Raise("key", "k", true);
        Said("console switched off removes only its callbacks", rig, "A");
        Check("console keeps its globals", rig.Host.RunConsole("y") == "5" && rig.Log.Count(l => l.StartsWith("[lua] [console] ") && l.Contains("bad")) == 10);
        rig.Host.RunConsole("hp.on('tick', function() hp.message('again') end) hp.on('key', function() error('new') end)");
        rig.Tick(0.1f);
        Said("console can register again", rig, "A|again");
        rig.Now += 61_000;
        rig.Host.Raise("key", "k", true);
        rig.Tick(0.1f);
        Said("console: the count starts again", rig, "Lua console callback error: console:1: new|A|again");
    }
}
