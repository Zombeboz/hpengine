using System;
using System.Collections.Generic;

namespace HP1.UEScript
{
    // NOT ORIGINAL (author 2026-12-29; DECISIONS 2026-12-29 "HP1 default keyboard layout"; improvements list in
    // audit/DEFERRED_DEBT_2026-10-04.md). HP1 only.
    //
    // The shipped HP1 DefUser.ini (US 1.53, the UK "Fix", a modified re-release and the RU edition carry the same lines)
    // binds movement to the arrow keys only: W=, S=, D=, Space= and Shift= are empty and A=Button bBroomBoost. HP2 and HP3 ship
    // W/A/S/D. Here HP1's default layout gets W/A/S/D and Space NEXT TO the arrows: W, S, A, D take the install file's own
    // Up, Down, Left, Right lines (an exact mirror: RotLeft | StrafeLeft | Button bBroomYawLeft and so on), Space takes
    // Jump. Broom boost leaves A (A is a movement key now: the one shipped key that lost its command) and gets Shift
    // (shipped empty; author 2026-12-29); it also stays on RightMouse, where the shipped file already has it. Ctrl
    // (shipped Ctrl=Jump) loses Jump and is left empty (author 2026-12-29, "just remove Ctrl"): the default Jump keys are
    // RightMouse and Space, the two the Controls page's Jump row can show. Arrows and the mouse keep their shipped lines.
    //
    // HOW: the install's DefUser.ini as the process config reads it (UELevelRuntime.AppInit) gets these values IN MEMORY;
    // the file is never written. Everything above the config then follows by itself: the player's saved overlay
    // (<game>/HPEngineData/DefUser.ini, written only by SET Input for the key it names) wins key by key, a key the player
    // cleared is saved as empty and stays cleared, PlayerPawn.ResetKeyboard (drop the overlay) gives this layout, and the
    // Controls page (KEYBINDING) shows it.
    //
    // RULE PER KEY: the default applies only where the install file's line is exactly the original's shipped line (below).
    // A mod whose DefUser.ini binds the key to anything else keeps its binding; a mod that emptied the arrow gets nothing
    // on the letter.
    internal static class UEHp1KeyboardDefaults
    {
        // Key, the original's shipped line, and where the port default comes from: the install file's line of an arrow
        // key, or (Space, Shift, Ctrl) a command; Ctrl's is empty: the key is unbound.
        static readonly (string Key, string Shipped, string MirrorOf, string Command)[] Keys =
        {
            ("W", "", "Up", null),
            ("S", "", "Down", null),
            ("A", "Button bBroomBoost", "Left", null),
            ("D", "", "Right", null),
            ("Space", "", null, "Jump"),
            ("Shift", "", null, "Button bBroomBoost"),
            ("Ctrl", "Jump", null, ""),
        };

        // Applies the layout to the install's user ini; returns the keys that now carry a port default.
        internal static HashSet<string> Apply(UEIniFile user, UEEdition.Game game)
        {
            var applied = new HashSet<string>(UEPropNameComparer.Instance);
            if (user is null || game != UEEdition.Game.HP1) return applied;
            foreach (var (key, shipped, mirrorOf, command) in Keys)
            {
                if (!string.Equals(user.Get(UEConsoleCommand.InputSection, key) ?? "", shipped, StringComparison.OrdinalIgnoreCase)) continue;
                string value = mirrorOf is null ? command : user.Get(UEConsoleCommand.InputSection, mirrorOf);
                if (mirrorOf is not null && string.IsNullOrEmpty(value)) continue;
                user.SetPortDefault(UEConsoleCommand.InputSection, key, value);
                applied.Add(key);
            }
            return applied;
        }

        // Whether `key` runs its port default right now: applied to the install values and not saved by the player.
        internal static bool InEffect(UEConfig config, string key)
            => config?.Hp1KeyboardDefaults is { } applied && applied.Contains(key)
               && !config.HasOverlay(UEConfig.ScopeUser, UEConsoleCommand.InputSection, key);
    }
}
