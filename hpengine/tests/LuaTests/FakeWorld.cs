// The game as the host tests see it: a few classes and actors in memory, and a record of what scripts asked for.
using System.Numerics;
using HPEngine.Lua;

sealed class FakeActor
{
    public string Class, Name;
    public bool Alive = true;
    public readonly Dictionary<string, object> Props = new(StringComparer.OrdinalIgnoreCase);
}

sealed class FakeWorld : IGameWorld
{
    public readonly List<string> Messages = new(), Travels = new();
    public string Game => "HP2";
    public int Loads;
    public void ModLoaded() => Loads++;
    /// <summary>Runs inside Message and Travel, that is, in the middle of whatever called them.</summary>
    public Action<string> OnMessage, OnTravel;

    static readonly Dictionary<string, string> Parents = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Actor"] = null, ["ChestBronze"] = "Actor", ["ChestWood"] = "ChestBronze", ["Jellybean"] = "Actor", ["LevelInfo"] = "Actor", ["harry"] = "Actor",
    };

    public readonly List<FakeActor> Actors = new();
    /// <summary>What was asked for, in order: "MoveTo ChestWood0 1,2,3".</summary>
    public readonly List<string> Calls = new();
    /// <summary>Whether MoveTo, TurnTo and Spawn refuse.</summary>
    public bool Blocked;
    /// <summary>What Get, Set, Spawn, MoveTo and Call throw, as a fault inside the game.</summary>
    public Exception Broken;
    void MayBreak() { if (Broken != null) throw Broken; }
    /// <summary>Told about an actor as the game does it: after Spawn has made it, and when Destroy has marked it.</summary>
    public Action<object> OnSpawned, OnDestroyed;

    public object Player { get; private set; }
    public object Level { get; }
    public string LevelName { get; set; } = "Entryhall_hub";

    public FakeWorld()
    {
        Level = Add("LevelInfo", "LevelInfo0", default);
        Player = Add("harry", "Harry0", new Vector3(100, 0, 0));
        for (int i = 0; i < 3; i++) Add("ChestWood", "ChestWood" + i, new Vector3(10 * i, 2, 3));
    }

    public FakeActor Add(string cls, string name, Vector3 at)
    {
        var actor = new FakeActor { Class = cls, Name = name };
        actor.Props["Name"] = name;
        actor.Props["Location"] = at;
        actor.Props["Rotation"] = new Rotation(0, 90, 0);
        actor.Props["bHidden"] = false;
        actor.Props["Count"] = 3;
        actor.Props["Owner"] = null;
        actor.Props["Skin"] = new NamedObject("Texture", "wood", "Art.wood", "the texture", "wood");
        actor.Props["Beans"] = new object[] { 1, null, 3 };
        actor.Props["Tint"] = new Dictionary<string, object> { ["R"] = (byte)255 };
        Actors.Add(actor);
        return actor;
    }

    public FakeActor this[string name] => Actors.Single(a => a.Name == name);

    /// <summary>Everything in the level is gone, as after a change of level: the actors stay alive.</summary>
    public void Clear() { Actors.Clear(); Player = null; }

    static string Class(string name)
        => Parents.Keys.FirstOrDefault(c => c.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw new UnknownNameException($"unknown class '{name}'", name, Parents.Keys);

    static bool Is(object actor, string cls)
    {
        for (string c = ((FakeActor)actor).Class; c != null; c = Parents[c])
            if (c == cls) return true;
        return false;
    }

    static string Text(Vector3 v) => FormattableString.Invariant($"{v.X},{v.Y},{v.Z}");

    public void Message(string text) { Messages.Add(text); OnMessage?.Invoke(text); }
    public void Travel(string map) { Travels.Add(map); OnTravel?.Invoke(map); }

    public string ClassOf(object actor) => ((FakeActor)actor).Class;
    public string NameOf(object actor) => ((FakeActor)actor).Name;
    public object Find(string name) => Actors.Find(a => a.Alive && a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<object> All(string cls)
    {
        string wanted = Class(cls);
        return Actors.Where(a => a.Alive && Is(a, wanted)).ToArray();
    }

    public IEnumerable<object> Near(Vector3 pos, float radius, string cls)
        => All(cls).Where(a => Vector3.Distance((Vector3)((FakeActor)a).Props["Location"], pos) <= radius);

    public object Spawn(string cls, Vector3 pos, Rotation rot)
    {
        MayBreak();
        string wanted = Class(cls);
        Calls.Add($"Spawn {wanted} {Text(pos)} {FormattableString.Invariant($"{rot.Pitch},{rot.Yaw},{rot.Roll}")}");
        if (Blocked) return null;
        var actor = Add(wanted, wanted + Actors.Count(a => a.Class == wanted), pos);
        actor.Props["Rotation"] = rot;
        OnSpawned?.Invoke(actor);
        return actor;
    }

    string Key(object actor, string prop)
    {
        var props = ((FakeActor)actor).Props;
        return props.ContainsKey(prop) ? prop : throw new UnknownNameException($"{ClassOf(actor)} has no property '{prop}'", prop, props.Keys);
    }

    public object Get(object actor, string prop)
    {
        MayBreak();
        return ((FakeActor)actor).Props[Key(actor, prop)];
    }

    public void Set(object actor, string prop, object value)
    {
        MayBreak();
        Calls.Add("Set " + prop);
        ((FakeActor)actor).Props[Key(actor, prop)] = value;
    }

    public bool MoveTo(object actor, Vector3 pos)
    {
        MayBreak();
        Calls.Add($"MoveTo {NameOf(actor)} {Text(pos)}");
        if (!Blocked) ((FakeActor)actor).Props["Location"] = pos;
        return !Blocked;
    }

    public bool TurnTo(object actor, Rotation rot)
    {
        Calls.Add(FormattableString.Invariant($"TurnTo {NameOf(actor)} {rot.Pitch},{rot.Yaw},{rot.Roll}"));
        if (!Blocked) ((FakeActor)actor).Props["Rotation"] = rot;
        return !Blocked;
    }

    public void Destroy(object actor)
    {
        ((FakeActor)actor).Alive = false;
        OnDestroyed?.Invoke(actor);
    }

    /// <summary>The arguments given to Call last, and what it answers.</summary>
    public object[] Args;
    public object Answer;
    /// <summary>Runs inside Call, and answers instead of Answer.</summary>
    public Func<object, string, object> OnCall;

    public object Call(object actor, string function, object[] args)
    {
        MayBreak();
        Calls.Add($"Call {NameOf(actor)} {function}");
        Args = args;
        return OnCall != null ? OnCall(actor, function) : Answer;
    }

    public bool IsA(object actor, string cls) => Is(actor, Class(cls));
    public bool IsValid(object actor) => ((FakeActor)actor).Alive;
    public string Console(string command)
    {
        Calls.Add("Console " + command);
        return "output of " + command;
    }
}

/// <summary>Functions of the game, and Run in place of a script that calls one.</summary>
sealed class FakeHooks : IHookPoints
{
    public sealed class Function
    {
        public string Class, Name;
        /// <summary>The argument that is an out parameter, or -1.</summary>
        public int Out = -1;
        /// <summary>The function itself: its arguments, which it may change, and its result.</summary>
        public Func<object[], object> Body;
        public bool Loaded = true;
        /// <summary>Set throws for it.</summary>
        public bool Refuses;
        internal Action<object, IHookCall> Hook;
        internal Func<object, bool> Wanted;
    }

    public readonly List<Function> Functions = new();
    /// <summary>What ran, in order: "Open 1,2".</summary>
    public readonly List<string> Ran = new();
    readonly FakeWorld _world = new();

    public Function Add(string cls, string name, Func<object[], object> body = null, int @out = -1)
    {
        var fn = new Function { Class = cls, Name = name, Body = body ?? (_ => 1.0), Out = @out };
        Functions.Add(fn);
        return fn;
    }

    sealed class Point : IHookPoint
    {
        public Function Fn;
        public Func<object, bool> Named;
        object IHookPoint.Function => Fn;
        public string Warning => null;
        public bool IsLoaded => Fn.Loaded;
        public bool Covers(object self) => Named(self);
    }

    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    public IEnumerable<string> Classes => Functions.Where(f => f.Loaded).Select(f => f.Class);

    public IHookPoint Find(string cls, string function)
    {
        // A class without the function inherits it: ChestWood that of ChestBronze.
        var fn = Functions.Find(f => f.Loaded && Same(f.Name, function) && (Same(f.Class, cls) || Same(cls, "ChestWood") && f.Class == "ChestBronze"));
        if (fn != null) return new Point { Fn = fn, Named = self => self is not FakeActor || _world.IsA(self, cls) };
        return Classes.Any(c => Same(c, cls)) ? throw new UnknownNameException($"{cls} has no function '{function}'", function, Functions.Select(f => f.Name)) : null;
    }

    public void Set(IHookPoint point, Func<object, bool> wanted, Action<object, IHookCall> hook)
    {
        var fn = (Function)point.Function;
        if (fn.Refuses) throw new InvalidOperationException("refused");
        (fn.Hook, fn.Wanted) = (hook, wanted);
    }

    public void Clear(IHookPoint point) => ((Function)point.Function).Hook = null;

    sealed class Call : IHookCall
    {
        public Function Fn;
        public FakeHooks Hooks;
        public object[] Args;
        public object Self { get; set; }
        public IReadOnlyList<object> Arguments => Args;
        public bool IsOut(int argument) => argument == Fn.Out;
        public object Result { get; private set; }

        static object Fit(object now, object value) => value is double || now is not double ? value : throw new CommandException($"needs a number, got {value}");

        public void Replace(IReadOnlyList<object> arguments)
        {
            if (arguments.Count > Args.Length) throw new CommandException("too many arguments");
            var fitting = arguments.Select((value, i) => value == null ? Args[i] : Fit(Args[i], value)).ToArray();
            fitting.CopyTo(Args, 0);
        }

        public void SetResult(object value) => Result = value == null ? 0.0 : Fit(0.0, value);

        public void Run(bool forMod)
        {
            Hooks.Ran.Add($"{Fn.Name} {string.Join(",", Args)}");
            Result = Fn.Body(Args);
        }
    }

    public object Run(object self, string name, params object[] args)
    {
        var call = new Call { Fn = Functions.Find(f => f.Name == name), Hooks = this, Args = args, Self = self };
        if (call.Fn.Hook is { } hook && call.Fn.Wanted(self)) hook(self, call);
        else call.Run(false);
        return call.Result ?? 0.0;
    }
}
