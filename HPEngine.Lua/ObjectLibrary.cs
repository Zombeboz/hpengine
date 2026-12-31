using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using global::Lua;

namespace HPEngine.Lua
{
    /// <summary>
    /// Actors, other game objects, vec and rot as one mod sees them, and the change of values between the game (see IGameWorld) and Lua.
    /// </summary>
    sealed class ObjectLibrary
    {
        /// <summary>The longest list a script may give to the game: no array of the game is longer.</summary>
        const int MaxList = 2048;

        readonly LuaHost _host;
        readonly LuaMod _mod;
        readonly LuaSandbox _sandbox;
        readonly LuaTable _actorType, _objectType, _vecType, _rotType;
        readonly Dictionary<string, LuaFn> _methods = new();
        internal IEnumerable<string> MethodNames => _methods.Keys;
        readonly LuaFn _length;
        /// <summary>One wrapper per actor and level, so that == and table keys work. Holds nothing by itself.</summary>
        readonly ConditionalWeakTable<object, ActorProxy> _actors = new();
        readonly Dictionary<object, ObjectProxy> _objects = new();

        public ObjectLibrary(LuaHost host, LuaMod mod)
        {
            _host = host;
            _mod = mod;
            var sandbox = _sandbox = mod.Sandbox;
            _actorType = sandbox.NewMetatable("actor", ("__index", a => One(Read((ActorProxy)a[0], a[1]))), ("__newindex", a => { Write((ActorProxy)a[0], a); return null; }
            ),
                ("__tostring", a => One(Text((ActorProxy)a[0]))));
            _objectType = sandbox.NewMetatable("object", ("__index", a => One(Read((ObjectProxy)a[0], a[1]))),
                ("__newindex", a => throw new CommandException($"Lua cannot change a {((ObjectProxy)a[0]).Class}")),
                ("__tostring", a => One(((ObjectProxy)a[0]).Class + " " + ((ObjectProxy)a[0]).Path)));
            _vecType = sandbox.NewMetatable("vec", Arithmetic());
            _rotType = sandbox.NewMetatable("rot", Arithmetic());
            _length = sandbox.NewFunction(a => a is [VecValue v, ..] ? One(Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z)) : throw new CommandException("length: call it as v:length()"));
            AddMethods();
            sandbox.SetGlobal("vec", Constructor("vec", new[] { "x", "y", "z" }, Vec));
            sandbox.SetGlobal("rot", Constructor("rot", new[] { "pitch", "yaw", "roll" }, Rot));
        }

        static object[] One(object value) => new[] { value };
        static object[] None => Array.Empty<object>();

        /// <summary>From now on every wrapper made so far is dead, and holds nothing of the level.</summary>
        public void EndLevel()
        {
            foreach (var (_, proxy) in _actors) proxy.Target = null;
            _actors.Clear();
            foreach (var proxy in _objects.Values) proxy.Target = null;
            _objects.Clear();
        }

        // ---- values from and to the game ----

        public object ToScript(object value) => value switch
        {
            null or bool or string or double or float or int or byte => value,
            Vector3 v => Vec(v.X, v.Y, v.Z),
            Rotation r => Rot(r.Pitch, r.Yaw, r.Roll),
            object[] items => Array.ConvertAll(items, ToScript),
            IDictionary<string, object> members => members.ToDictionary(m => m.Key, m => ToScript(m.Value)),
            NamedObject named => ToScript(named),
            _ => ToActor(value),
        };

        /// <summary>The object a hooked function runs for. Unlike everywhere else it may be destroyed: the hooks of that call still get it.</summary>
        public object ToSelf(object self) => self is null or NamedObject ? ToScript(self) : Wrap(self);

        /// <summary>Whether a value of a script is what ToScript made of this one. A list or struct is if it still has the same in it.</summary>
        public bool IsSame(object given, object value)
        {
            switch (given)
            {
                case ActorProxy actor: return ReferenceEquals(actor.Target, value);
                case ObjectProxy other: return value is NamedObject named && other.Target?.Identity.Equals(named.Identity) == true;
                case VecValue v: return value is Vector3 vector && (v.X, v.Y, v.Z).Equals((vector.X, vector.Y, vector.Z));
                case RotValue r: return value is Rotation rotation && new Rotation(r.Pitch, r.Yaw, r.Roll) == rotation;
                case double number: return value is double or float or int or byte && number.Equals(Convert.ToDouble(value));
                case LuaTable table:
                    var parts = value switch
                    {
                        object[] items => items.Select((item, i) => (Key: (object)(i + 1.0), item)).Where(part => part.item != null).ToDictionary(part => part.Key, part => part.item),
                        IDictionary<string, object> members => members.Where(m => m.Value != null).ToDictionary(m => (object)m.Key, m => m.Value),
                        _ => null,
                    };
                    return parts != null && _sandbox.Fields(table).All(field => parts.Remove(field.Key, out var part) && IsSame(field.Value, part)) && parts.Count == 0;
                default: return Equals(given, value);
            }
        }

        public object[] ToList(IEnumerable<object> actors) => actors.Select(ToScript).ToArray();

        /// <summary>Null for one that is destroyed: the game may keep a reference to it for a while.</summary>
        ActorProxy ToActor(object actor) => _host.CanRead(actor) ? Wrap(actor) : null;

        ActorProxy Wrap(object actor)
        {
            if (!_actors.TryGetValue(actor, out var proxy))
                _actors.Add(actor, proxy = new ActorProxy(_sandbox, _actorType, actor, _host.World.ClassOf(actor), _host.World.NameOf(actor)));
            return proxy;
        }

        ObjectProxy ToScript(NamedObject named)
            => _objects.TryGetValue(named.Identity, out var proxy) ? proxy : _objects[named.Identity] = new ObjectProxy(_sandbox, _objectType, named);

        /// <summary>what: the start of an error message about the value.</summary>
        public object ToWorld(string what, object value, bool inList = false) => value switch
        {
            null or bool or string or double => value,
            VecValue v => v.ToWorld() ?? throw new CommandException($"{what}: the vec has a number that is not finite"),
            RotValue r => r.ToWorld() ?? throw new CommandException($"{what}: the rot has a number that is not finite"),
            ActorProxy actor => Live(actor),
            ObjectProxy named => named.Target ?? throw new CommandException($"this {named.Class} is from a level that has ended"),
            LuaTable when inList => throw new CommandException($"{what}: a list cannot hold a table"),
            LuaTable table => Array.ConvertAll(_sandbox.ToList(what, table, MaxList), item => ToWorld(what, item, inList: true)),
            _ => throw new CommandException($"{what}: a {Kind(value)} cannot be given to the game"),
        };

        static string Kind(object value) => value switch
        {
            null => "nil",
            bool => "boolean",
            double => "number",
            string => "string",
            VecValue => "vec",
            RotValue => "rot",
            ActorProxy or ObjectProxy => "game object",
            LuaTable => "table",
            _ => "function",
        };

        // ---- actors ----

        /// <summary>The actor, if it still exists.</summary>
        object Live(ActorProxy proxy, bool toRead = false)
            => proxy.Target is { } actor && (toRead ? _host.CanRead(actor) : _host.World.IsValid(actor)) ? actor : throw new CommandException($"this {proxy.Class} no longer exists");

        string Text(ActorProxy proxy) => proxy.Name + (proxy.Target is { } actor && _host.CanRead(actor) ? "" : " (gone)");

        static string PropertyName(object key) => key switch
        {
            string name => name,
            double number => number.ToString("G14", CultureInfo.InvariantCulture),
            _ => throw new CommandException($"a property name must be a string, got a {Kind(key)}"),
        };

        object Read(ActorProxy proxy, object key)
        {
            string name = PropertyName(key);
            if (_methods.TryGetValue(name, out var method)) return method;
            return _host.InGame(_mod, Member(proxy, name), () =>
            {
                try { return ToScript(_host.World.Get(Live(proxy, toRead: true), name)); }
                catch (UnknownNameException e) { throw new UnknownNameException(e.Problem, e.Name, e.Known.Concat(_methods.Keys)); }
            });
        }

        static string Member(ActorProxy proxy, string name) => $"{proxy.Class}.{HpLibrary.Short(name)}";

        void Write(ActorProxy proxy, object[] args)
        {
            string name = PropertyName(args[1]), what = Member(proxy, name);
            _host.InGame(_mod, what, () => { Write(proxy, name, what, args); return true; });
        }

        void Write(ActorProxy proxy, string name, string what, object[] args)
        {
            var actor = Live(proxy);
            var given = new HpLibrary.Arguments(what, args);
            // The move functions of the game, so that collision and touching stay right.
            if (name.Equals("Location", StringComparison.OrdinalIgnoreCase))
            {
                var position = given.Position(2);
                if (!_host.Change(what, () => _host.World.MoveTo(actor, position)))
                    throw new CommandException($"the game refused to move {proxy.Class} there; a:move_to(pos) returns false instead");
            }
            else if (name.Equals("Rotation", StringComparison.OrdinalIgnoreCase))
            {
                var rotation = given.Rotation(2);
                if (!_host.Change(what, () => _host.World.TurnTo(actor, rotation)))
                    throw new CommandException($"the game refused to turn {proxy.Class} that way; a:turn_to(rot) returns false instead");
            }
            else _host.World.Set(actor, name, ToWorld(what, args[2]));
        }

        void AddMethods()
        {
            var world = _host.World;

            void AddRaw(string name, Func<ActorProxy, HpLibrary.Arguments, object[]> method) => _methods[name] = _sandbox.NewFunction(args => args.FirstOrDefault() switch
            {
                ActorProxy proxy => _host.InGame(_mod, $"{proxy.Class}.{name}", () => method(proxy, new HpLibrary.Arguments(name, args.Skip(1).ToArray()))),
                ObjectProxy other => throw new CommandException($"a {other.Class} is not an actor"),
                _ => throw new CommandException($"{name}: call it as actor:{name}(...)"),
            });
            // A method that may lead to actors being made or destroyed.
            void Add(string name, Func<ActorProxy, object, HpLibrary.Arguments, object[]> method) => AddRaw(name, (proxy, args) =>
            {
                var actor = Live(proxy);
                return _host.Change(name, () => method(proxy, actor, args));
            });

            AddRaw("is_valid", (proxy, _) => One(proxy.Target is { } actor && world.IsValid(actor)));
            AddRaw("is_a", (proxy, args) => One(world.IsA(Live(proxy, toRead: true), args.Text(0, "class"))));
            Add("move_to", (_, actor, args) => One(world.MoveTo(actor, args.Position(0))));
            Add("turn_to", (_, actor, args) => One(world.TurnTo(actor, args.Rotation(0))));
            Add("destroy", (_, actor, _) => { world.Destroy(actor); return None; });
            // The function is the command that a fault is reported for.
            object Call(ActorProxy proxy, object actor, string function, object[] args)
                => _host.InGame(_mod, Member(proxy, function), () => ToScript(world.Call(actor, function, args)));
            Add("call", (proxy, actor, args) => One(Call(proxy, actor, args.Text(0, "function name"), Array.ConvertAll(args.From(1), value => ToWorld("call", value)))));
            // Actor.Trigger(Other, EventInstigator): as if the player had set it off.
            Add("trigger", (proxy, actor, _) => { Call(proxy, actor, "Trigger", new[] { world.Player, world.Player }); return None; });
        }

        // ---- other objects ----

        static object Read(ObjectProxy proxy, object key) => (key as string)?.ToLowerInvariant() switch
        {
            "name" => proxy.Name,
            "class" => proxy.Class,
            "path" => proxy.Path,
            _ => throw new CommandException($"a {proxy.Class} has only name, class and path"),
        };

        // ---- vec and rot ----

        VecValue Vec(double x, double y, double z) => new(_sandbox, _vecType, x, y, z);
        RotValue Rot(double pitch, double yaw, double roll) => new(_sandbox, _rotType, pitch, yaw, roll);

        static Func<object[], object[]> Constructor(string name, string[] parts, Func<double, double, double, ScriptValue> make) => args =>
        {
            var given = new HpLibrary.Arguments(name, args);
            double Part(int i) => i < args.Length && args[i] is double d ? d : throw given.Bad($"{parts[i]} must be a number");
            return One(make(Part(0), Part(1), Part(2)));
        };

        /// <summary>The events of vec and rot.</summary>
        (string, Func<object[], object[]>)[] Arithmetic() => new (string, Func<object[], object[]>)[]
        {
            ("__index", a => One(a is [VecValue, string name] && name.Equals("length", StringComparison.OrdinalIgnoreCase) ? _length : Part(a[0], a[1]))),
            // Read-only: a.Location.z = 100 would change a copy, and seem to do nothing.
            ("__newindex", a => throw new CommandException(a[0] is VecValue ? "a vec cannot be changed; make a new one, for example a.Location = vec(x, y, z)"
                : "a rot cannot be changed; make a new one, for example a.Rotation = rot(pitch, yaw, roll)")),
            ("__add", a => One(Combine("add", a[0], a[1], (l, r) => l + r))),
            ("__sub", a => One(Combine("subtract", a[0], a[1], (l, r) => l - r))),
            ("__mul", a => One(a[1] is double r && Scale(a[0], r) is { } left ? left : a[0] is double l && Scale(a[1], l) is { } right ? right : throw Cannot("multiply", a[0], a[1]))),
            ("__unm", a => One(Scale(a[0], -1))),
            ("__eq", a => One((a[0], a[1]) switch
            {
                (VecValue l, VecValue r) => l.X == r.X && l.Y == r.Y && l.Z == r.Z,
                (RotValue l, RotValue r) => l.Pitch == r.Pitch && l.Yaw == r.Yaw && l.Roll == r.Roll,
                _ => false,
            })),
            ("__tostring", a => One(a[0].ToString())),
        };

        static CommandException Cannot(string verb, object left, object right) => new($"cannot {verb} a {Kind(left)} and a {Kind(right)}");

        ScriptValue Combine(string verb, object left, object right, Func<double, double, double> of) => (left, right) switch
        {
            (VecValue l, VecValue r) => Vec(of(l.X, r.X), of(l.Y, r.Y), of(l.Z, r.Z)),
            (RotValue l, RotValue r) => Rot(of(l.Pitch, r.Pitch), of(l.Yaw, r.Yaw), of(l.Roll, r.Roll)),
            _ => throw Cannot(verb, left, right),
        };

        ScriptValue Scale(object value, double by) => value switch
        {
            VecValue v => Vec(v.X * by, v.Y * by, v.Z * by),
            RotValue r => Rot(r.Pitch * by, r.Yaw * by, r.Roll * by),
            _ => null,
        };

        static double Part(object value, object key) => (value, (key as string)?.ToLowerInvariant()) switch
        {
            (VecValue v, "x") => v.X,
            (VecValue v, "y") => v.Y,
            (VecValue v, "z") => v.Z,
            (RotValue r, "pitch") => r.Pitch,
            (RotValue r, "yaw") => r.Yaw,
            (RotValue r, "roll") => r.Roll,
            _ => throw new CommandException(value is VecValue ? "a vec has only x, y, z and length" : "a rot has only pitch, yaw and roll"),
        };
    }
}
