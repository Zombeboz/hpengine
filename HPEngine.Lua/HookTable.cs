using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using HP1.UEScript;
using global::Lua;

namespace HPEngine.Lua
{
    enum HookKind { Before, Instead, After }

    /// <summary>A function a mod put around one of the game.</summary>
    sealed class LuaHook : LuaCallback
    {
        public HookTable Table;
        public HookKind Kind;
        /// <summary>As the mod named them.</summary>
        public string Class, Name;
        /// <summary>Null while the class is not loaded.</summary>
        public IHookPoint Point;
        /// <summary>The log has said what there is to say about it.</summary>
        public bool Told;

        public string Command => "hp." + Kind.ToString().ToLowerInvariant();

        public override void OnRemoved() => Table.Remove(this);
    }

    /// <summary>
    /// The hooks of all mods, and the order in which they run: before hooks, instead hooks from the last to the first, the function itself, after
    /// hooks; within a kind mods in load order. Each function has one hook of the game (IHookPoints), only while a mod wants it.
    ///
    /// Whatever the hooks do, the function runs, unless an instead hook ended well without calling original. A hook that fails counts as one
    /// that is not there, except that a function that has run does not run again.
    /// </summary>
    sealed class HookTable
    {
        /// <summary>Hooks running inside each other, of all mods. More would take too much of the C# stack.</summary>
        const int MaxDepth = 32;
        const int MaxArguments = 255;

        readonly LuaHost _host;
        readonly IHookPoints _points;
        /// <summary>By function, in running order apart from the kind. The arrays are never changed: a call under way keeps the one it has.</summary>
        readonly Dictionary<object, LuaHook[]> _hooked = new(ReferenceEqualityComparer.Instance);
        readonly List<LuaHook> _waiting = new();
        bool _levelSeen;

        /// <summary>Hooks that have not returned yet, the mod of the outermost, and whether it was told that they are too many.</summary>
        int _running;
        LuaMod _starter;
        bool _tooDeepTold;

        public HookTable(LuaHost host, IHookPoints points) => (_host, _points) = (host, points);

        // ---- which hooks there are ----

        public double Add(LuaMod mod, HookKind kind, string cls, string name, LuaFn function)
        {
            var hook = new LuaHook { Table = this, Kind = kind, Event = "hook", Class = cls, Name = name, Function = function };
            hook.Point = Find(hook);
            double handle = mod.Register(hook);
            if (mod.Retired) return handle;
            if (hook.Point != null)
            {
                try { Attach(hook); }
                catch
                {
                    mod.Remove(hook);
                    throw;
                }
            }
            else
            {
                _waiting.Add(hook);
                if (_levelSeen) TellWaiting(hook);
            }
            return handle;
        }

        IHookPoint Find(LuaHook hook)
        {
            try { return _points.Find(hook.Class, hook.Name); }
            catch (CommandException e) { throw new CommandException($"{hook.Command}: {e.Message}"); }
        }

        void Attach(LuaHook hook)
        {
            object function = hook.Point.Function;
            if (!_hooked.TryGetValue(function, out var hooks))
            {
                hooks = Array.Empty<LuaHook>();
                _points.Set(hook.Point, self => IsWanted(function, self), (self, call) => Run(function, self, call));
            }
            int at = hooks.Length;
            while (at > 0 && (hooks[at - 1].Mod.Order, hooks[at - 1].Handle).CompareTo((hook.Mod.Order, hook.Handle)) > 0) at--;
            _hooked[function] = [.. hooks[..at], hook, .. hooks[at..]];
            if (hook.Point.Warning is { } warning && !hook.Told)
            {
                hook.Told = true;
                _host.Log(hook.Mod.Name, $"{hook.Command}: {warning}");
            }
        }

        public void Remove(LuaHook hook)
        {
            if (hook.Point == null) _waiting.Remove(hook);
            else Detach(hook);
        }

        void Detach(LuaHook hook)
        {
            object function = hook.Point.Function;
            if (!_hooked.TryGetValue(function, out var hooks)) return;   // it could not be set
            var rest = Array.FindAll(hooks, other => other != hook);
            if (rest.Length > 0) _hooked[function] = rest;
            else
            {
                _hooked.Remove(function);
                _points.Clear(hook.Point);
            }
        }

        /// <summary>Classes were loaded, or are gone with their level: then their hooks wait for them again.</summary>
        public void ClassesChanged()
        {
            foreach (var hook in _hooked.Values.SelectMany(hooks => hooks).Where(hook => !hook.Point.IsLoaded).ToArray())
            {
                Detach(hook);
                hook.Point = null;
                _waiting.Add(hook);
            }
            foreach (var hook in _waiting.ToArray())
            {
                if (hook.Removed) continue;   // its mod was switched off by the error of another
                try
                {
                    if (Find(hook) is not { } point) continue;
                    _waiting.Remove(hook);
                    hook.Point = point;
                    Attach(hook);
                }
                catch (Exception e)
                {
                    hook.Mod.Remove(hook);
                    _host.RunHook(hook.Mod, hook.Command, () => throw e);
                }
            }
        }

        /// <summary>From the first level on, a class that is not there is probably misspelt.</summary>
        public void LevelStarted()
        {
            _levelSeen = true;
            foreach (var hook in _waiting) TellWaiting(hook);
        }

        void TellWaiting(LuaHook hook)
        {
            if (hook.Told) return;
            hook.Told = true;
            string cls = hook.Class.Substring(hook.Class.IndexOf('.') + 1), close = HpLibrary.Closest(cls, _points.Classes);
            _host.Log(hook.Mod.Name, $"{hook.Command} waits for {HpLibrary.Short(hook.Class)}.{HpLibrary.Short(hook.Name)}: that class is not loaded"
                + (close == null || close.Equals(cls, StringComparison.OrdinalIgnoreCase) ? "" : $", did you mean '{close}'?"));
        }

        // ---- a call ----

        /// <summary>
        /// Asked for every call of the function, whatever its object: makes nothing. Without stack for hooks, as deep in a function that calls
        /// itself, only the function runs.
        /// </summary>
        bool IsWanted(object function, object self)
        {
            if (!_hooked.TryGetValue(function, out var hooks)) return false;
            foreach (var hook in hooks)
                if (hook.Point.Covers(self)) return RuntimeHelpers.TryEnsureSufficientExecutionStack();
            return false;
        }

        void Run(object function, object self, IHookCall call)
            => new HookedCall(this, Array.FindAll(_hooked[function], hook => hook.Point.Covers(self)), call).Run();

        /// <summary>Runs one hook. False if it failed or was one too many.</summary>
        bool Enter(LuaHook hook, Action script, Func<bool> blameless = null)
        {
            if (_running == MaxDepth)
            {
                if (_tooDeepTold) return false;
                _tooDeepTold = true;
                return _host.RunHook(_starter, hook.Command, () => throw new CommandException($"hooks caused each other more than {MaxDepth} levels deep, at {hook.Class}.{hook.Name}"));
            }
            if (_running++ == 0) (_starter, _tooDeepTold) = (hook.Mod, false);
            try { return _host.RunHook(hook.Mod, hook.Command, script, blameless); }
            finally { _running--; }
        }

        sealed class HookedCall
        {
            readonly HookTable _table;
            readonly LuaHook[] _hooks;
            readonly IHookCall _call;
            /// <summary>A mod made this call, so the function works for a mod.</summary>
            readonly bool _guarded = UEModGuard.Active;
            /// <summary>The mod that changed an argument last, or null: the same, and the run that the game wants is that mod's.</summary>
            LuaMod _changer;

            public HookedCall(HookTable table, LuaHook[] hooks, IHookCall call) => (_table, _hooks, _call) = (table, hooks, call);

            public void Run()
            {
                foreach (var hook in _hooks)
                    if (hook.Kind == HookKind.Before && !hook.Removed) _table.Enter(hook, () => Before(hook));
                Inside(_hooks.Length - 1, asker: null);
                foreach (var hook in _hooks)
                    if (hook.Kind == HookKind.After && !hook.Removed) _table.Enter(hook, () => TakeResult(hook, Call(hook, Result(hook)), keepsNil: true));
            }

            void Before(LuaHook hook)
            {
                if (Call(hook) is not [{ } given, ..]) return;
                if (given is not LuaTable table) throw new CommandException("hp.before: return nothing or a table of arguments");
                Replace(hook, hook.Mod.Sandbox.ToList("hp.before", table, MaxArguments));
            }

            /// <summary>The function itself. asker: the mod that wants it to run once more, or null for the run that the game wants.</summary>
            void Function(LuaMod asker)
            {
                using var guard = _guarded || _changer != null || asker != null ? UEModGuard.Enter() : UEModGuard.Lift();
                if (_changer == null || asker != null)   // a run asked for is the asker's, whoever changed the arguments: its script is running and pays, its original fails
                {
                    _call.Run(forMod: asker != null);
                    return;
                }
                bool ran = false;
                _table._host.RunHook(_changer, $"{_hooks[0].Class}.{_hooks[0].Name} with changed arguments",
                    () => _changer.Sandbox.RunCharged(() => { _call.Run(forMod: true); ran = true; }));
                if (!ran) _call.SetResult(null);
            }

            /// <summary>The instead hooks from this one down to the first, and inside them the function itself.</summary>
            void Inside(int at, LuaMod asker)
            {
                while (at >= 0 && (_hooks[at].Kind != HookKind.Instead || _hooks[at].Removed)) at--;
                if (at < 0)
                {
                    Function(asker);
                    return;
                }
                var hook = _hooks[at];
                var payer = MemoryGuard.Running;   // whoever pays for this call: the hook only stands in its way
                bool ran = false, ended = false;
                ExceptionDispatchInfo fault = null;

                object[] Original(object[] given)
                {
                    if (ended) throw new CommandException("original: the hook it belongs to has ended");
                    Replace(hook, given);
                    if (ran)
                    {
                        _table._host.InGame(hook.Mod, "original", () => { Inside(at - 1, hook.Mod); return true; });
                        fault = null;
                    }
                    else
                    {
                        ran = true;
                        try { MemoryGuard.Charge(payer, () => Inside(at - 1, asker)); }
                        catch (Exception e)
                        {
                            fault = ExceptionDispatchInfo.Capture(e);
                            throw;
                        }
                    }
                    var objects = hook.Mod.Objects;
                    return _call.Arguments.Where((_, i) => _call.IsOut(i)).Select(objects.ToScript).Prepend(Result(hook)).ToArray();
                }

                bool done = _table.Enter(hook, () =>
                {
                    object[] results;
                    try { results = Call(hook, new Func<object[], object[]>(Original)); }
                    finally { ended = true; }
                    TakeResult(hook, results, keepsNil: false);
                }, blameless: () => fault != null);
                if (done) return;
                if (!ran) Inside(at - 1, asker);
                else fault?.Throw();   // the function itself failed: that goes to its caller, as without hooks
            }

            /// <summary>Calls the script with self, what stands before the arguments, and those.</summary>
            object[] Call(LuaHook hook, params object[] first)
            {
                var objects = hook.Mod.Objects;
                return hook.Mod.Sandbox.Call(hook.Function, [objects.ToSelf(_call.Self), .. first, .. _call.Arguments.Select(objects.ToScript)]);
            }

            object Result(LuaHook hook) => hook.Mod.Objects.ToScript(_call.Result);

            void TakeResult(LuaHook hook, object[] results, bool keepsNil)
            {
                object given = results.FirstOrDefault();
                if (given == null && keepsNil || hook.Mod.Objects.IsSame(given, _call.Result)) return;
                _call.SetResult(hook.Mod.Objects.ToWorld(hook.Command, given));
            }

            /// <summary>Takes the arguments that a script gave. What it only passed on is not taken: it may be of a type scripts cannot write.</summary>
            void Replace(LuaHook hook, object[] given)
            {
                var (now, objects) = (_call.Arguments, hook.Mod.Objects);
                var changed = given.Select((value, i) => value == null || i < now.Count && objects.IsSame(value, now[i]) ? null : objects.ToWorld(hook.Command, value)).ToArray();
                if (Array.TrueForAll(changed, value => value == null)) return;
                _call.Replace(changed);
                _changer = hook.Mod;
            }
        }
    }
}
