using System;
using System.Collections.Generic;
using System.Linq;
using HP1.Core;
using HP1.UEScript;
using UELib.Core;
using UELib.Flags;

namespace HPEngine.Lua
{
    /// <summary>The functions of the running game, hooked through UEScriptHooks.</summary>
    public sealed class GameHooks : IHookPoints
    {
        readonly GameWorld _world;
        readonly UEInterpreter _interp;

        public GameHooks(GameWorld world, UEInterpreter interp) => (_world, _interp) = (world, interp);

        public IEnumerable<string> Classes => GameWorld.ClassNames;

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // ---- names ----

        static IEnumerable<UClass> Chain(UClass cls)
        {
            for (var c = cls; c != null; c = UEClassRegistry.Shared.CanonicalSuper(c)) yield return c;
        }

        static IEnumerable<UState> StatesOf(UClass cls) => cls.EnumerateFields<UState>().Where(state => state is not UClass);

        static UState StateOf(UClass cls, string name) => Chain(cls).SelectMany(StatesOf).FirstOrDefault(state => Same(state.Name.ToString(), name));

        /// <summary>A state and those it continues: of its own class or, under the same name, of a parent class, which may be in another package.</summary>
        static IEnumerable<UState> Chain(UState state)
        {
            for (var s = state; s != null;)
            {
                yield return s;
                if (s.Super is not UState super || super is UClass) yield break;
                var owner = super.Outer as UClass;
                if (owner != null && UEClassRegistry.IsImportStub(owner)) owner = UEClassRegistry.Shared.FindForStub(owner) ?? owner;
                s = owner == null ? super : StatesOf(owner).FirstOrDefault(o => Same(o.Name.ToString(), super.Name.ToString())) ?? super;
            }
        }

        static bool IsUnhookable(UClass cls) => Array.Exists(CallPolicy.Unhookable, name => UEInterpreter.ClassIsA(cls, name));

        static UFunction FunctionOf(IEnumerable<UStruct> places, string name)
            => places.SelectMany(place => place.EnumerateFields<UFunction>()).FirstOrDefault(fn => Same(fn.Name.ToString(), name));

        static IEnumerable<string> FunctionNames(IEnumerable<UStruct> places) => places.SelectMany(place => place.EnumerateFields<UFunction>()).Select(fn => fn.Name.ToString());

        // The walks above and not those of the interpreter: they remember what they did not find, and here not all packages may be loaded.
        public IHookPoint Find(string name, string function)
        {
            if (GameWorld.FindClass(name) is not { } cls || Chain(cls).Any(UEClassRegistry.IsImportStub)) return null;
            if (IsUnhookable(cls)) throw new CommandException($"{cls.Name} is a part of the game's console, menus and text boxes, and those cannot be hooked");
            var parts = function.Split('.');
            if (parts.Length > 2) throw new CommandException($"'{HpLibrary.Short(function)}' is not 'Function' or 'State.Function'");
            string wanted = parts[^1], shown = HpLibrary.Short(wanted);
            UState state = null;
            UFunction fn;
            if (parts.Length == 2)
            {
                state = StateOf(cls, parts[0]) ?? throw new UnknownNameException($"{cls.Name} has no state '{HpLibrary.Short(parts[0])}'", parts[0],
                    Chain(cls).SelectMany(StatesOf).Select(s => s.Name.ToString()));
                fn = FunctionOf(Chain(state), wanted) ?? throw new UnknownNameException(
                    $"state {state.Name} of {cls.Name} has no function '{shown}' (the code of a state cannot be hooked)", wanted, FunctionNames(Chain(state)));
            }
            else
            {
                fn = FunctionOf(Chain(cls), wanted);
                if (fn == null && StateOf(cls, wanted) is { } code)
                    throw new CommandException($"{code.Name} is a state of {cls.Name}: the code of a state cannot be hooked, only its functions, as '{code.Name}.Function'");
                if (fn == null && Chain(cls).SelectMany(StatesOf).FirstOrDefault(s => FunctionOf(new[] { s }, wanted) != null) is { } only)
                    throw new CommandException($"{cls.Name} has {shown} only in a state: use '{only.Name}.{shown}'");
                if (fn == null) throw new UnknownNameException($"{cls.Name} has no function '{shown}'", wanted, FunctionNames(Chain(cls)));
            }
            if (fn.FunctionFlags.HasFlag(FunctionFlag.Native))
                throw new CommandException($"{fn.Outer.Name}.{fn.Name} is a function of the engine and cannot be hooked");
            return new Point(this, cls, state, fn);
        }

        public void Set(IHookPoint point, Func<object, bool> wanted, Action<object, IHookCall> hook)
        {
            var p = (Point)point;
            UEScriptHooks.Set(p.Function, (_, self, _, args, original) =>
            {
                var call = new Call(this, p, self, args, original);
                hook(self, call);
                return call.Value;
            }, wanted);
        }

        public void Clear(IHookPoint point) => UEScriptHooks.Clear(((Point)point).Function);

        sealed class Point : IHookPoint
        {
            readonly GameHooks _hooks;
            readonly UClass _class;
            readonly UState _state;
            public readonly UFunction Function;
            public readonly List<UProperty> Parameters;
            public readonly UProperty Result;
            /// <summary>Whether the state named only continues the one that has the function, so that others may have it too.</summary>
            readonly bool _otherState;
            /// <summary>Named is a class above actors, so that also what cannot be hooked may have come from it.</summary>
            readonly bool _aboveActors;

            public Point(GameHooks hooks, UClass cls, UState state, UFunction function)
            {
                (_hooks, _class, _state, Function) = (hooks, cls, state, function);
                _aboveActors = !UEInterpreter.ClassIsA(cls, "Actor");
                (Parameters, Result) = GameWorld.ParametersOf(function);
                _otherState = state != null && !Same(state.Name.ToString(), function.Outer.Name.ToString());
                // The engine asks the class whether it has a body for this event, and does not call an empty one that is only inherited.
                string name = function.Name.ToString();
                if (state == null && UEInterpreter.ClassIsA(cls, "Actor")
                    && !UEInterpreter.IsProbing(new UEObject { StateFrame = new UEFrame { ProbeMask = cls.ProbeMask } }, name))
                    Warning = $"the game calls {name} only on actors whose class has its own; this hook runs when that one calls Super"
                        + (Same(name, "Tick") ? ". hp.on(\"tick\", ...) is called every tick" : "");
            }

            object IHookPoint.Function => Function;
            public string Warning { get; }
            public bool IsLoaded => UEClassRegistry.Shared.Packages.Contains(_class.Package);

            public bool Covers(object of)
            {
                var self = (UEObject)of;
                if (self?.Class == null) return ReferenceEquals(Function.Outer, _class);
                return UEClassRegistry.Shared.IsChildOfClass(self.Class, _class) && !(_aboveActors && IsUnhookable(self.Class))
                    && (!_otherState || Chain(_hooks._interp.StateNodeOf(self)).Any(state => Same(state.Name.ToString(), _state.Name.ToString())));
            }
        }

        // ---- a call ----

        sealed class Call : IHookCall
        {
            readonly GameHooks _hooks;
            readonly Point _point;
            readonly UEObject _self;
            /// <summary>The seam's own: a new value here is the function's, and that of an out parameter the caller's.</summary>
            readonly object[] _args;
            readonly Func<object> _original;
            object[] _arguments;

            /// <summary>The result as the engine has it.</summary>
            public object Value { get; private set; }

            public Call(GameHooks hooks, Point point, UEObject self, object[] args, Func<object> original)
                => (_hooks, _point, _self, _args, _original) = (hooks, point, self, args, original);

            public object Self => GameValues.IsActor(_self) ? _self : GameValues.ReadObject(_self);

            public IReadOnlyList<object> Arguments => _arguments ??= Enumerable.Range(0, _point.Parameters.Count).Select(Read).ToArray();

            /// <summary>Null also for what Lua cannot read.</summary>
            object Read(int i)
            {
                try { return GameValues.Read(_point.Parameters[i], i < _args.Length ? _args[i] : null); }
                catch (CommandException) { return null; }
            }

            public bool IsOut(int argument) => _point.Parameters[argument].PropertyFlags.HasFlag(PropertyFlag.OutParm);

            string Name => $"{_self?.Class?.Name ?? _point.Function.Outer.Name.ToString()}.{_point.Function.Name}";

            public void Replace(IReadOnlyList<object> arguments)
            {
                var parameters = _point.Parameters;
                var written = new object[arguments.Count];
                for (int i = 0; i < written.Length; i++)
                {
                    if (arguments[i] == null) continue;
                    if (i >= parameters.Count) throw new CommandException($"{Name} takes {parameters.Count} arguments, got {arguments.Count}");
                    string what = $"{Name}: argument {i + 1}, {parameters[i].Name}";
                    if (i >= _args.Length) throw new CommandException($"{what}, was left out by the caller and cannot be set");
                    written[i] = GameValues.Write(what, parameters[i], arguments[i]);
                }
                _ = Arguments;
                for (int i = 0; i < written.Length; i++)
                    if (arguments[i] != null)
                    {
                        _args[i] = written[i];
                        _arguments[i] = Read(i);
                    }
            }

            public object Result
            {
                get
                {
                    try { return _point.Result == null ? null : GameValues.Read(_point.Result, Value); }
                    catch (CommandException) { return null; }
                }
            }

            public void SetResult(object value)
            {
                if (value == null) Value = null;
                else if (_point.Result == null) throw new CommandException($"{Name} has no result");
                else Value = GameValues.Write($"the result of {Name}", _point.Result, value);
            }

            public void Run(bool forMod)
            {
                Value = forMod ? _hooks._world.Scripted(_original) : _original();
                for (int i = 0; _arguments != null && i < _arguments.Length; i++)
                    if (IsOut(i)) _arguments[i] = Read(i);
            }
        }
    }
}
