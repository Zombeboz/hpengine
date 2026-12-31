using System;
using System.Linq;

namespace HP1.UEScript
{
    // NOT ORIGINAL (Lua): what the engine refuses while code of a mod runs, also when a script of the game asks for it on the mod's behalf:
    // console text that is not on the list, saves, settings, the clipboard and travel to anything but a map. Without mods Active is
    // never true and everything is as it was.
    public static class UEModGuard
    {
        // Per thread: only the thread that runs the mod is guarded, not one that saves the player's settings meanwhile.
        [ThreadStatic] static bool _active;

        public static bool Active => _active;

        /// <summary>The lists, from the mod host. Without one nothing is allowed.</summary>
        public static Func<string, bool> MayRunConsole, MayTravel;
        /// <summary>Hears what was refused. Must not throw.</summary>
        public static Action<string> Refused;
        /// <summary>The guard was turned on (true) or off. Must not throw.</summary>
        public static Action<bool> Switched;

        /// <summary>Runs work that a mod caused but does not pay for with its time and memory, or not the first time. From the mod host.</summary>
        public static Action<Action> Uncharged;

        /// <summary>Guards until the result is disposed. May be nested.</summary>
        public static Scope Enter() => new(true);

        /// <summary>The same for a stretch in which the game goes on by itself, such as the function a hook stands in for: not guarded.</summary>
        public static Scope Lift() => new(false);

        public readonly ref struct Scope
        {
            readonly bool _outer;

            internal Scope(bool active)
            {
                _outer = _active;
                try { Turn(active); }
                catch
                {
                    _active = _outer;   // there is no scope then that would turn it back
                    throw;
                }
            }

            public void Dispose() => Turn(_outer);

            static void Turn(bool active)
            {
                if (_active == active) return;
                _active = active;
                Switched?.Invoke(active);
            }
        }

        /// <summary>Whether this must not happen now.</summary>
        public static bool Refuses(string what)
        {
            if (!_active) return false;
            Refused?.Invoke(what);
            return true;
        }

        public static bool RefusesConsole(string line) => _active && MayRunConsole?.Invoke(line) != true && Refuses("console: " + line);

        public static bool RefusesTravel(string url) => _active && MayTravel?.Invoke(url) != true && Refuses("travel: " + url);

        // ---- while mods are loaded, also when none runs: a script of the game may pass on what a mod has changed before ----

        /// <summary>Whether there is a mod host. Without one the engine does everything as if this file were not there.</summary>
        public static bool Loaded => MayRunConsole is not null;

        static bool Tell(string what)
        {
            Refused?.Invoke(what);
            return true;
        }

        /// <summary>A line of the game's console runs if it is on the list or if the player has just typed it.</summary>
        public static bool RefusesTyped(string line, UETypedLine typed)
            => Loaded && !MayRunConsole(line) && typed?.Entered(line) is null && Tell("not typed: " + line);

        /// <summary>
        /// Scripts bind keys only as the key page of HP2's menu does it (FEInputPage.SetKey): SET Input, a key, and its actions with | between them. Each is an
        /// alias, a "button" of the player, or what the key does already. isKey: whether there is a key of that name.
        /// </summary>
        public static bool RefusesBinding(string line, UEInput input, Func<string, bool> isKey) => Loaded && BindingRefused(line, input, isKey);

        // Apart: its lambdas make an object on entry, and without mods every console command of a script comes by.
        static bool BindingRefused(string line, UEInput input, Func<string, bool> isKey)
        {
            if (line is null || !UEConsoleCommand.ParseCommand(line, "SET", out string tail)) return false;
            int at = 0;
            string cls = UEExecChain.ParseToken(tail, ref at, 0x100, useEscape: true);
            if (!cls.Split('.', ':')[^1].Equals("Input", StringComparison.OrdinalIgnoreCase)) return false;
            string[] words = tail.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string bound = null;
            if (words[0].Equals("Input", StringComparison.OrdinalIgnoreCase) && words.Length > 1 && isKey(words[1]))
            {
                input?.TryGetBinding(words[1], out bound);
                string[] now = Actions(bound);
                if (words.Length == 2 || Actions(words[2]).All(action => now.Contains(action, StringComparer.OrdinalIgnoreCase) || input?.TryGetAlias(action, out _) == true || IsButton(action)))
                    return false;
            }
            return Tell("key binding: " + line);

            static string[] Actions(string text) => (text ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            static bool IsButton(string action) => action.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: 2 } parts
                && parts[0].Equals("Button", StringComparison.OrdinalIgnoreCase) && parts[1].All(char.IsAsciiLetterOrDigit);
        }

        /// <summary>The clipboard is the player's: it works while they really hold Ctrl, and not in a call that a hook of a mod is part of.</summary>
        public static bool RefusesClipboard(UEInput input)
            => Refuses("the clipboard") || Loaded && (UEScriptHooks.Running || input?.DeviceDown?.Invoke("Ctrl") != true) && Tell("the clipboard, without Ctrl held");
    }
}
