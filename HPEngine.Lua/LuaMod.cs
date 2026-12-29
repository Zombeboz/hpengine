using System.Collections.Generic;
using global::Lua;

namespace HPEngine.Lua
{
    /// <summary>A mod folder with a main.lua. StopOnError: its first uncaught error switches it off.</summary>
    public sealed record LuaModSource(string Name, string Dir, bool StopOnError = false);

    /// <summary>Skipped: its mod.ini kept it from starting.</summary>
    public enum LuaModState { Running, Failed, Skipped }

    /// <summary>The player's mods, also those without Lua: the ones that are on, in order, and whether there is a folder of a name at all.</summary>
    public sealed record ModFolders(IReadOnlyList<string> Enabled, System.Func<string, bool> Exists);

    /// <summary>A function a mod registered: an event listener, a timer if Event is null, one that waits for a web reply, or a LuaHook.</summary>
    class LuaCallback
    {
        /// <summary>The Event of one that waits for a web reply. Not one of HpLibrary.Events, so nothing else raises it.</summary>
        public const string WebReply = "web reply";
        public LuaMod Mod;
        public double Handle;
        public string Event;
        public LuaFn Function;
        /// <summary>Level time at which a timer fires next, and the time between firings (0: fires once).</summary>
        public double Due, Period;
        /// <summary>Set on removal, for a pass that had already picked this callback up.</summary>
        public bool Removed;

        public virtual void OnRemoved() { }
    }

    /// <summary>How many callbacks of all mods wait for the two events that can come thousands of times.</summary>
    sealed class ActorListeners
    {
        public int Spawned, Destroyed;

        public void Count(LuaCallback callback, int by)
        {
            if (callback.Event == "actor_spawned") Spawned += by;
            else if (callback.Event == "actor_destroyed") Destroyed += by;
        }
    }

    /// <summary>One loading of a mod: its sandbox and what it registered. A reload makes a new one.</summary>
    sealed class LuaMod
    {
        public readonly LuaModSource Source;
        public LuaSandbox Sandbox;
        public ObjectLibrary Objects;
        /// <summary>hp.saved. The host stores a copy for a save, for the next loading of the mod, and when the mod stops.</summary>
        public LuaTable Saved = new();
        public LuaModState State;
        /// <summary>Why it does not run, or the last error that left it running.</summary>
        public string Error;
        /// <summary>Null if it could not be read.</summary>
        public ModManifest Manifest;
        /// <summary>Its place in the load order, which a reload keeps. The console comes last.</summary>
        public int Order = int.MaxValue;
        /// <summary>In registration order.</summary>
        public readonly List<LuaCallback> Callbacks = new();
        /// <summary>Failed or replaced: registers nothing more, and its sandbox is disposed once no script of it is running.</summary>
        public bool Retired;
        /// <summary>Calls into the sandbox that have not returned yet.</summary>
        public int Running;
        /// <summary>The time of the sandbox that ReportTime has seen, the slow ticks since its last line about this mod, the slowest of them, and when that line was.</summary>
        public System.TimeSpan Reported, Slowest;
        public int SlowTicks;
        public long? SlowTold;
        /// <summary>For the console, which is not retired: it lost its callbacks, and the calls that led there have not all returned.</summary>
        public bool SwitchedOff;
        /// <summary>The most callbacks and timers one mod may have at a time.</summary>
        public const int MaxCallbacks = 1000;
        /// <summary>This many uncaught errors in callbacks within the time below switch the mod off.</summary>
        public const int MaxErrors = 10;
        /// <summary>Milliseconds of real time: what errors are counted over, and the least time between two messages about them.</summary>
        const long ErrorWindow = 60_000;
        /// <summary>When the errors of the last window happened, oldest first.</summary>
        readonly Queue<long> _errors = new();
        long? _errorShown;
        /// <summary>How often each fault of a command was seen ("ChestWood.Foo failed inside the game"): 1, or 2 for more. A script chooses some of the names, so only this many.</summary>
        readonly Dictionary<string, int> _faults = new(System.StringComparer.OrdinalIgnoreCase);
        const int MaxFaults = 100;
        double _lastHandle;
        readonly ActorListeners _listeners;

        public LuaMod(LuaModSource source, ActorListeners listeners) { Source = source; _listeners = listeners; }

        public string Name => Source.Name;
        public bool StopOnError => Source.StopOnError || Manifest?.StopOnError == true;

        public double Register(string evt, LuaFn function, double due = 0, double period = 0)
        {
            return Register(new LuaCallback { Event = evt, Function = function, Due = due, Period = period });
        }

        public double Register(LuaCallback callback)
        {
            callback.Mod = this;
            callback.Handle = ++_lastHandle;
            if (Retired) return callback.Handle;
            Callbacks.Add(callback);
            _listeners.Count(callback, 1);
            return callback.Handle;
        }

        public void Remove(LuaCallback callback)
        {
            callback.Removed = true;
            if (!Callbacks.Remove(callback)) return;
            _listeners.Count(callback, -1);
            callback.OnRemoved();
        }

        public void Remove(double handle)
        {
            var callback = Callbacks.Find(c => c.Handle == handle);
            if (callback != null) Remove(callback);
        }

        public void RemoveTimers() => Callbacks.RemoveAll(c => c.Event == null && (c.Removed = true));

        public void RemoveAll()
        {
            foreach (var callback in Callbacks)
            {
                callback.Removed = true;
                _listeners.Count(callback, -1);
                callback.OnRemoved();
            }
            Callbacks.Clear();
        }

        /// <summary>Counts an uncaught error. Whether there have now been too many.</summary>
        public bool CountError(long now)
        {
            while (_errors.TryPeek(out long first) && now - first > ErrorWindow) _errors.Dequeue();
            _errors.Enqueue(now);
            return _errors.Count >= MaxErrors;
        }

        /// <summary>Counts a fault. 1: the first of its kind, 2: the second, 0: one more, or one of too many kinds. Those are not logged.</summary>
        public int CountFault(string fault)
        {
            int count = _faults.GetValueOrDefault(fault);
            if (count == 2 || count == 0 && _faults.Count == MaxFaults) return 0;
            return _faults[fault] = count + 1;
        }

        /// <summary>Whether an error that leaves the mod running may be shown now. If so, it counts as shown.</summary>
        public bool ShowsError(long now)
        {
            if (now - _errorShown < ErrorWindow) return false;
            _errorShown = now;
            return true;
        }

        public void ClearErrors() => _errors.Clear();

        /// <summary>To call when a call into the sandbox returns.</summary>
        public void Leave()
        {
            if (--Running > 0) return;
            SwitchedOff = false;
            DisposeIfDone();
        }

        public void DisposeIfDone()
        {
            if (Retired && Running == 0) Sandbox?.Dispose();
        }
    }
}
