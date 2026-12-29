using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using global::Lua;

namespace HPEngine.Lua
{
    /// <summary>The hp table scripts see. A new command is one more Add here.</summary>
    static class HpLibrary
    {
        public static readonly string[] Events = { "level_start", "level_end", "tick", "key", "actor_spawned", "actor_destroyed" };

        const string SavedField = @"local type, error, rawset, setmetatable = type, error, rawset, setmetatable
            return function(hp, get, set)
                return setmetatable(hp, {
                    __metatable = 'hp',
                    __index = function(_, key) if key == 'saved' then return get() end end,
                    __newindex = function(_, key, value)
                        if key ~= 'saved' then rawset(hp, key, value)
                        elseif type(value) == 'table' then set(value)
                        else error('hp.saved must be a table', 2) end
                    end,
                })
            end";

        /// <summary>The arguments of one command or actor method. A bad one is an error that names it.</summary>
        internal readonly struct Arguments
        {
            readonly string _command;
            readonly object[] _values;

            public Arguments(string command, object[] values) { _command = command; _values = values; }

            object Value(int i) => i < _values.Length ? _values[i] : null;

            public CommandException Bad(string problem) => new($"{_command}: {problem}");

            public string Text(int i, string what) => Value(i) as string ?? throw Bad($"the {what} must be a string");

            public LuaFn Function(int i) => Value(i) as LuaFn ?? throw Bad($"argument {i + 1} must be a function");

            public double Number(int i, string what) => Value(i) is double d ? d : throw Bad($"the {what} must be a number");

            /// <summary>Seconds: finite and not negative.</summary>
            public double Time(int i)
            {
                double seconds = Number(i, "time");
                return double.IsFinite(seconds) && seconds >= 0 ? seconds : throw Bad("the time must be 0 or more seconds");
            }

            public Vector3 Position(int i)
                => Value(i) is VecValue v ? v.ToWorld() ?? throw Bad("the position has a number that is not finite") : throw Bad("the position must be a vec");

            /// <summary>A rot; if it may be left out, no rotation then.</summary>
            public Rotation Rotation(int i, bool optional = false)
                => Value(i) is RotValue r ? r.ToWorld() ?? throw Bad("the rotation has a number that is not finite")
                    : optional && Value(i) == null ? default : throw Bad("the rotation must be a rot");

            /// <summary>All values from this one on.</summary>
            public object[] From(int i) => _values.Skip(i).ToArray();

            /// <summary>A string, or a number written as Lua would.</summary>
            public string Line(int i, string what)
                => Value(i) is double d ? d.ToString("G14", CultureInfo.InvariantCulture) : Text(i, what);
        }

        public static void Install(LuaHost host, LuaMod mod)
        {
            var sandbox = mod.Sandbox;
            sandbox.Output = line => host.Log(mod.Name, LuaHost.OneLine(LogLimit.Cut(line)));
            // hp.log is print itself, taken before the script can replace it.
            var hp = new Dictionary<string, object> { ["log"] = sandbox.RunString("return print", "hp")[0] };

            sandbox.Fault = fault => host.LogFault(mod, "a command", "failed inside the game", fault);

            // One whose result may be nil.
            void AddQuery(string name, Func<Arguments, object> command) => hp[name] = new Func<object[], object[]>(values =>
                new[] { host.InGame(mod, "hp." + name, () => command(new Arguments("hp." + name, values))) });

            Func<object[], object[]> Command(string name, Func<Arguments, object> command) => values =>
            {
                var result = host.InGame(mod, "hp." + name, () => command(new Arguments("hp." + name, values)));
                return result == null ? Array.Empty<object>() : new[] { result };
            };
            void Add(string name, Func<Arguments, object> command) => hp[name] = Command(name, command);

            void CheckRoom(Arguments a)
            {
                if (mod.Callbacks.Count >= LuaMod.MaxCallbacks) throw a.Bad($"a mod can have at most {LuaMod.MaxCallbacks} callbacks and timers");
            }

            double Register(Arguments a, string evt, LuaFn function, double due = 0, double period = 0)
            {
                CheckRoom(a);
                return mod.Register(evt, function, due, period);
            }

            Add("on", a =>
            {
                string given = a.Text(0, "event name"), name = given.ToLowerInvariant();
                if (!Events.Contains(name))
                    throw new UnknownNameException($"unknown event '{Short(given)}'", given, Events);
                return Register(a, name, a.Function(1));
            });
            void AddHook(string name, HookKind kind) => Add(name, a =>
            {
                var (cls, function, hook) = (a.Text(0, "class"), a.Text(1, "function name"), a.Function(2));
                CheckRoom(a);
                return host.Hooks.Add(mod, kind, cls, function, hook);
            });
            AddHook("before", HookKind.Before);
            AddHook("instead", HookKind.Instead);
            AddHook("after", HookKind.After);
            Add("off", a => { mod.Remove(a.Number(0, "handle")); return null; });
            Add("wait", a => Register(a, null, a.Function(1), host.Time + a.Time(0)));
            Add("every", a =>
            {
                double period = a.Time(0);
                if (period == 0) throw a.Bad("the time must be more than 0");
                return Register(a, null, a.Function(1), host.Time + period, period);
            });
            Add("message", a => { host.World.Message(a.Line(0, "text")); return null; });
            Add("travel", a =>
            {
                string map = a.Text(0, "map name");
                if (map.Length == 0) throw a.Bad("the map name is empty");
                host.Travel(map);
                return null;
            });

            var objects = mod.Objects = new ObjectLibrary(host, mod);
            IGameWorld InLevel(Arguments a) => host.InLevel ? host.World : throw a.Bad("no level has started yet");
            AddQuery("player", a => objects.ToScript(InLevel(a).Player));
            AddQuery("level", a => objects.ToScript(InLevel(a).Level));
            AddQuery("find", a => objects.ToScript(InLevel(a).Find(a.Text(0, "name"))));
            AddQuery("all", a => objects.ToList(InLevel(a).All(a.Text(0, "class"))));
            AddQuery("near", a =>
            {
                var world = InLevel(a);
                var position = a.Position(0);
                double radius = a.Number(1, "radius");
                if (!(radius >= 0)) throw a.Bad("the radius must be 0 or more");
                return objects.ToList(world.Near(position, (float)radius, a.Text(2, "class")));
            });
            AddQuery("spawn", a =>
            {
                var world = InLevel(a);
                string cls = a.Text(0, "class");
                var position = a.Position(1);
                var rotation = a.Rotation(2, optional: true);
                return host.Change("hp.spawn", () => objects.ToScript(world.Spawn(cls, position, rotation)));
            });

            // Returns what the game answers. A word of the game may make or destroy actors.
            Add("console", a =>
            {
                string line = a.Text(0, "command");
                var world = InLevel(a);
                if (!CallPolicy.MayRunConsole(line))
                    throw a.Bad(CallPolicy.IsOpen(line) ? "'open' is not allowed: use hp.travel(map)"
                        : $"'{Short(line)}' is not allowed; allowed are {CallPolicy.ConsoleWords}, one command per call");
                return host.Change("hp.console", () => world.Console(line)) ?? "";
            });

            // By reference: only a text exactly as hp.json.encode returned it is posted as JSON.
            var encoded = new ConditionalWeakTable<string, object>();
            object Send(Arguments a, string method, string body, LuaFn function)
            {
                string url = a.Text(0, "address");
                CheckRoom(a);
                // Each character is at least one byte.
                byte[] bytes = body == null ? null : body.Length > HttpClientHost.MaxPosted ? HttpClientHost.TooLong : JsonText.Utf8(body) ?? throw a.Bad("the text has half a character");
                host.Request(mod, method, url, bytes, body != null && encoded.TryGetValue(body, out _), function);
                return null;
            }
            hp["http"] = new Dictionary<string, object>
            {
                ["get"] = Command("http.get", a => Send(a, "GET", null, a.Function(1))),
                ["post"] = Command("http.post", a => Send(a, "POST", a.Text(1, "text to post"), a.Function(2))),
            };
            hp["json"] = new Dictionary<string, object>
            {
                ["encode"] = Command("json.encode", a =>
                {
                    string text = JsonText.Encode(sandbox.ToLua(a.From(0).FirstOrDefault()));
                    encoded.AddOrUpdate(text, null);
                    return text;
                }),
                ["decode"] = new Func<object[], object[]>(values => new object[] { JsonText.Decode(new Arguments("hp.json.decode", values).Text(0, "text"), sandbox) }),
            };

            // hp.saved is no field of hp: only so is hp.saved = ... noticed. Any other field that is new goes into the table as usual.
            var addSaved = (LuaFn)sandbox.RunString(SavedField, "hp")[0];
            sandbox.SetGlobal("hp", sandbox.Call(addSaved, hp, new Func<object[], object[]>(_ => new object[] { mod.Saved }),
                new Func<object[], object[]>(values => { mod.Saved = (LuaTable)values[0]; return null; }))[0]);
        }

        /// <summary>A text of a script as a message may show it: it can have 16 million characters.</summary>
        public static string Short(string text) => text.Length > 40 ? text.Substring(0, 40) + "..." : text;

        /// <summary>The known name most like the given one apart from case, or null if none is near. For "did you mean" errors.</summary>
        public static string Closest(string name, IEnumerable<string> known)
        {
            int allowed = Math.Max(2, name.Length / 3);
            string best = null;
            foreach (string candidate in known)
            {
                if (Math.Abs(candidate.Length - name.Length) > allowed) continue;   // also keeps a huge name cheap
                int distance = Distance(name, candidate);
                if (distance > allowed) continue;
                best = candidate;
                allowed = distance - 1;
            }
            return best;
        }

        /// <summary>Letters to add, remove or change to get from one to the other, apart from case.</summary>
        static int Distance(string a, string b)
        {
            (a, b) = (a.ToLowerInvariant(), b.ToLowerInvariant());
            var row = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) row[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                int diagonal = row[0];
                row[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int above = row[j];
                    row[j] = Math.Min(Math.Min(above, row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                    diagonal = above;
                }
            }
            return row[b.Length];
        }
    }
}
