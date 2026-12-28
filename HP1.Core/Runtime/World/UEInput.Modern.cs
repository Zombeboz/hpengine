// Modern keyboard/mouse binding preset layered on top of DefUser.ini after LoadBindings.
//
// Only real commands supported by each game's shipped DefUser.ini / scripts are bound:
//   - HP1: AltFire casts; bBroom* drives flight; Escape reaches FEBook.EscFromConsole in HPConsole.KeyEvent
//          (no general interact, potion, map, or pause command exists in HP1 DefUser.ini).
//   - HP2: AltFire casts; bBroom*, bSpellBallAction, bSpellLesson*, bDuel*, bVendorReply, bDrinkWiggenwell,
//          bOpenMap, and bSkipCutScene are supported; Escape reaches FEBook.EscFromConsole in HPConsole.KeyEvent.
//   - HP3: Fire casts; Jump/EndCOMCPopup/WingFlap/bWingFlap, Zoom, Use/BypassCutscene/EndCreaturePossess,
//          ShowMap, ShowMenu, Walking, and MouseX/MouseY (with Count bXAxis/bYAxis) are supported.
using System.Collections.Generic;

namespace HP1.UEScript
{
    public sealed partial class UEInput
    {
        public enum KeyboardPreset { Modern, Classic, Custom }

        // The frontend selects once per process. Core-only tools keep their supplied bindings.
        public static KeyboardPreset Preset { get; set; } = KeyboardPreset.Custom;

        internal void LoadGameBindings(IEnumerable<KeyValuePair<string, string>> section,
            UEEdition.Game game)
        {
            LoadBindings(section);
            if (Preset != KeyboardPreset.Modern) return;
            switch (game)
            {
                case UEEdition.Game.HP1:
                    SetBinding("W", "MoveForward | Button bBroomPitchUp");
                    SetBinding("S", "MoveBackward | Button bBroomPitchDown");
                    SetBinding("A", "StrafeLeft | Button bBroomYawLeft");
                    SetBinding("D", "StrafeRight | Button bBroomYawRight");
                    SetBinding("Space", "Jump");
                    SetBinding("RightMouse", "Button bBroomBoost");
                    SetBinding("Shift", "Button bBroomBrake");
                    break;
                case UEEdition.Game.HP2:
                    // Keep arrow keys for lessons too. Jump includes the spell ball action.
                    SetBinding("W", "MoveForward | Button bBroomPitchUp | Button bSpellLessonUp");
                    SetBinding("S", "MoveBackward | Button bBroomPitchDown | Button bSpellLessonDown");
                    SetBinding("A", "StrafeLeft | Button bBroomYawLeft | Button bSpellLessonLeft");
                    SetBinding("D", "StrafeRight | Button bBroomYawRight | Button bSpellLessonRight");
                    SetBinding("Space", "Jump | Button bBroomAction");
                    SetBinding("RightMouse", "Button bBroomAction | Button bDuelCycleSpell");
                    SetBinding("Q", "Button bDrinkWiggenwell");
                    SetBinding("M", "Button bOpenMap");
                    break;
                case UEEdition.Game.HP3:
                    SetBinding("RightMouse", "Zoom");
                    SetBinding("E", "Use | BypassCutscene | EndCreaturePossess");
                    SetBinding("M", "ShowMap");
                    break;
            }
        }
    }
}
