using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace HPEngine.Lua
{
    /// <summary>What scripts may reach in the game itself. Everything native and every console word is refused unless it is listed here.</summary>
    static class CallPolicy
    {
        static readonly StringComparer AnyCase = StringComparer.OrdinalIgnoreCase;

        /// <summary>
        /// Native functions that a:call may use: they change or read the actor they are called on, and return at once. None names a file, takes
        /// console text, makes or destroys an actor, waits (latent) or repeats a block of script (iterators).
        /// </summary>
        static readonly HashSet<string> Harmless = new(AnyCase)
        {
            // sound
            "PlaySound", "PlayOwnedSound", "StopSound", "ModifySound", "GetSoundDuration", "PlayMusic", "StopMusic", "StopAllMusic", "MakeNoise",
            // animation
            "PlayAnim", "LoopAnim", "TweenAnim", "HasAnim", "IsAnimating", "GetAnimGroup", "BonePos", "BoneRot", "BoneNumber", "BoneName",
            // movement and physics
            "Move", "MoveSmooth", "SetLocation", "SetRotation", "SetBase", "SetPhysics",
            // collision
            "SetCollision", "SetCollisionSize", "GetRenderExtent", "GetWorldCollisionBox",
            // timer and state
            "SetTimer", "IsA", "IsInState", "GetStateName",
            // sight
            "FastTrace", "LineOfSightTo", "CanSee", "PlayerCanSeeMe", "actorReachable", "pointReachable",
        };

        /// <summary>Refused also where a class has a script function of that name.</summary>
        static readonly HashSet<string> Never = new(AnyCase)
        {
            "ConsoleCommand", "SaveConfig", "StaticSaveConfig", "ResetConfig", "ResetKeyboard", "UpdateURL", "SaveGameSaveInfo", "LoadGameSaveInfo", "SaveObjectAsFile",
            "LoadObjectAsFile", "CreateTextureFromBMP", "CreateTextureFromScreenShot", "CopyToClipboard", "PasteFromClipboard", "GetCacheEntry", "MoveCacheEntry",
        };

        /// <summary>Whether a:call may use a function of that name if it is one of the game's scripts.</summary>
        public static bool MayCall(string function) => !Never.Contains(function);

        /// <summary>Whether a:call may use the native function of that name.</summary>
        public static bool MayCallNative(string function) => Harmless.Contains(function);

        /// <summary>
        /// The game's console, and its windows with all that is in them: menus, the key page, text boxes. What their functions pass to each other ends as console
        /// text, a key binding, a setting or in the clipboard, so they and all classes made from them cannot be hooked.
        /// </summary>
        public static readonly string[] Unhookable = { "Console", "UWindowBase" };

        // ---- sizes ----

        /// <summary>
        /// The engine links an actor to every cube of 256 units that it touches: with a size of a million the game would hang and run out of
        /// memory. The largest actors of the game are far smaller than these.
        /// </summary>
        public const double MaxCollisionSize = 4096, MaxDrawScale = 100;
        /// <summary>The most cubes for one actor, however it came to its size: 64 in each direction, more than MaxCollisionSize needs at any angle.</summary>
        public const long MaxCollisionLinks = 64 * 64 * 64;

        /// <summary>The largest value a number may have as an argument of the native function, or null. It may not be negative then.</summary>
        public static double? ArgumentLimit(string function) => AnyCase.Equals(function, "SetCollisionSize") ? MaxCollisionSize : null;

        /// <summary>The same for a property. The others that make an actor's collision larger are const.</summary>
        public static double? PropertyLimit(string property) => AnyCase.Equals(property, "DrawScale") ? MaxDrawScale : null;

        // ---- console ----

        public const double MinSloMo = 0.1, MaxSloMo = 10;
        const int MaxLine = 200;

        /// <summary>The console words, each with what must follow it. The Cam_ words are the game's own camera commands.</summary>
        static readonly Dictionary<string, Func<string[], bool>> Words = Table();

        static Dictionary<string, Func<string[], bool>> Table()
        {
            static bool None(string[] rest) => rest.Length == 0;
            static Func<string[], bool> One(Func<string, bool> fits) => rest => rest.Length == 1 && fits(rest[0]);
            var words = new Dictionary<string, Func<string[], bool>>(AnyCase)
            {
                ["slomo"] = One(word => Number(word) is >= MinSloMo and <= MaxSloMo),
                ["summon"] = One(IsClass),
                ["BehindView"] = One(IsBool),
                ["ViewSelf"] = None,
                ["ViewClass"] = One(IsClass),
                ["Cam_Mode"] = One(IsName),
                ["Cam_Target"] = One(IsName),
                ["Cam_SyncPos"] = One(IsBool),
                ["Cam_SyncRot"] = One(IsBool),
            };
            foreach (string word in new[] { "MinPitch", "MaxPitch", "XOffset", "YOffset", "ZOffset", "Distance", "RotStepYaw", "RotStepPitch", "RotStepRoll", "RotTightness", "RotSpeed",
                "MoveBackTightness", "MoveTightness", "MoveSpeed", "Yaw", "Pitch", "Roll", "FOV" })
                words["Cam_" + word] = One(value => Number(value) != null);
            return words;
        }

        /// <summary>Whether the line is one console command of the list, with fitting words after it.</summary>
        public static bool MayRunConsole(string line)
        {
            if (line == null || line.Length > MaxLine || line.Any(c => c is < ' ' or > '~' or '|' or ';' or '"')) return false;
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words.Length > 0 && Words.TryGetValue(words[0], out var fits) && fits(words[1..]);
        }

        /// <summary>
        /// The same for the scripts of the game while a mod runs. They may also store the state of the level, as they do at every door: it goes
        /// to a file of the game's cache that is named after the level. The engine refuses any other name than that of the loaded map. The console itself turns
        /// the sounds off and on while a cut-scene is skipped.
        /// </summary>
        public static bool MayScriptsRunConsole(string line) => MayRunConsole(line) || line != null && ScriptLines.Contains(line);
        static readonly HashSet<string> ScriptLines = new(AnyCase) { "SavePActors", "MuteSounds", "UnmuteSounds" };

        /// <summary>The console's word for a level change, for which there is hp.travel.</summary>
        public static bool IsOpen(string line) => line.TrimStart(' ') is var text && text.StartsWith("open", StringComparison.OrdinalIgnoreCase) && (text.Length == 4 || text[4] == ' ');

        /// <summary>For the error message.</summary>
        public static string ConsoleWords => string.Join(", ", Words.Keys.Where(word => !word.StartsWith("Cam_", StringComparison.Ordinal))) + " and the Cam_ words";

        static double? Number(string word)
            => double.TryParse(word, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out double value) && Math.Abs(value) <= 1e6 ? value : null;

        static bool IsBool(string word) => word is "0" or "1" || word.Equals("true", StringComparison.OrdinalIgnoreCase) || word.Equals("false", StringComparison.OrdinalIgnoreCase);

        static bool IsName(string word) => (char.IsAsciiLetter(word[0]) || word[0] == '_') && word.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

        /// <summary>Class or Package.Class.</summary>
        static bool IsClass(string word) => word.Split('.') is { Length: <= 2 } parts && parts.All(part => part.Length > 0 && IsName(part));
    }
}
