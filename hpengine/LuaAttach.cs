// NOT ORIGINAL (Lua): connects the Lua mods (HPEngine.Lua) to the running game. Without a mod nothing here runs and every delegate stays as it was.
using HP1.UEScript;
using HPEngine.Lua;

namespace HPEngine
{
    static class LuaAttach
    {
        // The mods that are on, then one per --lua folder, named after it. No folder twice.
        public static IReadOnlyList<LuaModSource> Sources(IEnumerable<LuaModSource> enabled, IEnumerable<string> folders)
            => enabled.Concat(folders.Select(folder => new DirectoryInfo(Path.TrimEndingDirectorySeparator(folder))).Select(dir => new LuaModSource(dir.Name, dir.FullName)))
                .DistinctBy(mod => Path.GetFullPath(mod.Dir), OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase).ToArray();

        // Lines of the engine that a mod can cause, with a text of its own: a message to the player, a warning. UETrace.Playthrough, which the window sets.
        public static Action<string> Playthrough = Console.WriteLine;

        // From BootStops.NativesCreated: before any level, and on the thread that boots. Everything after it comes on the
        // game-logic thread: the tick and the level change from TickWorld, keys and typed console lines from the input that
        // InputStage.RunFrame gives Core right before the tick (or that Core polls inside it).
        // ask, show: LuaDialog, or null where no player sees the window.
        public static LuaHost Attach(UEGameEngineNatives natives, IReadOnlyList<LuaModSource> mods, ModFolders folders, string dataDir,
            Func<string, bool?> ask, Action<string> show)
        {
            Action<string> log = LuaDriver.SafeLog(Console.WriteLine);
            UELevelRuntime runtime = natives.MainRuntime;
            var limit = new LogLimit();
            Action<string> Limited(Action<string> to) => line =>
            {
                if (UEModGuard.Active) limit.Write("", line, to);
                else to(LogLimit.Cut(line));   // the game wrote it by itself: a hook may have changed the text
            };
            Playthrough = Limited(Playthrough);
            (HP1.Core.UETrace.Warn, HP1.Core.UETrace.Error, HP1.Core.UETrace.Info) = (Limited(HP1.Core.UETrace.Warn), Limited(HP1.Core.UETrace.Error), Limited(HP1.Core.UETrace.Info));
            var world = new GameWorld(UEObject.DefaultInterp, runtime, line => limit.Write("", line, log));
            var watcher = new ModWatcher(mods, log);   // for as long as the game runs
            var host = new LuaHost(world, new GameHooks(world, UEObject.DefaultInterp), mods, log)
            {
                Changes = watcher.TakeChanged,
                Folders = folders,
                Permissions = new NetworkPermissions(Path.Combine(dataDir, "LuaNetwork.json"), log)
            };
            var typed = runtime.Input.Typed = new UETypedLine();
            var driver = new LuaDriver(host, () => world.LevelName, () => world.Leaving, log) { Typed = typed.Entered, Ask = ask, Show = show };
            typed.LineEntered = driver.LineEntered;

            float dt = 0f;
            natives.InputHook += (_, _, levelDelta) => dt = levelDelta;
            // The first tick comes after Boot has returned, so the first level_start waits for the whole boot.
            natives.BeforeActorsPass += (_, _) => driver.Guarded(() =>
            {
                bool paused = world.Paused;
                driver.Tick(world.Level, natives.LastLoadWasSave, paused, dt);
                if (!paused) world.UpdateMessages(dt);
            });
            HP1.Core.UEClassRegistry.Changed += () => driver.Guarded(host.ClassesChanged);
            natives.SaveWritten += path => driver.Guarded(() => host.SaveWritten(path));
            natives.SaveLoaded += path => driver.Guarded(() => host.SaveLoaded(path));
            natives.NewGame += () => driver.Guarded(host.NewGame);
            runtime.LevelEnding += driver.LevelEnding;
            runtime.Input.KeySeen += driver.KeySeen;
            if (UEGameProfile.Current.Game == UEEdition.Game.HP2) runtime.Input.ConsoleKeyOpens = true;
            var console = natives.ConsoleWord;
            natives.ConsoleWord = line => driver.Console(line) ?? console?.Invoke(line);
            runtime.ActorSpawned += driver.ActorSpawned;
            runtime.ActorDestroyed += driver.ActorDestroyed;

            log($"[lua] mods: {string.Join(", ", mods.Select(mod => mod.Name))}");
            driver.Start();
            return host;
        }

        // Snapshot probe (--probe-exec-at <tick>:type <line>): the line as the console window runs a typed one
        // (UWindowConsoleClientWindow.Notify: Console.ConsoleCommand). Returns what the console's text gained.
        public static string TypeProbe(UEGameEngine host, string line)
        {
            UEObject console = host.Runtime.ViewportConsole;
            int before = console.GetI("TopLine");
            UETypedLine typed = host.Runtime.Input.Typed ?? new UETypedLine();
            typed.Clear();
            foreach (char c in line) typed.Char(c);
            typed.KeyDown("Enter", shortcut: false);
            object taken;
            try { taken = host.Interp.Invoke(console, host.Interp.FindGlobalFunction(console, "ConsoleCommand"), line); }
            finally { typed.KeyDone(); }
            var text = (System.Collections.IList)console.GetProp("MsgText");
            var shown = new List<string>();
            for (int i = before; i != console.GetI("TopLine");) shown.Add(text[i = (i + 1) % text.Count]?.ToString());
            return $"taken={taken} {string.Join(" / ", shown)}";
        }
    }
}
