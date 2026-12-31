// NOT ORIGINAL (touch controls, author 2026-12-29): what the on-screen controls of HP3 need to know about the game, read
// from its state on the Core thread after a tick. HP3 has no WorldFrame; this is its WorldFrame.PlayerControl, SkipButton
// and Loading. Reads only.
using UELib.Core;

namespace HP1.UEScript
{
    public static class UEHp3TouchState
    {
        // The gamepad button that skips or leaves right now, or -1. B is Enter in the game (UEInput.VirtualOf), and the
        // shipped defuser.ini binds Enter=Use | BypassCutscene | EndCreaturePossess. PadEast when one of the two would act:
        //   BypassCutscene (kwGame.KWHud -> CutFactory.BypassCutscene -> KWCutScene.ForceFinish): a CutFactory exists and
        //     KWCutScene.default.LastTriggeredCutscene is in a cut-scene (bInCutScene) that allows it (bNoBypass false);
        //   EndCreaturePossess (HGame.HPHeroController): the controller is not in PlayerFlappingHippo (empty there), not
        //     bInCutScene(true) (bStasis, no Pawn, the last cut-scene still running), the pawn's AllowEndPossess(true) and
        //     the EndPossess of the pawn's class would act (AviforPawn, LapiforPawn, SuperChickenPawn; the conditions below
        //     are those functions').
        // -1 while a GUI page is open (Enter is the page's).
        public static int SkipButton(UEHp3Map map) => Read(map, out _, out _, out _);

        // What the on-screen controls may show and take.
        //   Loading: a frame of LoadMap (UEHp3Game.PresentLoading hands it over): the level does not tick and no input is
        //     read until the load ends; no control is drawn and every finger lets go.
        //   Play: the player moves the character: no GUI page is open and kwGame.KWHeroController.bInCutScene() is false,
        //     i.e. not (bStasis or Pawn == None). A cut-scene that takes the hero sets exactly these on the player's
        //     controller (kwGame.KWCutController possessing the pawn: PendingController.bStasis = true, .Pawn = None, and
        //     back in its unpossess: bStasis = false, SwitchToPawn); the script's own Fire / AltFire / WingFlap test the
        //     same function. A cut-scene that leaves the hero alone leaves Play true, as the game leaves him movable.
        //   Skip: SkipButton above.
        //   Flying: the controller is in the script state the original flies in - HGame.HPHeroController PlayerFlapping
        //     (AviforPawn.OnEvent('GoActive') sends the controller there; its PlayerTick feeds the pawn's aForward) or
        //     PlayerFlappingHippo, which extends it (SuperChickenPawn; in no shipped map). On the ground too while mounted:
        //     Jump is the take-off flap there.
        //   CanFire (with Flying): the flying pawn's Fire does something or is the dragon's. AviforPawn.PressedFire breathes
        //     only with FlameAmmo > 0; which of the two riders an AviforPawn is, the script itself tells by
        //     bUseAccelForFlap (AllowEndPossess: refused with it - Buckbeak, HP3_COMC's placed pawn; the dragon a
        //     DraconisForsStatue spawns has the class default, false, and keeps the button before it picks up its ammo).
        //   MenuExit (NOT ORIGINAL, author 2026-12-30; WorldFrame.MenuExit is HP1 / HP2's): a GUI page is open and it has
        //     a control of its own to click (a shown, enabled component with OnClick / OnMousePressed bound), so the
        //     phones' Menu button (Escape) is not shown. The shipped page without one is HPPageCredits: Escape alone.
        //   A HUD movie on screen (NOT ORIGINAL, author 2026-12-30; the logos of HP_Preamble): the frame is the movie's, so
        //     nothing is played and nothing needs Escape - Play false, no Skip, MenuExit true: no control is drawn over it,
        //     and a finger is the mouse, whose left button skips the movie (UEHp3Movie.IsSkipKey).
        public readonly record struct Controls(bool Loading, bool Play, int Skip, bool Flying = false, bool CanFire = false, bool MenuExit = false);
        public static readonly Controls Loading = new(true, false, -1);
        public static Controls Of(UEHp3Map map)
        {
            int skip = Read(map, out _, out _, out bool play);
            var (flying, canFire) = Flight(map);
            bool exit = UE2Gui.ActiveController(map.Master)?.GetProp("ActivePage") is UEObject page && UE2Gui.HasClickTarget(page);
            if (UEHp3Movie.SkippableMoviePlays(map.Info)) return new(false, false, -1, MenuExit: true);
            return new(false, play, skip, flying, canFire, exit);
        }

        static (bool Flying, bool CanFire) Flight(UEHp3Map map)
        {
            if (map.Viewport?.GetProp("Actor") is not UEObject pc || pc.GetProp("Pawn") is not UEObject pawn
                || !(Is(pc.CurrentStateName, "PlayerFlapping") || Is(pc.CurrentStateName, "PlayerFlappingHippo"))) return (false, false);
            return (true, System.Convert.ToInt32(pawn.GetProp("FlameAmmo") ?? 0) > 0 || !pawn.GetZ("bUseAccelForFlap"));
        }

        // A check's line (HP3_TOUCH_AUDIT=1): the button and what it was decided from.
        public static string Audit(UEHp3Map map)
        {
            int b = Read(map, out UEObject last, out UEObject pawn, out bool play);
            var (flying, canFire) = Flight(map);
            var of = Of(map);   // what the controls get: a HUD movie on screen takes play and the buttons away
            return $"{of.Skip}; play {of.Play}; flying {flying} canFire {canFire}; menu exit {of.MenuExit}; movie {UEHp3Movie.SkippableMoviePlays(map.Info)}; controller '{(map.Viewport?.GetProp("Actor") as UEObject)?.CurrentStateName}'; last cut-scene {last?.GetProp("Name") ?? "none"} bInCutScene={last?.GetZ("bInCutScene")} bNoBypass={last?.GetZ("bNoBypass")}; "
                + $"pawn {pawn?.Class?.Name ?? "none"} state '{pawn?.CurrentStateName}'{(UE2Gui.ActiveController(map.Master) is not { } ctl ? "" : $"; a GUI page is open: {(ctl.GetProp("ActivePage") as UEObject)?.Class?.Name}")}";
        }

        static int Read(UEHp3Map map, out UEObject last, out UEObject pawn, out bool play)
        {
            last = pawn = null; play = false;
            UEObject pc = map.Viewport?.GetProp("Actor") as UEObject, cutFactory = null, anyCut = null;
            if (pc is null) return -1;
            pawn = pc.GetProp("Pawn") as UEObject;
            foreach (UEObject a in map.Level.Actors)
            {
                if (a is null) continue;
                if (cutFactory is null && UEInterpreter.ClassIsA(a.Class, "CutFactory")) cutFactory = a;
                if (anyCut is null && UEInterpreter.ClassIsA(a.Class, "KWCutScene")) anyCut = a;
            }
            UClass cutClass = anyCut?.Class;
            while (cutClass is not null && !string.Equals(cutClass.Name, "KWCutScene", System.StringComparison.OrdinalIgnoreCase)) cutClass = cutClass.Super as UClass;
            last = cutClass is null ? null : map.Interp.GetClassDefault(cutClass, "LastTriggeredCutscene") as UEObject;
            if (UE2Gui.ActiveController(map.Master) is not null) return -1;
            play = !pc.GetZ("bStasis") && pawn is not null;
            bool inCut = last is not null && last.GetZ("bInCutScene");
            if (cutFactory is not null && inCut && !last.GetZ("bNoBypass")) return UEInput.PadEast;

            if (pawn is null || inCut || pc.GetZ("bStasis") || Is(pc.CurrentStateName, "PlayerFlappingHippo")) return -1;
            float now = UEInterpreter.AsFloat((pawn.GetProp("Level") as UEObject)?.GetProp("TimeSeconds") ?? 0f);
            UEObject p = pawn;
            float F(string k) => UEInterpreter.AsFloat(p.GetProp(k) ?? 0f);
            bool old = now - F("CreationTime") > 1f;
            if (UEInterpreter.ClassIsA(pawn.Class, "AviforPawn"))
                return !Is(pawn.CurrentStateName, "StateFlameshoot") && !pawn.GetZ("bUseAccelForFlap")
                    && !(now - F("FlameStartShootingTime") < 3f) && old ? UEInput.PadEast : -1;
            if (UEInterpreter.ClassIsA(pawn.Class, "LapiforPawn"))
            {
                if (Is(pawn.CurrentStateName, "stateDig")) return -1;
                if (Is(pawn.CurrentStateName, "stateFadeIn")) return UEInput.PadEast;   // its EndPossess destroys the pawn, no test
                int phys = System.Convert.ToInt32(pawn.GetProp("Physics") ?? 0);
                return pawn.GetZ("bIsMainPlayer") && !(now - F("CreationTime") < 1f)
                    && !(phys == 2 || (phys == 1 && now - F("fLastLandedTime") < 1f)) ? UEInput.PadEast : -1;
            }
            if (UEInterpreter.ClassIsA(pawn.Class, "SuperChickenPawn"))
                return pawn.GetZ("bIsMainPlayer") && !(now - F("CreationTime") < 1f) ? UEInput.PadEast : -1;
            return -1;
        }

        static bool Is(string a, string b) => string.Equals(a, b, System.StringComparison.OrdinalIgnoreCase);
    }
}
