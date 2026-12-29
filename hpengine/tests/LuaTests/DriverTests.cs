// The parts between the game loop and the mod host that need no game: LuaDriver (level changes, key queue, console words), MessageQueue.
using HPEngine.Lua;

static partial class Program
{
    /// <summary>A driver with one mod, and a game loop that says what it is told to.</summary>
    sealed class Loop
    {
        public readonly Rig Rig;
        public readonly LuaDriver Driver;
        public object Level = "level 1";
        public bool Leaving, FromSave, Paused;

        public Loop(string script)
        {
            Rig = new Rig(script);
            Driver = new LuaDriver(Rig.Host, () => Rig.World.LevelName, () => Leaving, Rig.Log.Add);
            Rig.World.OnTravel = _ => Leaving = true;
        }

        public void Tick(int times = 1) { for (int i = 0; i < times; i++) Driver.Tick(Level, FromSave, Paused, 0.1f); }

        public void Load(object level, string name)
        {
            Driver.LevelEnding();
            (Level, Rig.World.LevelName, Leaving) = (level, name, false);
        }
    }

    const string Reporter = "hp.on('level_start', function(l) hp.message('start ' .. l.name .. ' ' .. tostring(l.from_save)) end) "
        + "hp.on('level_end', function(n) hp.message('end ' .. n) end) hp.on('tick', function(dt) hp.message('tick') end) "
        + "hp.on('key', function(k, down) hp.message(k .. ' ' .. tostring(down)) end) ";

    static void DriverConsole()
    {
        var loop = new Loop("hp.message('loaded')");
        string Answer(string line) => loop.Driver.Console(line) is { } lines ? string.Join("|", lines) : null;
        void Is(string line, string expected) { string got = Answer(line); Check("console: " + line, got == expected, $"expected {expected}, got {got}"); }
        Is("open Duel01", null);
        Is("luaX", null);
        Is("", null);
        Is("lua", "usage: lua <code>");
        Is("  LUA\t1 + 1 ", "2");
        Check("log has question and answer", loop.Rig.Log.Contains("[lua] > LUA\t1 + 1") && loop.Rig.Log.Contains("[lua] 2"), string.Join("\n", loop.Rig.Log));
        Is("lua x = 1", "");
        Is("lua return 'a\\r\\nb'", "a|b");
        Is("luamods", "A (mod A): running");   // the folder of this test is not named like its mod
        loop.Rig.Said();
        const string reloading = "the Lua mods load again when the game goes on; luamods shows the result";
        Is("luareload", reloading);
        loop.Paused = true;
        loop.Tick();
        Said("not while paused", loop.Rig, "");
        loop.Paused = false;
        loop.Tick();
        Said("luareload loads again", loop.Rig, "loaded");
        loop.Rig.Ini("A", "[Mod]\nName=Night\nVersion=1.2\nAuthor=Ann\n");
        loop.Rig.Edit("A", "hp.on('tick', function() error('once', 0) end)");
        Is("luareload", reloading);
        loop.Tick();
        Is("luamods", "A (Night 1.2 by Ann): running, last error: once");
        loop.Rig.Edit("A", "error('oops', 0)");
        Is("luareload", reloading);
        loop.Tick();
        Is("luamods", "A (Night 1.2 by Ann): stopped, oops");
        loop.Rig.Ini("A", "[Mod]\nName=Night\nApiVersion=2\n");
        Is("luareload", reloading);
        loop.Tick();
        Is("luamods", "A (Night): not started, it needs a newer version of HPEngine. Please update HPEngine");
        Check("many lines", loop.Driver.Console("lua return ('x\\n'):rep(50)") is { Count: 21 } many && many[20].StartsWith("..."));
        Check("a long line", loop.Driver.Console("lua return ('x'):rep(5000)")[0].Length < 510);
        Check("no mods", new LuaDriver(new LuaHost(new FakeWorld(), new FakeHooks(), Array.Empty<LuaModSource>(), _ => { }), () => "", () => false, _ => { }).Console("luamods")[0] == "no Lua mods");
    }
}
