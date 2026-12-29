using System;
using System.Collections.Generic;
using System.Linq;
using HP1.UEScript;

namespace HPEngine.Lua
{
    /// <summary>
    /// Turns what the game loop reports into calls of a LuaHost in the right order: level changes, then keys, then the tick. No exception
    /// leaves this class. Use from the game-logic thread only.
    /// </summary>
    public sealed class LuaDriver
    {
        /// <summary>The console draws its text every frame: what one answer may add to it. The log gets everything.</summary>
        const int MaxShownLines = 20, MaxShownLength = 500;
        /// <summary>What a console line can begin with to be ours.</summary>
        internal static readonly string[] Words = { "lua", "luamods", "luareload", "luaallow", "luadeny" };

        readonly LuaHost _host;
        readonly Action<string> _log;
        readonly Func<string> _levelName;
        readonly Func<bool> _leaving;
        /// <summary>Keys can arrive in the middle of a level load, so they wait for the next tick.</summary>
        readonly Queue<(string Name, bool Pressed)> _keys = new();
        readonly HashSet<string> _faults = new();
        /// <summary>The level the mods were told about, by identity.</summary>
        object _level;
        string _name;
        /// <summary>Given a console line, what the player has just typed and confirmed with Enter if that is this line, else null: UETypedLine.Entered.</summary>
        public Func<string, string> Typed { get; init; }
        /// <summary>Asks the player outside the game, where no script can change what they see. True: allow. Null: there is no window for it.</summary>
        public Func<string, bool?> Ask { get; init; }
        /// <summary>Tells the player something in the same way.</summary>
        public Action<string> Show { get; init; }
        /// <summary>What the last luadeny did, for the console.</summary>
        string _denied = "";
        /// <summary>The player has entered a line that is no luadeny. If one reaches the console all the same, a window may say so, once.</summary>
        bool _otherLine;

        /// <param name="levelName">Name of the current level.</param>
        /// <param name="leaving">Whether a change of level has been asked for and has not happened yet. Nothing runs for the old level then.</param>
        public LuaDriver(LuaHost host, Func<string> levelName, Func<bool> leaving, Action<string> log)
        {
            _host = host;
            _levelName = levelName;
            _leaving = leaving;
            _log = SafeLog(log);
        }

        /// <summary>The same log, for places an exception must not leave: a line that cannot be written is lost.</summary>
        public static Action<string> SafeLog(Action<string> log) => line =>
        {
            try { log(line); }
            catch (Exception) { }
        };

        public void Start() => Guarded(_host.Start);

        public void KeySeen(string name, bool pressed) => _keys.Enqueue((name, pressed));

        /// <summary>The level is about to be torn down.</summary>
        public void LevelEnding()
        {
            if (_level == null) return;
            _level = null;
            Guarded(() => _host.LevelEnd(_name));
        }

        /// <summary>The game made or destroyed an actor. Costs one check while nobody listens. Not told: what happens while a level loads or ends.</summary>
        public void ActorSpawned(object actor) { if (_host.HearsSpawned && _level != null) Tell(_host.ActorSpawned, actor); }
        public void ActorDestroyed(object actor) { if (_host.HearsDestroyed && _level != null) Tell(_host.ActorDestroyed, actor); }

        void Tell(Action<object> raise, object actor) => Guarded(() => { if (!_leaving()) raise(actor); });

        /// <summary>
        /// The start of a game tick. A level not seen before starts here, so its actors must be ready. One that is being left already does
        /// not: the launcher's "Load Game" starts a map and loads the save over it before the first tick.
        /// </summary>
        public void Tick(object level, bool fromSave, bool paused, float dt) => Guarded(() =>
        {
            if (!ReferenceEquals(level, _level))
            {
                LevelEnding();   // normally reported before
                if (level != null && !_leaving())
                {
                    _level = level;
                    _name = _levelName();
                    _host.LevelStart(fromSave);
                }
            }
            _host.ReportTime();
            if (_level == null) return;
            while (_keys.Count > 0 && !_leaving())
            {
                var (name, pressed) = _keys.Dequeue();
                _host.Raise("key", name, pressed);
            }
            if (!paused && !_leaving()) _host.Tick(dt);
        });

        /// <summary>Runs a typed console line and returns the lines to show, or null if its first word is not one of ours.</summary>
        public IReadOnlyList<string> Console(string line)
        {
            line = line.Trim();
            int space = line.IndexOfAny(new[] { ' ', '\t' });
            string word = (space < 0 ? line : line.Substring(0, space)).ToLowerInvariant();
            if (!Words.Contains(word)) return null;
            string answer = "";
            _log("[lua] > " + LuaHost.OneLine(LogLimit.Cut(line)));
            Guarded(() => answer = word switch
            {
                "lua" => space < 0 ? "usage: lua <code>" : _host.RunConsole(line.Substring(space + 1)),
                "luamods" => ListMods(),
                "luaallow" or "luadeny" => Network(word, line),
                _ => ReloadAll(),
            });
            if (answer.Length == 0) return Array.Empty<string>();
            var lines = answer.Split('\n').Select(text => text.TrimEnd('\r')).ToList();
            foreach (string text in lines) _log("[lua] " + LuaHost.OneLine(LogLimit.Cut(text)));
            if (lines.Count > MaxShownLines)
            {
                lines.RemoveRange(MaxShownLines, lines.Count - MaxShownLines);
                lines.Add("... (the rest is in the log)");
            }
            return lines.Select(text => text.Length > MaxShownLength ? text.Substring(0, MaxShownLength) + "..." : text).ToArray();
        }

        /// <summary>
        /// Gets each line the player has typed when Enter arrives, before the game: UETypedLine.LineEntered. luadeny acts here and only here, so that no mod
        /// can keep the player from it.
        /// </summary>
        public void LineEntered(string line) => Guarded(() =>
        {
            _otherLine = !line.StartsWith("luadeny", StringComparison.OrdinalIgnoreCase) || line.Length > 7 && line[7] != ' ';
            if (_otherLine) return;
            string name = line.Substring(7).Trim();
            _denied = name.Length == 0 ? "usage: luadeny <mod>" : _host.DenyNetwork(name);
            _log("[lua] luadeny: " + LuaHost.OneLine(_denied));
            Show?.Invoke(_denied);
        });

        /// <summary>Only the player allows a mod to use the network. Scripts can change the text of the console, so what counts is what was typed.</summary>
        string Network(string word, string line)
        {
            if (UEModGuard.Active) return $"{word} cannot be used by a mod";
            line = Typed?.Invoke(line);
            if (line == null)
            {
                string rule = $"{word} must be typed by hand, all of it, and then Enter: not pasted, taken from the lines before, or changed with the arrow keys";
                // Who believes that the mod is denied now must hear that it is not, where no mod can hide it.
                if (word == "luadeny" && _otherLine) Show?.Invoke($"Nothing was changed. {rule}.\n\nType the line again.");
                _otherLine = false;
                return rule;
            }
            if (word == "luadeny") return _denied;
            string name = line.Substring(word.Length).Trim();
            return name.Length == 0 ? "usage: luaallow <mod>" : _host.AllowNetwork(name, Ask);
        }

        string ListMods() => _host.Mods.Count == 0 ? "no Lua mods"
            : string.Join("\n", _host.Mods.Select(mod => mod.Name + About(mod.Name, mod.Manifest) + ": " + mod.State switch
            {
                LuaModState.Running => mod.Error == null ? "running" : "running, last error: " + mod.Error,
                LuaModState.Failed => "stopped, " + mod.Error,
                _ => "not started, " + mod.Error,
            }));

        /// <summary>" (Night Mode 1.2 by Ann)": what mod.ini adds to the folder name.</summary>
        static string About(string folder, ModManifest manifest)
        {
            if (manifest == null) return "";
            string about = string.Join(" ", new[] { manifest.Name == folder ? "" : manifest.Name, manifest.Version, manifest.Author.Length == 0 ? "" : "by " + manifest.Author }
                .Where(text => text.Length > 0));
            return about.Length == 0 ? "" : $" ({about})";
        }

        string ReloadAll()
        {
            foreach (var mod in _host.Mods) _host.Reload(mod.Name);
            return _host.Mods.Count == 0 ? ListMods() : "the Lua mods load again when the game goes on; luamods shows the result";
        }

        /// <summary>Script errors never get here. What does is a fault of ours: logged once each, and the game goes on.</summary>
        public void Guarded(Action action)
        {
            try { action(); }
            catch (Exception e)
            {
                if (_faults.Add(e.GetType().Name + e.Message)) _log("[lua] internal error: " + e);
            }
        }
    }
}
