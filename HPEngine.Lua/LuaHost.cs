using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using global::Lua;

namespace HPEngine.Lua
{
    /// <summary>
    /// The loaded mods: gives each its own sandbox and hp table, and delivers events and timers (hooks: HookTable). A script error ends the callback it
    /// happened in, and no script error leaves this class. A mod is switched off, losing its callbacks until it is reloaded, by an error
    /// in main.lua, by a limit, by too many errors within a minute or, with StopOnError, by its first error. It does not start at all if its
    /// mod.ini is wrong or asks for what is not there. A callback may lead to
    /// another one before it returns. Use from the game-logic thread only.
    /// </summary>
    public sealed class LuaHost
    {
        const string ConsoleName = "console";
        const int MaxMessage = 200;
        const string NotText = "'__tostring' must return a string";
        /// <summary>Slack for level time summed from many small steps.</summary>
        const double Epsilon = 1e-6;

        readonly Action<string> _log;
        /// <summary>Real time in milliseconds, for counting errors: it goes on while the game is paused.</summary>
        readonly Func<long> _clock;
        /// <summary>Errors have a budget of their own, so that no other output can hide them.</summary>
        readonly LogLimit _limit, _errorLimit;
        /// <summary>In load order. A reload replaces the entry.</summary>
        readonly LuaMod[] _mods;
        /// <summary>The mods to load again with the next Tick.</summary>
        readonly SortedSet<int> _reloads = new();
        /// <summary>The console's own sandbox. Not one of the mods.</summary>
        LuaMod _console;
        LuaFn _toString;
        /// <summary>Public calls of this class that have not returned yet.</summary>
        int _depth;
        /// <summary>hp.travel was used: no more callbacks until the outermost call returns.</summary>
        bool _travelled;
        bool _levelActive, _fromSave;
        readonly ActorListeners _listeners = new();
        readonly SavedData _saved = new();
        /// <summary>The actors whose actor_destroyed is being raised: they can still be read.</summary>
        readonly List<object> _dying = new();
        /// <summary>The most actor events inside each other.</summary>
        const int MaxActorEvents = 32;
        int _actorEvents;
        /// <summary>An actor event was left out because of that limit: the command that caused it fails.</summary>
        bool _tooDeep;
        string _levelName;
        /// <summary>The web requests of the mods.</summary>
        internal HttpClientHost Http { get; }

        internal IGameWorld World { get; }
        internal HookTable Hooks { get; }
        /// <summary>Asked at the start of each Tick for the names of mods to load again: ModWatcher.TakeChanged.</summary>
        public Func<IReadOnlyList<string>> Changes { get; init; }
        /// <summary>For Requires. Null: there are only the mods given to the constructor.</summary>
        public ModFolders Folders { get; init; }
        /// <summary>Which mods the player allows to use the network. Null: none can be.</summary>
        public NetworkPermissions Permissions { get; init; }
        /// <summary>Seconds of level time, summed from Tick.</summary>
        internal double Time { get; private set; }
        /// <summary>From level_start until after level_end: only then can scripts reach actors.</summary>
        internal bool InLevel { get; private set; }
        /// <summary>Whether ActorSpawned and ActorDestroyed have anyone to tell.</summary>
        internal bool HearsSpawned => _listeners.Spawned > 0;
        internal bool HearsDestroyed => _listeners.Destroyed > 0;

        public LuaHost(IGameWorld world, IHookPoints hooks, IReadOnlyList<LuaModSource> mods, Action<string> log, Func<long> clock = null)
        {
            World = world ?? throw new ArgumentNullException(nameof(world));
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _clock = clock ?? (() => Environment.TickCount64);
            (_limit, _errorLimit) = (new LogLimit(_clock), new LogLimit(_clock));
            _mods = mods.Select((source, i) => new LuaMod(source, _listeners) { Order = i }).ToArray();
            Hooks = new HookTable(this, hooks);
            Http = new HttpClientHost(LogAlways, _clock);
        }

        public IReadOnlyList<(string Name, LuaModState State, string Error, ModManifest Manifest)> Mods
            => _mods.Select(m => (m.Name, m.State, m.Error, m.Manifest)).ToArray();

        /// <summary>Runs every mod's main.lua, in load order.</summary>
        public void Start() => Scope(() =>
        {
            foreach (var mod in _mods) Load(mod);
        });

        /// <summary>One game tick: waiting reloads, then web replies, due timers and tick events. Not to be called while the game is paused.</summary>
        public void Tick(float dt) => Scope(() =>
        {
            ApplyReloads();
            Http.DeliverDue(() => !_travelled);
            Time += dt;
            RunTimers();
            Run(Pick(c => c.Event == "tick"), dt);
        });

        /// <summary>A quarter of a tick, which has 16.7 ms: what the log calls slow. And the least milliseconds between two such lines of a mod.</summary>
        const double SlowMs = 4;
        const long MsBetweenSlowLines = 10_000;

        /// <summary>
        /// Logs which mod made the last tick slow, with everything it did in it: timers, events and hooks. To call once at the start of each tick,
        /// also of one while the game is paused. What a mod does while a level loads does not count.
        /// </summary>
        public void ReportTime()
        {
            foreach (var mod in _mods)
            {
                if (mod.Sandbox == null) continue;
                var took = mod.Sandbox.Spent - mod.Reported;
                mod.Reported = mod.Sandbox.Spent;
                if (took.TotalMilliseconds < SlowMs) continue;
                mod.SlowTicks++;
                if (took > mod.Slowest) mod.Slowest = took;
                long now = _clock();
                if (now - mod.SlowTold < MsBetweenSlowLines) continue;
                LogAlways(mod.Name, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"slow: {mod.Slowest.TotalMilliseconds:F1} ms of one tick, which has 16.7 ms")
                    + (mod.SlowTicks > 1 ? $" (the slowest of {mod.SlowTicks} slow ticks since the last such line)" : ""));
                (mod.SlowTold, mod.SlowTicks, mod.Slowest) = (now, 0, default);
            }
        }

        void ForgetTime()
        {
            foreach (var mod in _mods) mod.Reported = mod.Sandbox?.Spent ?? default;
        }

        /// <summary>Calls the listeners of an event.</summary>
        public void Raise(string evt, params object[] args)
        {
            string name = evt.ToLowerInvariant();
            if (!HpLibrary.Events.Contains(name)) throw new ArgumentException($"unknown event '{evt}'");
            Scope(() => Run(Pick(c => c.Event == name), args));
        }

        public void LevelStart(bool fromSave)
        {
            MemoryGuard.ResetBaseline();   // before any script: what the level needed is not the mods' doing
            _levelActive = InLevel = true;
            _fromSave = fromSave;
            _levelName = World.LevelName;
            LevelScope(() => RaiseLevelStart(null, false));
            Hooks.LevelStarted();
            ForgetTime();
        }

        /// <summary>The game has loaded classes, or some are gone with their level.</summary>
        public void ClassesChanged() => Hooks.ClassesChanged();

        /// <summary>Calls the level_end listeners, then ends all timers and every reference to an actor.</summary>
        public void LevelEnd(string name)
        {
            _levelActive = false;
            // All of them, also after one has used hp.travel: each mod hears that the level ends.
            LevelScope(() => Run(Pick(c => c.Event == "level_end"), evenAfterTravel: true, name));
            InLevel = false;
            foreach (var mod in _console == null ? _mods : _mods.Append(_console))
            {
                mod.RemoveTimers();
                mod.Objects?.EndLevel();
            }
        }

        /// <summary>An actor has been made completely.</summary>
        public void ActorSpawned(object actor) => RaiseForActor("actor_spawned", actor);

        /// <summary>An actor is destroyed, but its values can still be read.</summary>
        public void ActorDestroyed(object actor)
        {
            _dying.Add(actor);
            try { RaiseForActor("actor_destroyed", actor); }
            finally { _dying.RemoveAt(_dying.Count - 1); }
        }

        /// <summary>Loads a mod again, whatever its state, at the start of the next Tick.</summary>
        public void Reload(string mod)
        {
            int index = Array.FindIndex(_mods, m => Same(m.Name, mod));
            if (index < 0) throw new ArgumentException($"no Lua mod '{mod}'");
            _reloads.Add(index);
        }

        /// <summary>Runs a line typed by the player and returns its results, or the error. An expression need not say return.</summary>
        public string RunConsole(string code)
        {
            string output = "";
            Scope(() => output = RunInConsole(code));
            return output;
        }

        // ---- network ----

        /// <summary>Begins a web request of a mod. fn gets the reply, or nil and why there is none, in a later tick.</summary>
        internal void Request(LuaMod mod, string method, string url, byte[] body, bool json, LuaFn fn)
        {
            if (mod.Retired) return;
            var callback = new LuaCallback { Event = LuaCallback.WebReply, Function = fn };
            mod.Register(callback);
            var hosts = mod.Manifest?.Hosts ?? Array.Empty<string>();
            Http.Send(mod.Name, hosts, Permissions?.IsApproved(mod.Name, hosts) == true, method, url, body, json, (status, reply, error) =>
            {
                if (callback.Removed) return;
                mod.Remove(callback);
                string text = null;
                // From now on it is the mod's memory. One character for each byte.
                if (error == null) MemoryGuard.Charge(mod.Sandbox, () => text = System.Text.Encoding.Latin1.GetString(reply));
                Call(callback, error == null ? new object[] { new Dictionary<string, object> { ["status"] = status, ["body"] = text } } : new object[] { null, error });
            });
        }

        /// <summary>
        /// Lets a mod use the network, with the hosts it lists now, if the player says so. ask: see LuaDriver.Ask. Returns what to show the player. Only
        /// for a line that is known to be the player's own: see LuaDriver.
        /// </summary>
        public string AllowNetwork(string name, Func<string, bool?> ask)
        {
            if (Find(name, out string problem) is not { } mod) return problem;
            if (mod.Manifest is not { } manifest) return $"the mod.ini of {mod.Name} cannot be used, see luamods";
            var hosts = manifest.Hosts;   // read once: what is stored is what was shown
            if (hosts.Count == 0) return $"{mod.Name} does not ask for the network: its mod.ini lists no hosts";
            if (Permissions == null) return "the network cannot be used here";
            string list = string.Join("\n", hosts.Select(host => "  " + host));
            bool? answer = ask?.Invoke($"Allow this mod to use the network?\n\nMod: {ModManifest.Clean(mod.Name)}\n\nIt can then send and receive data over the internet or on this PC, but only with:\n{list}");
            if (answer == null) return $"{mod.Name} was not allowed to use the network: HPEngine could not open a window to ask you";
            if (answer == false) return DenyNetwork(name);
            bool stored = Permissions.Allow(mod.Name, hosts);
            return $"{mod.Name} may now use the network, but only these hosts:\n{list}\n"
                + (stored ? "" : "This could not be stored and holds until the game ends.\n") + $"To take it back: luadeny {mod.Name}";
        }

        /// <summary>Takes that back. Returns what to show the player.</summary>
        public string DenyNetwork(string name)
        {
            if (Find(name, out string problem) is not { } mod) return problem;
            bool stored = Permissions?.Deny(mod.Name) != false;
            Http.Cancel(mod.Name, "the player has taken back that this mod may use the network");
            return $"{ModManifest.Clean(mod.Name)} may not use the network" + (stored ? "" : ", but this could not be stored: it may again after the next start of the game");
        }

        LuaMod Find(string name, out string problem)
        {
            var mod = _mods.FirstOrDefault(m => Same(m.Name, name));
            problem = mod != null ? null : new UnknownNameException($"no Lua mod '{HpLibrary.Short(name)}'", name, _mods.Select(m => m.Name)).Message;
            return mod;
        }

        /// <summary>What the player has allowed holds only for the list of hosts it was given for.</summary>
        void CheckPermission(LuaMod mod)
        {
            if (Permissions?.WithdrawIfChanged(mod.Name, mod.Manifest.Hosts, out bool stored) != true) return;
            string changed = "its list of hosts has changed, so it may not use the network any more" + (stored ? "" : ", but this could not be stored");
            LogAlways(mod.Name, changed);
            if (mod.Manifest.Hosts.Count > 0) Show(mod.Name, $"Lua mod {mod.Name}: ", $"{changed}. To allow it: luaallow {mod.Name}");
        }

        /// <summary>Takes everything a mod has registered or begun.</summary>
        void RemoveAll(LuaMod mod)
        {
            mod.RemoveAll();
            Http.Cancel(mod.Name);
        }

        // ---- hp.saved ----

        /// <summary>The data of all mods, also of those that are off. A mod with something that cannot be saved gets the error and keeps what was last stored for it.</summary>
        public string ExportSaved()
        {
            foreach (var mod in _mods) StoreSaved(mod);
            return _saved.ToJson();
        }

        /// <summary>Gives the mods the data of a save. null: it has none. Those whose data is damaged get empty tables, and the player is told.</summary>
        public void ImportSaved(string json)
        {
            try
            {
                if (json == null) _saved.Clear();
                else if (_saved.Load(json) is { Count: > 0 } damaged)
                    Warn($"The data of these Lua mods in this save is damaged: {string.Join(", ", damaged.Take(5).Select(d => HpLibrary.Short(d.Mod)))}. They start without it.",
                        string.Join("; ", damaged.Select(d => $"{HpLibrary.Short(d.Mod)}: {ModManifest.Cut(d.Problem)}")));
            }
            catch (Exception e) { SavedIsLost("is damaged", e); }   // whatever it is, no data of the game before may stay
            FillSaved();
        }

        /// <summary>A new game: every hp.saved is empty.</summary>
        public void NewGame() => ImportSaved(null);

        /// <summary>The game has been saved to this file: the mods' data goes beside it.</summary>
        public void SaveWritten(string path)
        {
            string json = null;
            try
            {
                try { json = ExportSaved(); }
                finally { SavedFile.Write(path, _saved.IsEmpty ? null : json); }   // also without json: the old file belongs to an older save
            }
            catch (Exception e)   // whatever it is, the game goes on
            {
                Warn("The data of the Lua mods could not be saved. The game itself is saved.", e.Message);
            }
        }

        /// <summary>The game has been loaded from this file. To call before any script of the new level.</summary>
        public void SaveLoaded(string path)
        {
            string json = null;
            try { json = SavedFile.Read(path); }
            catch (InvalidDataException e) { SavedIsLost("is damaged", e); }
            catch (Exception e) { SavedIsLost("cannot be read", e); }
            ImportSaved(json);
        }

        void SavedIsLost(string problem, Exception e)
        {
            _saved.Clear();
            Warn($"The data of the Lua mods in this save {problem}. They start without it.", e.Message);
        }

        void FillSaved()
        {
            foreach (var mod in _mods)
                if (mod.State == LuaModState.Running) mod.Saved = _saved.Table(mod.Name, mod.Sandbox);
        }

        /// <summary>Takes a copy of a running mod's hp.saved. Counts for no limit of a script that may be waiting for this: it has limits of its own.</summary>
        void StoreSaved(LuaMod mod)
        {
            if (mod.State != LuaModState.Running) return;
            try { MemoryGuard.Charge(null, () => _saved.Store(mod.Name, mod.Saved)); }
            catch (CommandException e)
            {
                mod.Error = e.Message;
                Log(mod.Name, e.Message, _errorLimit);
                Show(mod.Name, $"Lua mod {mod.Name} error: ", e.Message);
            }
        }

        void Warn(string text, string detail)
        {
            Log("saves", $"{text} {detail}");
            Show("saves", "", text);
        }

        // ---- loading ----

        void Load(LuaMod mod) => Guarded(mod, loading: true, () =>
        {
            World.ModLoaded();
            if (Obstacle(mod) is string reason)
            {
                Skip(mod, ModManifest.Cut(reason));
                return;
            }
            Open(mod);
            string main;
            try { main = ModFiles.Find(mod.Source.Dir, ModFiles.Main) ?? ModFiles.Main; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new LuaScriptException(e.Message, e.Message); }
            mod.Sandbox.RunFile(main);
        });

        /// <summary>Reads the mod's mod.ini. Why the mod cannot run, or null.</summary>
        string Obstacle(LuaMod mod)
        {
            ModManifest manifest;
            try { manifest = mod.Manifest = ModManifest.Read(mod.Source.Dir); }
            catch (ManifestException e) { return e.Message; }
            catch (Exception e) { return "mod.ini cannot be read: " + e.Message; }   // whatever it is, the game goes on
            CheckPermission(mod);
            if (manifest.ApiVersion > ModManifest.CurrentApi) return "it needs a newer version of HPEngine. Please update HPEngine";
            if (!manifest.Games.Contains(World.Game)) return $"it is made for {string.Join(" and ", manifest.Games)}, not for {World.Game}";
            return manifest.Requires.Select(name => Unmet(mod, name)).FirstOrDefault(reason => reason != null);
        }

        /// <summary>What is wrong with a mod that this one needs, or null. One that has started and failed is no obstacle.</summary>
        string Unmet(LuaMod mod, string name)
        {
            if (Same(name, mod.Name)) return "it needs itself (Requires in mod.ini)";
            string needs = $"it needs the mod {name}, which ";
            const string late = "must come before it in the list";
            int index = Array.FindIndex(_mods, m => Same(m.Name, name));
            if (index >= 0) return index > mod.Order ? needs + late : _mods[index].State == LuaModState.Skipped ? needs + "was not started" : null;
            var enabled = Folders?.Enabled ?? Array.Empty<string>();
            if (!enabled.Contains(name, StringComparer.OrdinalIgnoreCase)) return needs + (Folders?.Exists(name) == true ? "is switched off" : "is not installed");
            return enabled.SkipWhile(m => !Same(m, mod.Name)).Contains(name, StringComparer.OrdinalIgnoreCase) ? needs + late : null;
        }

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        void Skip(LuaMod mod, string reason)
        {
            mod.Retired = true;
            mod.State = LuaModState.Skipped;
            mod.Error = reason;
            LogAlways(mod.Name, "not started: " + reason);
            Show(mod.Name, $"Lua mod {mod.Name} not started: ", reason);
        }

        void Open(LuaMod mod)
        {
            mod.Sandbox = new LuaSandbox(mod.Source.Dir, new LuaLimits());
            mod.Saved = _saved.Table(mod.Name, mod.Sandbox);
            HpLibrary.Install(this, mod);
        }

        void ApplyReloads()
        {
            if (_depth > 1) return;
            if (Changes?.Invoke() is { Count: > 0 } changed)
                foreach (string name in changed) Reload(name);
            if (_reloads.Count == 0) return;
            var waiting = new SortedSet<int>(_reloads);
            _reloads.Clear();   // a reload asked for during these waits for the next Tick
            while (waiting.Count > 0)
            {
                int index = waiting.Min;
                waiting.Remove(index);
                bool skipped = _mods[index].State == LuaModState.Skipped;
                Replace(index);
                if (skipped == (_mods[index].State == LuaModState.Skipped)) continue;
                // Those that need it can start now, or cannot any more. They come later in the order.
                for (int i = index + 1; i < _mods.Length; i++)
                    if (_mods[i].Manifest?.Requires.Contains(_mods[index].Name, StringComparer.OrdinalIgnoreCase) == true) waiting.Add(i);
            }
        }

        void Replace(int index)
        {
            var old = _mods[index];
            StoreSaved(old);
            old.Retired = true;
            RemoveAll(old);
            old.DisposeIfDone();
            var mod = _mods[index] = new LuaMod(old.Source, _listeners) { Order = index };
            Load(mod);
            if (mod.State == LuaModState.Running) Log(mod.Name, "loaded again");
            if (_levelActive) RaiseLevelStart(mod, true);
            mod.Reported = mod.Sandbox?.Spent ?? default;
        }

        // ---- console ----

        string RunInConsole(string code)
        {
            string output = "";
            if (_console?.Sandbox is not { IsClosed: false })
            {
                if (_console != null) RemoveAll(_console);
                // A folder that does not exist: require finds nothing.
                _console = new LuaMod(new LuaModSource(ConsoleName, Path.Combine(Path.GetTempPath(), "no-lua-" + Guid.NewGuid().ToString("N"))), _listeners);
                _toString = null;
            }
            var console = _console;
            console.Running++;
            try
            {
                if (console.Sandbox == null) Open(console);
                var sandbox = console.Sandbox;
                _toString ??= (LuaFn)sandbox.RunString("return tostring", ConsoleName)[0];
                string expression = "return " + code;
                var results = sandbox.RunString(sandbox.Compiles(expression) ? expression : code, ConsoleName);
                output = string.Join("\t", results.Select(value => sandbox.Call(_toString, value) is [string text, ..]
                    ? text : throw new LuaScriptException(NotText, NotText)));
            }
            catch (LuaScriptException e) { output = e.Message; }
            finally { console.Leave(); }
            return output;
        }

        // ---- events and timers ----

        void RaiseLevelStart(LuaMod only, bool reloaded)
        {
            var level = new Dictionary<string, object> { ["name"] = _levelName, ["from_save"] = _fromSave, ["reloaded"] = reloaded };
            Run(Pick(c => c.Event == "level_start" && (only == null || c.Mod == only)), level);
        }

        /// <summary>
        /// The callbacks of one pass, mods in load order and then the console, or null if there are none. Picked before the first runs, so
        /// that one added during the pass waits for the next.
        /// </summary>
        List<LuaCallback> Pick(Func<LuaCallback, bool> wanted)
        {
            List<LuaCallback> picked = null;
            foreach (var mod in _mods) From(mod);
            if (_console != null) From(_console);
            return picked;

            void From(LuaMod mod)
            {
                foreach (var callback in mod.Callbacks)
                    if (wanted(callback)) (picked ??= new()).Add(callback);
            }
        }

        void Run(List<LuaCallback> pass, params object[] args) => Run(pass, false, args);

        void Run(List<LuaCallback> pass, bool evenAfterTravel, params object[] args)
        {
            if (pass == null) return;
            foreach (var callback in pass)
            {
                if (_travelled && !evenAfterTravel) return;
                if (!callback.Removed) Call(callback, args);
            }
        }

        void RunTimers()
        {
            var due = Pick(c => c.Event == null && c.Due <= Time + Epsilon);
            if (due == null) return;
            // Within a mod the earlier one first; OrderBy keeps the registration order of equal ones.
            foreach (var timer in due.GroupBy(c => c.Mod).SelectMany(mod => mod.OrderBy(c => c.Due)).ToArray())
            {
                if (_travelled) return;
                if (timer.Removed) continue;
                if (timer.Period == 0) timer.Mod.Remove(timer);
                else
                {
                    // Fires once however many periods have passed.
                    timer.Due += timer.Period;
                    if (timer.Due <= Time + Epsilon) timer.Due = Time + timer.Period;
                }
                Call(timer, Array.Empty<object>());
            }
        }

        void Call(LuaCallback callback, object[] args)
            => Guarded(callback.Mod, loading: false, () => callback.Mod.Sandbox.Call(callback.Function, Array.ConvertAll(args, callback.Mod.Objects.ToScript)));

        void RaiseForActor(string evt, object actor)
        {
            if (_actorEvents == MaxActorEvents) { _tooDeep = true; return; }
            _actorEvents++;
            try
            {
                Scope(() =>
                {
                    // A listener may destroy the actor: the next ones have nothing to hear about then.
                    foreach (var callback in Pick(c => c.Event == evt) ?? new())
                        if (CanRead(actor)) Run(new() { callback }, actor);
                });
            }
            finally { _actorEvents--; }
        }

        internal bool CanRead(object actor) => World.IsValid(actor) || _dying.Contains(actor);

        /// <summary>
        /// Runs a command of a mod. Errors that are not meant for scripts, which come from the engine, turn into a plain one:
        /// "ChestWood.Foo failed inside the game".
        /// </summary>
        internal T InGame<T>(LuaMod mod, string command, Func<T> action)
        {
            try { return action(); }
            catch (Exception e) when (e is not (CommandException or LuaScriptException))
            {
                string problem = e is GameFaultException ? e.Message : "failed inside the game";
                LogFault(mod, command, problem, e);
                throw new CommandException($"{command} {problem}");
            }
        }

        /// <summary>All of a fault the first time, one line the second time, then nothing: a script may repeat it without end.</summary>
        internal void LogFault(LuaMod mod, string command, string problem, Exception fault)
        {
            string text = $"{command} {problem}";
            int count = mod.CountFault(text);
            if (count == 1) Log(mod.Name, $"{text}: {fault}");
            else if (count == 2) Log(mod.Name, text + " again; this is not logged any more");
        }

        /// <summary>Runs a command that may make or destroy actors. It fails if their events went too deep.</summary>
        internal T Change<T>(string command, Func<T> action)
        {
            bool outer = _tooDeep;
            _tooDeep = false;
            bool tooDeep;
            T result;
            try { result = action(); }
            finally { (tooDeep, _tooDeep) = (_tooDeep, outer); }
            return tooDeep ? throw new CommandException(
                $"{command}: actor_spawned and actor_destroyed listeners caused each other more than {MaxActorEvents} levels deep") : result;
        }

        // ---- shared ----

        void Scope(Action action)
        {
            _depth++;
            try { action(); }
            finally
            {
                if (--_depth == 0) _travelled = false;
            }
        }

        /// <summary>A level start or end runs its listeners even from inside a call that has travelled.</summary>
        void LevelScope(Action action)
        {
            bool travelled = _travelled;
            _travelled = false;
            Scope(() =>
            {
                action();
                if (_depth > 1) _travelled |= travelled;
            });
        }

        /// <summary>
        /// Runs a script of a mod: main.lua (loading) or a callback. A script error ends here. blameless: whether an error is not the mod's own.
        /// Returns whether there was none.
        /// </summary>
        bool Guarded(LuaMod mod, bool loading, Action script, Func<bool> blameless = null)
        {
            mod.Running++;
            try
            {
                script();
                return true;
            }
            catch (LuaScriptException e)
            {
                if (e.IsLimit || blameless?.Invoke() != true) Fail(mod, e, loading);
                return false;
            }
            finally { mod.Leave(); }
        }

        /// <summary>Runs a hook of a mod and takes what it returns. Whether it did so without an error.</summary>
        internal bool RunHook(LuaMod mod, string command, Action script, Func<bool> blameless = null)
        {
            bool done = false;
            Scope(() => done = Guarded(mod, loading: false, () =>
            {
                try { InGame(mod, command, () => { script(); return true; }); }
                catch (CommandException e) { throw new LuaScriptException(e.Message, e.Message); }
            }, blameless));
            return done;
        }

        void Fail(LuaMod mod, LuaScriptException error, bool loading)
        {
            if (mod.Retired || mod.SwitchedOff)   // already reported: it failed in an inner call
            {
                Log(mod.Name, error.Trace, _errorLimit);
                return;
            }
            string who = mod == _console ? "Lua console callback" : $"Lua mod {mod.Name}";
            long now = _clock();
            bool atOnce = loading || error.IsLimit || mod.StopOnError, stops = atOnce || mod.CountError(now);
            if (stops) LogAlways(mod.Name, error.Trace);
            else Log(mod.Name, error.Trace, _errorLimit);
            if (atOnce) SwitchOff(mod, error, who + " stopped: ", loading);
            else
            {
                mod.Error = error.Message;
                if (stops) SwitchOff(mod, error, $"{who} switched off after {LuaMod.MaxErrors} errors in a minute: ");
                else if (mod.ShowsError(now)) Show(mod.Name, who + " error: ", Shown(error));
            }
        }

        /// <summary>Takes a mod's callbacks. The console only loses those, and may register again.</summary>
        void SwitchOff(LuaMod mod, LuaScriptException error, string prefix, bool loading = false)
        {
            RemoveAll(mod);
            if (mod == _console)
            {
                mod.SwitchedOff = true;
                mod.ClearErrors();
            }
            else
            {
                if (!loading) StoreSaved(mod);   // a main.lua that failed may have changed only a part
                mod.Saved = new LuaTable();   // the old one may be large
                mod.Retired = true;
                mod.State = LuaModState.Failed;
                mod.Error = error.Message;
            }
            Show(mod.Name, prefix, Shown(error));
        }

        /// <summary>The first line of an error.</summary>
        static string Shown(LuaScriptException error)
        {
            string line = error.Message.Split('\r', '\n')[0];
            return error.IsLimit && line.StartsWith("stopped: ", StringComparison.Ordinal) ? line.Substring("stopped: ".Length) : line;
        }

        /// <summary>One line on screen.</summary>
        void Show(string mod, string prefix, string line)
        {
            if (line.Length > MaxMessage) line = line.Substring(0, MaxMessage) + "...";
            try { World.Message(prefix + line); }
            catch (Exception e) { Log(mod, "could not show the message: " + e.Message); }
        }

        internal void Travel(string map)
        {
            World.Travel(map);
            _travelled = true;
        }

        /// <summary>A text of a mod or of the player as one line of the log, which it cannot leave.</summary>
        internal static string OneLine(string text) => string.Concat(text.Select(c => c != '\t' && (char.IsControl(c) || c is '\u2028' or '\u2029') ? ' ' : c));

        internal void Log(string mod, string text) => Log(mod, text, _limit);

        void Log(string mod, string text, LogLimit limit)
        {
            try { limit.Write($"[lua] [{mod}] ", text, _log); }
            catch (Exception) { }   // there is nowhere left to report it
        }

        /// <summary>For lines that a mod cannot cause often: they are never left out, only cut. HttpClientHost counts its own.</summary>
        void LogAlways(string mod, string text)
        {
            try { _log($"[lua] [{mod}] {LogLimit.Cut(text)}"); }
            catch (Exception) { }
        }
    }
}
