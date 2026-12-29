using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using HP1.Core;
using HP1.UEScript;
using UELib.Core;
using UELib.Flags;

namespace HPEngine.Lua
{
    /// <summary>The running game (Harry Potter 2) behind the commands.</summary>
    public sealed class GameWorld : IGameWorld
    {
        readonly UEInterpreter _interp;
        readonly UELevelRuntime _runtime;
        readonly MessageQueue _messages;
        readonly Action<string> _log;
        /// <summary>The popup that shows our message, or null.</summary>
        UEObject _popup;

        public GameWorld(UEInterpreter interp, UELevelRuntime runtime, Action<string> log)
        {
            _interp = interp;
            _runtime = runtime;
            _log = log;
            _messages = new MessageQueue(log);
            UEModGuard.MayRunConsole = CallPolicy.MayScriptsRunConsole;
            UEModGuard.MayTravel = url => MapFile(url) != null;
            UEModGuard.Refused = LogRefused;
            UEModGuard.Switched = GuardSwitched;
            UEModGuard.Uncharged = MemoryGuard.Uncharged;
            CollisionHashReplica.MaxLinks = CallPolicy.MaxCollisionLinks;
        }

        /// <summary>What to say about Lua mods in this game, or null.</summary>
        public static string Note(UEEdition.Game game) => game switch
        {
            UEEdition.Game.HP1 => "[lua] Lua mods are not tested in this game, only in Harry Potter 2",
            UEEdition.Game.HP3 => "[lua] Lua mods are not supported in this game: they do not run",
            _ => null,
        };

        UEObject LevelInfo => _runtime.LoadedMapPath == null ? null : _interp.PeekLevelInfo();

        public string Game => UEGameProfile.Current.Game.ToString();

        public object Level => LevelInfo;

        /// <summary>The map's file name as it is on disk, whatever case the level was asked for in. "" before the first level.</summary>
        public string LevelName
        {
            get
            {
                if (_runtime.LoadedMapPath is not string path) return "";
                string file = Path.GetFileName(path);
                return Path.GetFileNameWithoutExtension(Maps().FirstOrDefault(map => Same(map, file)) ?? file);
            }
        }

        public bool Paused => _runtime.SpecialPause || LevelInfo is not { } level || !string.IsNullOrEmpty(level.GetProp("Pauser")?.ToString());

        /// <summary>
        /// A change of level was asked for, by a script of ours or of the game, and has not happened yet: in the level itself, or by the player
        /// (ClientTravel, the console command "open").
        /// </summary>
        public bool Leaving => _runtime.ClientTravelPending || !string.IsNullOrEmpty(LevelInfo?.GetProp("NextURL")?.ToString());

        IEnumerable<string> Maps() => Directory.EnumerateFiles(Path.GetDirectoryName(_runtime.LoadedMapPath)).Select(Path.GetFileName)
            .Where(file => Same(Path.GetExtension(file), ".unr"));

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// LevelInfo.ServerTravel, as a level change of the game itself: it writes NextURL, and the engine loads the map at the end of the
        /// tick. If a change is under way already, that one stays. Unlike the game's doors this writes no autosave.
        /// </summary>
        public void Travel(string map)
        {
            if (LevelInfo is not { } level) throw new CommandException("hp.travel: no level has started yet");
            string file = MapFile(map) ?? throw new UnknownNameException($"hp.travel: no map '{HpLibrary.Short(map)}'", MapName(map), Maps().Select(Path.GetFileNameWithoutExtension));
            _interp.Invoke(level, _interp.FindEventFunction(level, "ServerTravel")
                ?? throw new CommandException("hp.travel: LevelInfo.ServerTravel is missing"), file, true);
        }

        static string MapName(string map) => map.EndsWith(".unr", StringComparison.OrdinalIgnoreCase) ? map.Substring(0, map.Length - 4) : map;

        /// <summary>The file of a map of the Maps folder, or null: the engine would also take a path, a save or URL options.</summary>
        string MapFile(string map) => map == null || _runtime.LoadedMapPath == null ? null : Maps().FirstOrDefault(file => Same(file, MapName(map) + ".unr"));

        // ---- what scripts of the game ask for on a mod's behalf (UEModGuard) ----

        /// <summary>What the engine does at the end of the tick or later, when the guard is off: a level change, a save and console text.</summary>
        readonly record struct Requests(UEObject Level, string Url, UEObject Player, bool Save, bool Command, string CommandText);
        Requests _before;

        Requests Now()
        {
            var (level, player) = (LevelInfo, _runtime.PlayerPawn);
            return new(level, level?.GetProp("NextURL")?.ToString() ?? "", player, player?.GetZ("bQueuedToSaveGame") == true, player?.GetZ("bDelayedCommand") == true,
                player?.GetProp("DelayedCommand")?.ToString() ?? "");
        }

        void GuardSwitched(bool on)
        {
            if (on) _before = Now();
            else TakeBackRequests();
        }

        /// <summary>Takes back every request that was made since the guard went on and is not allowed.</summary>
        void TakeBackRequests()
        {
            var (before, now) = (_before, Now());
            if (now == before) return;
            // Nobody has asked a new level or a new player for anything yet.
            if (now.Level != before.Level) before = before with { Url = "" };
            if (now.Player != before.Player) before = before with { Save = false, Command = false, CommandText = "" };
            if (now.Url != before.Url && now.Url != "" && MapFile(now.Url) == null)
            {
                now.Level.Props.Put("NextURL", before.Url);
                LogRefused("travel: " + now.Url);
            }
            if (now.Save && !before.Save)
            {
                now.Player.Props.Put("bQueuedToSaveGame", false);
                LogRefused("saving the game");
            }
            if (now.Command && (!before.Command || now.CommandText != before.CommandText) && !CallPolicy.MayScriptsRunConsole(now.CommandText))
            {
                now.Player.Props.Put("bDelayedCommand", before.Command);
                now.Player.Props.Put("DelayedCommand", before.CommandText);
                LogRefused("console: " + now.CommandText);
            }
        }

        const int MaxRefusals = 100;
        readonly HashSet<string> _refusals = new();

        public void ModLoaded() => _refusals.Clear();

        /// <summary>Each once per loading of a mod: a script may repeat it every tick.</summary>
        void LogRefused(string what)
        {
            string text = string.Concat(HpLibrary.Short(what).Select(c => char.IsControl(c) ? ' ' : c));
            if (_refusals.Count < MaxRefusals && _refusals.Add(text)) _log($"[lua] refused while a mod runs: {text}");
        }

        // ---- messages ----

        public void Message(string text) => _messages.Add(text);

        /// <summary>Once per unpaused tick: shows the next message when the game's HUD can.</summary>
        public void UpdateMessages(float dt)
        {
            if (_popup != null && (_popup.Destroyed || Hud?.GetProp("curPopup") != _popup)) _popup = null;
            if (!_messages.Due(dt, _popup != null)) return;
            // The conditions of the engine's own load notice (UEGameEngineNatives.TryShowLoadNotice).
            if (Hud is not { } hud || !UEInterpreter.ClassIsA(hud.Class, "baseHUD")) return;
            if (_popup == null && hud.GetProp("curPopup") is UEObject { Destroyed: false }) return;   // the game's own
            if (LevelInfo.GetI("LevelAction") != 0) return;
            if (GameConsole?.GetProp("menuBook") is UEObject book && book.GetZ("bIsOpen")) return;
            // The game's warning popup, as its WarnTrigger shows it: one centred line at the top of the screen.
            if (_popup != null) _interp.Invoke(hud, _interp.FindEventFunction(hud, "DestroyPopup"));
            _popup = null;
            string text = _messages.Next(Fits);
            if (UEClassRegistry.Shared.Find("baseWarning") is { } warning && _interp.FindEventFunction(hud, "ShowPopup") is { } show)
            {
                _interp.Invoke(hud, show, warning);
                _popup = hud.GetProp("curPopup") as UEObject;
            }
            if (_popup == null)
            {
                _log("[lua] message, the game cannot show it: " + text);
                return;
            }
            _popup.Props.Put("DisplayText", text);
            _popup.Props.Put("LifeSpan", MessageQueue.Seconds);
        }

        UEObject Hud => _runtime.PlayerPawn?.GetProp("myHUD") as UEObject;
        UEObject GameConsole => _runtime.ViewportConsole;

        /// <summary>Whether the popup has room for the line in its smallest font: it leaves 32 pixels and does not break lines.</summary>
        bool Fits(string line)
        {
            if (GameConsole is not { } console || console.GetProp("LocalSmallFont") is not { } font) return true;
            var canvas = new UEObject { Interp = _interp };   // a scratch one: no live canvas state is touched
            canvas.Props.Put("Font", font);
            canvas.Props.Put("ClipX", 0f);
            canvas.Props.Put("ClipY", 0f);
            return !_runtime.FrameProducer.TextSize(canvas, line, out float width, out _) || width <= console.GetF("FrameX") - 32;
        }

        // ---- objects ----

        /// <summary>UEInterpreter.RunawayLimit, which is private.</summary>
        const int RunawayLimit = 10_000_000;
        /// <summary>CLASS_Abstract.</summary>
        const uint Abstract = 1;
        /// <summary>Not to be written, whatever the package says.</summary>
        static readonly string[] ReadOnly = { "Class", "Name", "Outer", "Level" };
        /// <summary>The engine acts on these after the mod has returned: it saves the game, or runs console text.</summary>
        static readonly string[] Commands = { "bQueuedToSaveGame", "bDelayedCommand", "DelayedCommand" };

        /// <summary>
        /// The properties of a class by name, the one of the most derived class first, as the engine finds them, and the names of its functions,
        /// also those of its states.
        /// </summary>
        sealed record Members(Dictionary<string, UProperty> Properties, HashSet<string> Functions);

        readonly ConditionalWeakTable<UClass, Members> _members = new();
        int _generation = -1;

        public object Player => _runtime.PlayerPawn is { Destroyed: false } player ? player : null;
        public string ClassOf(object actor) => ((UEObject)actor).Class.Name;
        public string NameOf(object actor) => ((UEObject)actor).GetProp("Name")?.ToString() ?? "None";
        public bool IsValid(object actor) => !((UEObject)actor).Destroyed;

        /// <summary>The living actors. A few maps list one twice.</summary>
        IEnumerable<UEObject> Actors => _runtime.Actors.Where(actor => actor is { Destroyed: false }).Distinct();

        public object Find(string name) => Actors.FirstOrDefault(actor => Same(NameOf(actor), name));

        public IEnumerable<object> All(string cls)
        {
            var wanted = ActorClass(cls);
            return Actors.Where(actor => UEClassRegistry.Shared.IsChildOfClass(actor.Class, wanted)).ToArray();
        }

        public IEnumerable<object> Near(Vector3 pos, float radius, string cls)
            => All(cls).Where(actor => Vector3.Distance(GameValues.Vector(((UEObject)actor).GetV("Location")), pos) <= radius).ToArray();

        public bool IsA(object actor, string cls) => UEClassRegistry.Shared.IsChildOfClass(((UEObject)actor).Class, Class(cls));

        internal static IEnumerable<string> ClassNames
            => UEClassRegistry.Shared.Packages.SelectMany(p => p.Exports).Select(export => export.Object).OfType<UClass>().Select(c => c.Name.ToString());

        static UClass Class(string name) => FindClass(name)
            ?? throw new UnknownNameException($"unknown class '{HpLibrary.Short(name)}'", name.Substring(name.IndexOf('.') + 1), ClassNames);

        /// <summary>Null if it is not loaded.</summary>
        internal static UClass FindClass(string name)
        {
            int dot = name.IndexOf('.');
            string package = dot < 0 ? null : name.Substring(0, dot), leaf = name.Substring(dot + 1);
            var found = UEClassRegistry.Shared.Find(leaf);
            // Not Find(package, leaf): it keeps every name it is asked for.
            if (package != null && found != null && !Same(found.Package.PackageName, package))
                found = UEClassRegistry.Shared.Packages.Where(p => Same(p.PackageName, package)).SelectMany(p => p.Exports).Select(export => export.Object).OfType<UClass>()
                    .FirstOrDefault(c => Same(c.Name.ToString(), leaf) && !UEClassRegistry.IsImportStub(c));   // a stub only names a class of another package
            return found;
        }

        static UClass ActorClass(string name)
            => Class(name) is var cls && UEInterpreter.ClassIsA(cls, "Actor") ? cls : throw new CommandException($"{cls.Name} is not a class of actors");

        public object Spawn(string name, Vector3 pos, Rotation rot)
        {
            var cls = ActorClass(name);
            // What SpawnActor refuses for every place (UELevelRuntime.SpawnActorBody).
            if ((UEObjectConfig.ClassFlags(cls) & Abstract) != 0 || UEValue.ToBool(UEObject.ClassDefaultScalar(cls, "bStatic"))
                || UEValue.ToBool(UEObject.ClassDefaultScalar(cls, "bNoDelete")))
                throw new CommandException($"{cls.Name} cannot be spawned: it is abstract, or only a map can place it");
            var rotation = GameValues.Rotator("hp.spawn", rot);
            var actor = Scripted(() => _runtime.SpawnActor(_interp, null, cls, null, null, GameValues.Vector(pos), rotation, () =>
            {
                // As SpawnActor makes it, but not persistent: else it would come back with the level, next to the one the mod makes then. Here,
                // so that the actor_spawned listeners see it.
                var made = new UEObject { Class = cls, Interp = _interp };
                made.LoadDefaults();
                made.SetProp("bPersistent", false);
                return made;
            }));
            if (actor is not { Destroyed: false }) return null;
            actor.SetProp("bPersistent", false);   // its own scripts may have set it
            return actor;
        }

        // Natives 267 and 299 (SetLocation, SetRotation), as the game's scripts move things.
        public bool MoveTo(object actor, Vector3 pos) => Scripted(() => _runtime.FarMove(_interp, (UEObject)actor, GameValues.Vector(pos), bTest: false, bNoCheck: false));

        public bool TurnTo(object actor, Rotation rot)
        {
            var rotation = GameValues.Rotator("the rotation", rot);
            return Scripted(() => _runtime.MoveActor(_interp, (UEObject)actor, UEVector.zero, rotation, bTest: false, bIgnorePawns: false, bIgnoreBases: false, bNoFail: false));
        }

        public void Destroy(object actor)
        {
            var o = (UEObject)actor;
            if (o == _runtime.PlayerPawn) throw new CommandException("the player cannot be destroyed");
            if (!Scripted(() => _runtime.DestroyActor(_interp, o))) throw new CommandException($"this {o.Class.Name} cannot be destroyed: it is a fixed part of the map");
        }

        /// <summary>
        /// Runs game scripts for a mod. The engine ends the game when its scripts loop too often within a tick. A mod's share must not
        /// count towards that: if it was the mod's call that went too far, only that call fails.
        /// </summary>
        internal T Scripted<T>(Func<T> action)
        {
            int jumps = UEInterpreter.RunawayJumpsForTest;
            try { return action(); }
            // The two limits of the engine's scripts. Each has only its text to tell it, so: the count of jumps, and that Run itself threw.
            catch (InvalidOperationException e) when (UEInterpreter.RunawayJumpsForTest > RunawayLimit) { throw new GameFaultException("ran too long", e); }
            catch (InvalidOperationException e) when (e.TargetSite is { Name: nameof(UEInterpreter.Run) } run && run.DeclaringType == typeof(UEInterpreter))
            {
                throw new GameFaultException("calls itself too deeply", e);
            }
            finally
            {
                UEInterpreter.InitRunaway(jumps);
                if (UEModGuard.Active) TakeBackRequests();   // not what the game itself asks for inside a hook
            }
        }

        // ---- properties ----

        Members MembersOf(UClass cls)
        {
            var classes = UEClassRegistry.Shared;
            if (_generation != classes.Generation)
            {
                _members.Clear();
                _generation = classes.Generation;
            }
            if (_members.TryGetValue(cls, out var known)) return known;
            var members = new Members(new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase));
            for (var c = cls; c != null; c = classes.CanonicalSuper(c))
            {
                foreach (var p in c.EnumerateFields<UProperty>()) members.Properties.TryAdd(p.Name.ToString(), p);
                foreach (var part in c.EnumerateFields<UState>().Prepend(c))
                    foreach (var fn in part.EnumerateFields<UFunction>()) members.Functions.Add(fn.Name.ToString());
            }
            _members.Add(cls, members);
            return members;
        }

        UProperty Property(UEObject actor, string name)
        {
            var properties = MembersOf(actor.Class).Properties;
            return properties.TryGetValue(name, out var p) ? p : throw new UnknownNameException($"{actor.Class.Name} has no property '{HpLibrary.Short(name)}'", name, properties.Keys);
        }

        public object Get(object actor, string prop)
        {
            var o = (UEObject)actor;
            var p = Property(o, prop);
            object value = o.GetProp(p.Name.ToString());
            // The engine keeps these elsewhere (UEInterpreter.InstanceVariableEval).
            if (Same(prop, "Class")) value = o.Class;
            else if (Same(prop, "Outer")) return value == null && o.OuterPath is { } package ? new NamedObject("Package", package, package, package, ("Package", package)) : GameValues.Read(p, value);
            else if (value == null && Same(prop, "Level")) value = LevelInfo;
            else if (value == null && Same(prop, "PlayerHarry")) value = _interp.PlayerHarry;
            return GameValues.Read(p, value);
        }

        public void Set(object actor, string prop, object value)
        {
            var o = (UEObject)actor;
            var p = Property(o, prop);
            string what = $"{o.Class.Name}.{p.Name}";
            if (p.PropertyFlags.HasFlag(PropertyFlag.Const) || p.PropertyFlags.HasFlag(PropertyFlag.Native) || ReadOnly.Contains(p.Name.ToString(), StringComparer.OrdinalIgnoreCase))
                throw new CommandException($"{GameValues.Signature(o.Class.Name + ".", p)} is read-only");
            // The engine loads what it says, also a save or a file outside the Maps folder.
            if (Same(prop, "NextURL")) throw new CommandException($"{what} cannot be written: use hp.travel");
            // The engine names the file of the level's state after it.
            if (Same(prop, "LevelEnterText")) throw new CommandException($"{what} cannot be written: the game stores the level under this name");
            if (Commands.Contains(prop, StringComparer.OrdinalIgnoreCase)) throw new CommandException($"{what} cannot be written: the game would save or run console text");
            object written = GameValues.Write(what, p, value);
            CheckLimit(what, written, CallPolicy.PropertyLimit(prop));
            o.SetProp(p.Name.ToString(), written);
        }

        static void CheckLimit(string what, object value, double? max)
        {
            if (max != null && value is float number && !(number >= 0 && number <= max))
                throw new CommandException($"{what} must be from 0 to {max}, got {number.ToString(CultureInfo.InvariantCulture)}");
        }

        // ---- calls ----

        /// <summary>The parameters without the result, and that, or null.</summary>
        internal static (List<UProperty> Parameters, UProperty Result) ParametersOf(UFunction fn)
        {
            var parameters = fn.EnumerateFields<UProperty>().Where(p => p.PropertyFlags.HasFlag(PropertyFlag.Parm)).ToList();
            var result = parameters.Find(p => p.PropertyFlags.HasFlag(PropertyFlag.ReturnParm));
            parameters.Remove(result);
            return (parameters, result);
        }

        public object Call(object actor, string function, object[] args)
        {
            var o = (UEObject)actor;
            string cls = o.Class.Name;
            // Only names that exist: the engine keeps every one it is asked for.
            var functions = MembersOf(o.Class).Functions;
            if (!functions.TryGetValue(function, out string name)) throw new UnknownNameException($"{cls} has no function '{HpLibrary.Short(function)}'", function, functions);
            var fn = _interp.FindEventFunction(o, name) ?? throw new CommandException($"{cls} has no function '{name}' in the state it is in now");
            // An import has no body here: its declaration may be native.
            if (fn.ImportTable != null || !(fn.FunctionFlags.HasFlag(FunctionFlag.Native) ? CallPolicy.MayCallNative(name) : CallPolicy.MayCall(name)))
                throw new CommandException($"{cls}.{fn.Name} is a function of the engine and cannot be called from Lua");
            var (parameters, result) = ParametersOf(fn);
            if (args.Length > parameters.Count) throw new CommandException($"{cls}.{fn.Name} takes {parameters.Count} arguments, got {args.Length}");
            var values = new object[parameters.Count];
            for (int i = 0; i < values.Length; i++)
            {
                if (i < args.Length)
                {
                    string what = $"{cls}.{fn.Name}: argument {i + 1}, {parameters[i].Name}";
                    values[i] = GameValues.Write(what, parameters[i], args[i]);
                    CheckLimit(what, values[i], CallPolicy.ArgumentLimit(name));
                }
                else if (!parameters[i].PropertyFlags.HasFlag(PropertyFlag.OptionalParm))
                    throw new CommandException($"{GameValues.Signature($"{cls}.{fn.Name}: argument {i + 1}, ", parameters[i])} is missing");
            }
            object returned = Scripted(() => _interp.Invoke(o, fn, values));
            return result == null ? null : GameValues.Read(result, returned);
        }

        /// <summary>PlayerPawn.ConsoleCommand, which returns the text instead of showing it.</summary>
        public string Console(string command)
        {
            if (_runtime.PlayerPawn is not { Destroyed: false } player || player.GetProp("Player") is not UEObject) throw new CommandException("hp.console: there is no player");
            string text = command, name = "ConsoleCommand";
            var words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (Same(words[0], "summon"))
            {
                // PlayerPawn.Summon itself: harry has one that only calls itself, without end. It does nothing without cheats, and says nothing.
                if (!player.GetZ("bCheatsEnabled")) throw new CommandException("hp.console: summon works only while bCheatsEnabled of the player is true; hp.spawn always works");
                (text, name) = (words[1], "Summon");
            }
            var fn = Class("PlayerPawn").EnumerateFields<UFunction>().FirstOrDefault(f => Same(f.Name.ToString(), name)) ?? throw new CommandException($"hp.console: PlayerPawn.{name} is missing");
            return Scripted(() => _interp.Invoke(player, fn, text))?.ToString() ?? "";
        }
    }
}
