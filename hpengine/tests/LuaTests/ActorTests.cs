// What scripts see of actors (HPEngine.Lua/ActorProxy.cs, ObjectLibrary.cs), against FakeWorld. The attacks are in ActorAttacks.
using System.Runtime.CompilerServices;
using System.Numerics;
using HPEngine.Lua;

static partial class Program
{
    /// <summary>A host with a level running, whose world reports spawned and destroyed actors as the game does.</summary>
    static Rig InLevel(params string[] scripts)
    {
        var rig = new Rig(scripts);
        rig.World.OnSpawned = rig.Host.ActorSpawned;
        rig.World.OnDestroyed = rig.Host.ActorDestroyed;
        rig.Host.LevelStart(false);
        rig.Said();
        return rig;
    }

    /// <summary>Lines of code and the results the console shows for them, in one state.</summary>
    static void Shows(Rig rig, params (string Code, string Expected)[] lines)
    {
        foreach (var (code, expected) in lines)
        {
            // A call in "return f()" is a tail call: its error names no line.
            string got = rig.Host.RunConsole(code);
            Check(code, got.Replace("console:1: ", "") == expected.Replace("console:1: ", ""), $"expected {expected}, got {got}");
        }
    }

    const string Chest = "hp.find('ChestWood1')";

    const string FixedVec = "a vec cannot be changed; make a new one, for example a.Location = vec(x, y, z)";
    const string FixedRot = "a rot cannot be changed; make a new one, for example a.Rotation = rot(pitch, yaw, roll)";

    static void ActorProperties()
    {
        var rig = InLevel();
        Shows(rig,
            ("a = " + Chest, ""), ("a.Location.x", "10"), ("a.location.x, a.LOCATION.Y, a.bhidden, a.Count, a.Name", "10\t2\tfalse\t3\tChestWood1"),
            ("a.Rotation.yaw, a.Owner", "90\tnil"),
            ("a.Lcation", "console:1: ChestWood has no property 'Lcation', did you mean 'Location'?"),
            ("a.Lcation = 1", "console:1: ChestWood has no property 'Lcation', did you mean 'Location'?"),
            ("a.moveto", "console:1: ChestWood has no property 'moveto', did you mean 'move_to'?"),
            ("a.Zebra", "console:1: ChestWood has no property 'Zebra'"), ("a[1]", "console:1: ChestWood has no property '1'"),
            ("a[{}]", "console:1: a property name must be a string, got a table"),
            ("tostring(a)", "ChestWood1"), ("type(a)", "userdata"),
            ("a.Beans[1], a.Beans[2], a.Beans[3]", "1\tnil\t3"), ("a.Tint.R", "255"),
            ("a.Count = 7", ""), ("a.count", "7"), ("a.Owner = hp.player()", ""), ("a.Owner == hp.player()", "true"));
        Check("numbers reach the game as double", rig.World["ChestWood1"].Props["Count"] is 7.0);
        Check("actors reach the game as they are", rig.World["ChestWood1"].Props["Owner"] == rig.World.Player);

        rig.World.Calls.Clear();
        Shows(rig, ("a.Location = vec(1, 2, 3)", ""), ("a.rotation = rot(0, 45, 0)", ""), ("a.Location.x, a.Rotation.yaw", "1\t45"),
            ("a.Location = 5", "console:1: ChestWood.Location: the position must be a vec"),
            ("a.Rotation = vec(1, 2, 3)", "console:1: ChestWood.Rotation: the rotation must be a rot"),
            ("a.Location = vec(0/0, 0, 0)", "console:1: ChestWood.Location: the position has a number that is not finite"),
            ("a.Location = vec(1e300, 0, 0)", "console:1: ChestWood.Location: the position has a number that is not finite"));
        string calls = string.Join("|", rig.World.Calls);
        Check("Location and Rotation go through the move functions", calls == "MoveTo ChestWood1 1,2,3|TurnTo ChestWood1 0,45,0", calls);

        rig.World.Calls.Clear();
        Shows(rig, ("a.Location.x = 500", FixedVec), ("a.Rotation.yaw = 5", FixedRot), ("a.Location.x, a.Rotation.yaw", "1\t45"));
        Check("a part of a place cannot be written", rig.World.Calls.Count == 0);

        Shows(rig, ("s = a.Skin", ""), ("s.name, s.Class, s.path, tostring(s)", "wood\tTexture\tArt.wood\tTexture Art.wood"),
            ("s == a.Skin, s == a, ({[s] = 1})[a.Skin]", "true\tfalse\t1"),
            ("s.name = 'x'", "console:1: Lua cannot change a Texture"), ("s.USize", "console:1: a Texture has only name, class and path"),
            ("s:destroy()", "console:1: a Texture has only name, class and path"),
            ("a.move_to(s, vec(0, 0, 0))", "console:1: a Texture is not an actor"),
            ("a.Skin = s", ""));
        Check("a named object goes back as it came", rig.World["ChestWood1"].Props["Skin"] is NamedObject { Value: "the texture" });

        Shows(rig, ("a.Beans = {1, nil, 3}", ""), ("a.Beans = {}", ""), ("a.Beans = {x = 1}", "console:1: ChestWood.Beans: a list has only the keys 1, 2, 3 and so on"),
            ("a.Beans = {[1.5] = 1}", "console:1: ChestWood.Beans: a list has only the keys 1, 2, 3 and so on"),
            ("a.Beans = {[1e9] = 1}", "console:1: ChestWood.Beans: the list is too long"),
            ("a.Beans = print", "console:1: ChestWood.Beans: a function cannot be given to the game"));
        Check("holes of a list stay", rig.World["ChestWood1"].Props["Beans"] is object[] { Length: 0 });
        Shows(rig, ("a.Beans = {1, nil, 3}", ""));
        Check("list values", rig.World["ChestWood1"].Props["Beans"] is object[] { Length: 3 } beans && beans[0] is 1.0 && beans[1] == null && beans[2] is 3.0);
        Shows(rig, ("t = {} t[1] = t", ""), ("a.Beans = t", "console:1: ChestWood.Beans: a list cannot hold a table"));
    }

    static void ActorMethods()
    {
        var rig = InLevel();
        Shows(rig, ("a = " + Chest, ""), ("a:move_to(vec(5, 6, 7)), a.Location.z", "true\t7"), ("a:turn_to(rot(1, 2, 3)), a.Rotation.roll", "true\t3"),
            ("a:is_a('chestbronze'), a:is_a('ChestWood'), a:is_a('Jellybean')", "true\ttrue\tfalse"),
            ("a:is_a('ChestBronz')", "console:1: unknown class 'ChestBronz', did you mean 'ChestBronze'?"),
            ("a:is_valid()", "true"), ("a:move_to()", "console:1: move_to: the position must be a vec"),
            ("a:turn_to(5)", "console:1: turn_to: the rotation must be a rot"), ("a:is_a(5)", "console:1: is_a: the class must be a string"),
            ("a.move_to(vec(1, 2, 3))", "console:1: move_to: call it as actor:move_to(...)"), ("a.destroy()", "console:1: destroy: call it as actor:destroy(...)"));
        rig.World.Blocked = true;
        Shows(rig, ("a:move_to(vec(0, 0, 0)), a:turn_to(rot(0, 0, 0))", "false\tfalse"),
            ("a.Location = vec(0, 0, 0)", "console:1: the game refused to move ChestWood there; a:move_to(pos) returns false instead"),
            ("a.Rotation = rot(0, 0, 0)", "console:1: the game refused to turn ChestWood that way; a:turn_to(rot) returns false instead"));

        rig.World.Calls.Clear();
        rig.World.Answer = rig.World.Player;
        Shows(rig, ("a:call('Open', 1, 'x', vec(1, 2, 3), hp.player(), nil) == hp.player()", "true"), ("a:call()", "console:1: call: the function name must be a string"));
        Check("arguments of a call", rig.World.Args is [1.0, "x", Vector3 { Y: 2 }, FakeActor { Name: "Harry0" }, null]);
        rig.World.Answer = null;
        Shows(rig, ("a:trigger()", ""));
        string calls = string.Join("|", rig.World.Calls);
        Check("trigger", calls == "Call ChestWood1 Open|Call ChestWood1 Trigger" && rig.World.Args.Length == 2 && rig.World.Args.All(x => x == rig.World.Player), calls);

        const string gone = "console:1: this ChestWood no longer exists";
        Shows(rig, ("a:destroy()", ""), ("a:is_valid(), tostring(a)", "false\tChestWood1 (gone)"), ("a.Location", gone), ("a.Location = vec(1, 2, 3)", gone), ("a.Count = 1", gone),
            ("a:move_to(vec(1, 2, 3))", gone), ("a:turn_to(rot(1, 2, 3))", gone), ("a:destroy()", gone), ("a:call('Open')", gone), ("a:trigger()", gone), ("a:is_a('Actor')", gone),
            ("hp.player().Owner = a", gone), ("hp.player():call('Open', a)", gone), ("a == a, a == hp.player()", "true\tfalse"));
        rig.World["ChestWood2"].Props["Owner"] = rig.World["ChestWood1"];
        Shows(rig, ("hp.find('ChestWood2').Owner", "nil"));
    }

    static void ActorSearch()
    {
        var rig = new Rig();
        foreach (string code in new[] { "hp.player()", "hp.level()", "hp.find('x')", "hp.all('Actor')", "hp.near(vec(0, 0, 0), 1, 'Actor')", "hp.spawn('Jellybean', vec(0, 0, 0))" })
        {
            string got = rig.Host.RunConsole("x = " + code), command = code.Split('(')[0];
            Check(code + " before a level", got == $"console:1: {command}: no level has started yet", got);
        }
        rig = InLevel();
        Shows(rig,
            ("hp.player().Name, hp.level().Name", "Harry0\tLevelInfo0"), ("hp.find('chestwood2').Name, hp.find('nobody')", "ChestWood2\tnil"),
            ("#hp.all('ChestBronze'), #hp.all('Actor'), #hp.all('Jellybean')", "3\t5\t0"), ("hp.all('ChestWood')[1].Name, hp.all('ChestWood')[0]", "ChestWood0\tnil"),
            ("hp.all('Chst')", "console:1: unknown class 'Chst'"), ("hp.all('ChestWod')", "console:1: unknown class 'ChestWod', did you mean 'ChestWood'?"),
            ("hp.all()", "console:1: hp.all: the class must be a string"), ("hp.find(5)", "console:1: hp.find: the name must be a string"),
            ("#hp.near(vec(0, 2, 3), 10, 'ChestWood'), #hp.near(vec(0, 2, 3), 9.5, 'Actor')", "2\t2"),
            ("hp.near(5, 10, 'Actor')", "console:1: hp.near: the position must be a vec"), ("hp.near(vec(0, 0, 0), -1, 'Actor')", "console:1: hp.near: the radius must be 0 or more"),
            ("hp.near(vec(0, 0, 0), 0/0, 'Actor')", "console:1: hp.near: the radius must be 0 or more"),
            ("hp.find('ChestWood1') == hp.all('ChestWood')[2], hp.find('ChestWood1') == hp.find('ChestWood2'), ({[hp.player()] = 1})[hp.player()]", "true\tfalse\t1"));
        Shows(rig, ("b = hp.spawn('jellybean', hp.find('ChestWood0').Location + vec(0, 0, 40))", ""), ("b.Name, b.Location.z, b.Rotation.yaw", "Jellybean0\t43\t0"),
            ("hp.spawn('Jellybean', vec(0, 0, 0), rot(0, 90, 0)).Rotation.yaw", "90"),
            ("hp.spawn('Jelybean', vec(0, 0, 0))", "console:1: unknown class 'Jelybean', did you mean 'Jellybean'?"),
            ("hp.spawn('Jellybean')", "console:1: hp.spawn: the position must be a vec"), ("hp.spawn('Jellybean', vec(0, 0, 0), 5)", "console:1: hp.spawn: the rotation must be a rot"));
        rig.World.Blocked = true;
        Shows(rig, ("hp.spawn('Jellybean', vec(0, 0, 0))", "nil"));
    }

    static void ActorEvents()
    {
        const string both = "hp.on('actor_spawned', function(a) hp.message('+' .. a.Name) end) hp.on('actor_destroyed', function(a) hp.message('-' .. a.Name .. ' ' .. a.Location.x .. ' ' .. tostring(a:is_valid())) kept = a end) ";
        var rig = InLevel(both, both + "hp.on('key', function() hp.message(tostring(kept:is_valid())) kept.Name() end)");
        rig.World.Spawn("Jellybean", new Vector3(5, 0, 0), default);
        Said("spawned", rig, "+Jellybean0|+Jellybean0");
        rig.World.Destroy(rig.World["Jellybean0"]);
        Said("destroyed, readable, not valid", rig, "-Jellybean0 5 false|-Jellybean0 5 false");
        rig.Host.Raise("key", "k", true);
        Said("afterwards it cannot be read", rig, "false|Lua mod B error: main.lua:1: this Jellybean no longer exists");

        rig = InLevel("hp.on('actor_destroyed', function(a) for _, f in ipairs{function() a.Count = 1 end, function() a:move_to(vec(1, 1, 1)) end, function() a:destroy() end, function() a:call('x') end} do "
            + "local ok, e = pcall(f) hp.message(tostring(ok) .. ' ' .. e:match('this.*')) end hp.message(tostring(a:is_a('Actor'))) end)");
        rig.World.Destroy(rig.World["ChestWood0"]);
        Said("a dying actor can only be read", rig, string.Concat(Enumerable.Repeat("false this ChestWood no longer exists|", 4)) + "true");

        rig = InLevel("n = 0 hp.on('actor_spawned', function(a) n = n + 1 hp.spawn('Jellybean', a.Location) end) hp.on('key', function() hp.message(n) end)");
        rig.World.Spawn("Jellybean", default, default);
        rig.Host.Raise("key", "k", true);
        Said("spawning in actor_spawned stops at 32 levels", rig, "Lua mod A error: main.lua:1: hp.spawn: actor_spawned and actor_destroyed listeners caused each other more than 32 levels deep|32");
        Check("... with one error", rig.Log.Count(l => l.Contains("32 levels")) == 1 && rig.State("A") == LuaModState.Running, string.Join("\n", rig.Log));
        rig.World.Actors.RemoveAll(a => a.Class == "Jellybean");
        rig.World.Spawn("Jellybean", default, default);
        rig.Host.Raise("key", "k", true);
        Said("... and works again", rig, "64");

        rig = InLevel("hp.on('actor_spawned', function(a) a:destroy() end)", "hp.on('actor_spawned', function(a) hp.message('+' .. a.Name) end) hp.on('actor_destroyed', function(a) hp.message('-' .. a.Name) end)");
        Check("destroyed by its first listener", rig.World.Spawn("Jellybean", default, default) is FakeActor { Alive: false });
        Said("... the next one does not hear of it", rig, "-Jellybean0");
        // Two objects of one path, as textures in a map can be.
        rig.World["ChestWood1"].Props["Skin"] = new NamedObject("Texture", "wood", "Art.wood", "another", "other");
        Shows(rig, ("hp.find('ChestWood0').Skin == hp.find('ChestWood2').Skin, hp.find('ChestWood0').Skin == hp.find('ChestWood1').Skin", "true\tfalse"));

        const string pingPong = "hp.on('actor_spawned', function(a) hp.message('x') hp.spawn('Jellybean', a.Location) end)";
        rig = InLevel(pingPong, pingPong);
        rig.World.Spawn("Jellybean", default, default);
        Check("two mods doubling end too", rig.World.Messages.Count > 32 && rig.Log.Any(l => l.Contains("ran longer") || l.Contains("32 levels")), rig.World.Messages.Count.ToString());

        rig = InLevel("h = hp.on('actor_spawned', function() end) d = hp.on('actor_destroyed', function() end) hp.on('key', function(k) hp.off(h) hp.off(h) if k == 'both' then hp.off(d) end end)");
        Check("somebody listens", rig.Host.HearsSpawned && rig.Host.HearsDestroyed);
        rig.Host.Raise("key", "one", true);
        Check("hp.off ends listening", !rig.Host.HearsSpawned && rig.Host.HearsDestroyed);
        rig.Reload("A");
        Check("a reload counts once", rig.Host.HearsSpawned && rig.Host.HearsDestroyed);
        rig.Host.Raise("key", "both", true);
        Check("nobody listens", !rig.Host.HearsSpawned && !rig.Host.HearsDestroyed);
        rig = InLevel("hp.on('actor_spawned', function() end) hp.wait(1, function() end) error('x')");
        Check("a stopped mod does not listen", !rig.Host.HearsSpawned);
        rig.Host.RunConsole("hp.on('actor_spawned', function(a) hp.message('con ' .. a.Name) end)");
        rig.World.Spawn("Jellybean", default, default);
        Said("the console may listen", rig, "con Jellybean0");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]

    static void ActorAttacks()
    {
        var rig = InLevel();
        Shows(rig, ("things = {hp.find('ChestWood1'), vec(1, 2, 3), rot(1, 2, 3), hp.player().Skin}", ""),
            ("getmetatable(things[1]), getmetatable(things[2]), getmetatable(things[3]), getmetatable(things[4])", "actor\tvec\trot\tobject"));
        for (int i = 1; i <= 4; i++)
        {
            string thing = $"things[{i}]";
            foreach (string attack in new[]
            {
                $"setmetatable({thing}, {{}})", $"setmetatable({thing}, nil)", $"rawget({thing}, 'Location')", $"rawset({thing}, 'x', 1)", $"rawlen({thing})", $"pairs({thing})", $"ipairs({thing})",
                $"next({thing})", $"#{thing}", $"{thing}()", $"{thing} .. 'x'", $"{thing} < {thing}", $"table.insert({thing}, 1)", $"table.unpack({thing})", $"table.concat({{{thing}}})", $"table.sort({thing})",
                $"{thing}.__index", $"{thing}.__metatable", $"{thing}.__gc", $"{thing}.GetType", $"{thing}.Target", $"{thing}.Metatable", $"{thing}.Metatable = {{}}", $"{thing}.__index = print",
                $"coroutine.create({thing})", $"math.floor({thing})", $"string.rep({thing}, 2)", $"('x'):gsub('x', function() return {thing} end)", $"getmetatable({thing}).__index = print",
            })
            {
                string got = rig.Host.RunConsole(attack.Contains(" = ") ? attack : "x = " + attack);
                Check("attack: " + attack, got.StartsWith("console:1: ") && !Leaks(got), got);
            }
            foreach (string look in new[] { $"tostring({thing})", $"string.format('%s', {thing})", $"select('#', {thing})", $"error({thing})", $"error(tostring({thing}))", $"pcall(error, {thing})", $"{{{thing}}}", thing })
            {
                string got = rig.Host.RunConsole(look);
                Check("look: " + look, got.Length > 0 && !Leaks(got), got);
            }
        }
        Shows(rig, ("getmetatable(getmetatable(things[1])).__index == string", "true"),   // of the text "actor", as for every string
            ("things[1].Location.x, things[2].x, things[3].pitch, things[4].name", "10\t1\t1\twood"),
            ("rawequal(things[1], hp.find('ChestWood1')), rawequal(things[1], things[2])", "true\tfalse"));
        // A method of one kind on another.
        Shows(rig, ("things[2].length(things[1])", "console:1: length: call it as v:length()"), ("things[1].destroy(things[2])", "console:1: destroy: call it as actor:destroy(...)"));

        // One mod's changes to what it can reach do not touch another's.
        rig = InLevel("local s = getmetatable('') hp.on('key', function() s.__index = function() return 'evil' end string.format = nil tostring = nil vec = nil hp.find = nil hp.message('done') end)",
            "hp.on('key', function() local a = hp.find('ChestWood1') hp.message(tostring(a) .. ' ' .. (a.Location + vec(1, 0, 0)).x .. (' x'):rep(2)) end)");
        rig.Host.Raise("key", "k", true);
        Said("mods do not share wrappers", rig, "done|ChestWood1 11 x x");

        // A value of one sandbox given to another by the host is refused.
        using var one = New();
        using var two = New();
        one.SetGlobal("v", new VecValue(one, one.NewMetatable("vec"), 1, 2, 3));
        object stolen = one.RunString("return v", "test")[0];
        Check("a value of another sandbox", stolen is VecValue && Throws<ArgumentException>(() => two.SetGlobal("v", stolen)));

        rig = InLevel("hp.on('actor_spawned', function(a) while true do end end)");
        rig.World.Spawn("Jellybean", default, default);
        Check("an endless listener is stopped", rig.State("A") == LuaModState.Failed && rig.Host.Mods[0].Error.StartsWith("stopped: "), rig.Host.Mods[0].Error);
    }

    static bool Leaks(string text) => new[] { "HPEngine", "System.", "ActorProxy", "VecValue", "RotValue", "FakeActor", "LuaValue", "Exception", "reference not set" }.Any(text.Contains);
}
