using System;

namespace HP1.UEScript
{
    // HP2 HUD scale (DECISIONS 2026-12-18 "HP2 HUD scale", author «Делай Cc, но поправь раскладку на «Меньше»»; NOT ORIGINAL,
    // improvements list). The shipped HUD lays its items out in a 640 x 480 frame scaled by the canvas WIDTH:
    // HudItemManager.GetScaleFactor(Canvas) = SizeX / 640, StatusGroup.GetScaleFactor(nCanvasSizeX) = nCanvasSizeX / 640,
    // Canvas.GetHudScaleFactor() = SizeX / 640, positions and sizes multiplied by it. On a canvas wider than 4:3 the frame is
    // taller than the canvas (the duel's spell column runs over the enemy bar, as in the original at any wide mode), and under
    // Interface Size (D-44: the canvas is screen / s) the scale cancels the step (icons are screenW / 640 px per texel at every
    // step). The port:
    // 1. scale f = min(canvas height, the Standard step's canvas height) / 480: from the height (at 4:3 the shipped value),
    //    following Smaller, never above Standard (a larger HUD than Standard's fills the 4:3 height and overlaps again);
    // 2. the frame (640 f x 480 f) is smaller than the canvas on a wide screen and at Smaller; the script places most items
    //    from the canvas's edges (SizeX - k f, SizeY - k f, SizeX / 2) or from the top-left corner (k f, small k), which keep
    //    their places. The items it places at frame coordinates far from the top-left corner are moved by the canvas's extra
    //    width / height, so each keeps its place next to the items it is laid out with (the same corner as at 4:3):
    //    the duel's spell column (SpellSelector, y 175..379 of 480, above the bottom-anchored enemy bar: bottom-left);
    //    the Quidditch score (QuidScoreManager.DrawQuidScore, x 520 / 578 of 640), the stars (StatusGroupStars, x 490) and
    //    the wizard cards (StatusGroupWizardCards, x 416), beside the house points at the right edge (top-right).
    //    Every other frame position is near the top-left corner (x <= 25, y <= 290 on the left: bolts, beans, locks, Quidditch
    //    gear, magic strength, muggle meter) and keeps it.
    // At 4:3 Standard / Larger the frame is the canvas: the shipped layout, the extra is 0.
    public static partial class UEPortScriptOverrides
    {
        // The HUD scale for a canvas `canvasY` rows high (1. above).
        static float Hp2HudScale(UEInterpreter interp, int canvasY)
        {
            int standard = (interp.Natives as UENativesCore)?.FrameProducer?.StandardCanvasY ?? canvasY;
            return Math.Min(canvasY, standard > 0 ? standard : canvasY) / 480f;
        }

        // The canvas's extra width / height over the frame (2. above), whole canvas units.
        static int Hp2HudExtra(int canvasSize, int frameSize, float scale) => Math.Max(0, (int)MathF.Round(canvasSize - frameSize * scale));

        static int CanvasInt(UEObject canvas, string prop) => canvas.GetI(prop);

        // HudItemManager.GetScaleFactor(Canvas Canvas): Canvas.SizeX / 640 in the original.
        static object Hp2HudItemScale(UEInterpreter interp, UEObject self, object[] args, Func<object> original)
        {
            Hp2HudBranch("hud_item_scale");
            return args is { Length: > 0 } && args[0] is UEObject c ? Hp2HudScale(interp, CanvasInt(c, "SizeY")) : original();
        }

        // Canvas.GetHudScaleFactor(): SizeX / 640 in the original (CountdownTimerManager, VendorManager).
        static object Hp2CanvasHudScale(UEInterpreter interp, UEObject self, object[] args, Func<object> original)
        {
            Hp2HudBranch("canvas_hud_scale");
            return Hp2HudScale(interp, CanvasInt(self, "SizeY"));
        }

        // StatusGroup.GetScaleFactor(int nCanvasSizeX): nCanvasSizeX / 640 in the original. The height is the status manager's
        // nCanvasSizeY (StatusManager.RenderHudItemManager stores the canvas's SizeX / SizeY every frame, before its groups draw);
        // before the first HUD frame (0) the frame producer's canvas.
        static object Hp2StatusGroupScale(UEInterpreter interp, UEObject self, object[] args, Func<object> original)
        {
            Hp2HudBranch("status_group_scale");
            int y = self.GetProp("smParent") is UEObject sm ? sm.GetI("nCanvasSizeY") : 0;
            if (y <= 0) y = (interp.Natives as UENativesCore)?.FrameProducer?.ViewportY ?? 0;
            return y > 0 ? Hp2HudScale(interp, y) : original();
        }

        // SpellSelector.RenderHudItemManager: the column drawn with the canvas origin moved down by the extra height (bottom-left).
        static object Hp2SpellColumn(UEInterpreter interp, UEObject self, object[] args, Func<object> original)
        {
            if (args is not { Length: > 0 } || args[0] is not UEObject c) return original();
            int extra = Hp2HudExtra(CanvasInt(c, "SizeY"), 480, Hp2HudScale(interp, CanvasInt(c, "SizeY")));
            Hp2HudBranch(extra > 0 ? "spell_column_moved" : "spell_column_in_place");
            return HudWithOrigin(c, "OrgY", extra, original);
        }

        // QuidScoreManager.DrawQuidScore(Canvas Canvas): the two score icons drawn with the origin moved right by the extra width.
        static object Hp2QuidScore(UEInterpreter interp, UEObject self, object[] args, Func<object> original)
        {
            if (args is not { Length: > 0 } || args[0] is not UEObject c) return original();
            int extra = Hp2HudExtra(CanvasInt(c, "SizeX"), 640, Hp2HudScale(interp, CanvasInt(c, "SizeY")));
            Hp2HudBranch(extra > 0 ? "quid_score_moved" : "quid_score_in_place");
            return HudWithOrigin(c, "OrgX", extra - Hp2QuidScoreAside(interp, c, extra), original);
        }

        // StatusGroupStars / StatusGroupWizardCards.GetGroupFinalXY_2(bMenuMode, nCanvasSizeX, nCanvasSizeY, nIconWidth,
        // nIconHeight, out nOutX, out nOutY): the group's place, read by its draw, its fly-in origin and the items flying to it;
        // nOutX moved right by the extra width.
        static object Hp2StatusGroupRight(UEInterpreter interp, UEObject self, object[] args, Func<object> original)
        {
            object r = original();
            if (args is { Length: > 5 })
            {
                int sizeX = UEInterpreter.ToInt(args[1]), sizeY = UEInterpreter.ToInt(args[2]);
                int extra = sizeY > 0 ? Hp2HudExtra(sizeX, 640, Hp2HudScale(interp, sizeY)) : 0;
                Hp2HudBranch(extra > 0 ? "status_group_moved" : "status_group_in_place");
                extra -= Hp2TopRightAside(interp, args);
                if (extra != 0) args[5] = UEInterpreter.ToInt(args[5]) + extra;
            }
            return r;
        }

        // PHONES: THE HEALTH BOLTS INSIDE THE SAFE AREA (NOT ORIGINAL, DECISIONS 2026-12-29 "Phones: HP2's health bolts"): moved right
        // by the screen's left inset (UEWorldFrameProducer.SafeLeft, 0 without one: the shipped place). x only.
        static int Hp2SafeLeft(UEInterpreter interp) => (interp.Natives as UENativesCore)?.FrameProducer?.SafeLeft ?? 0;

        // StatusItemHealth.DrawItem(Canvas, nCurrX, nCurrY, fScaleFactor): draws at constants (5 f, 4 f), nCurrX / nCurrY unread.
        static object Hp2HealthBolts(UEInterpreter interp, UEObject self, object[] args, Func<object> original)
        {
            int left = Hp2SafeLeft(interp);
            if (left <= 0 || args is not { Length: > 0 } || args[0] is not UEObject c) { Hp2HudBranch("health_bolts_in_place"); return original(); }
            Hp2HudBranch("health_bolts_moved");
            return HudWithOrigin(c, "OrgX", left, original);
        }

        // StatusGroupHealth.GetGroupFinalXY_2 ((0, 0) in the original): where a picked-up chocolate frog flies to; nOutX moved
        // with the bolts. DrawItem does not read it, so the bolts are not moved twice.
        static object Hp2HealthPlace(UEInterpreter interp, UEObject self, object[] args, Func<object> original)
        {
            object r = original();
            int left = Hp2SafeLeft(interp);
            Hp2HudBranch(left > 0 ? "health_place_moved" : "health_place_in_place");
            if (left > 0 && args is { Length: > 5 }) args[5] = UEInterpreter.ToInt(args[5]) + left;
            return r;
        }

        // PHONES: THE LEFT COLUMN IN LINE WITH THE BOLTS (NOT ORIGINAL, author 2026-12-31, DECISIONS "Phones: HP2's left column").
        // StatusGroupJellybeans (4 f, 70 f), StatusGroupQGear (4 f, 140 f), StatusGroupLocks (4 f, 290 f): GetGroupFinalXY_2 gives the
        // group's place to its draw, its fly-in and the items flying to it; nOutX moved right by the bolts' inset, so the shipped
        // column (bolts at 5 f, the rest at 4 f) keeps its own offsets. StatusGroupPotionIngr (bottom left): Hp2PotionIngredients.
        static object Hp2LeftColumn(UEInterpreter interp, UEObject self, object[] args, Func<object> original)
        {
            object r = original();
            int left = Hp2SafeLeft(interp);
            Hp2HudBranch(left > 0 ? "left_column_moved" : "left_column_in_place");
            if (left > 0 && args is { Length: > 5 }) args[5] = UEInterpreter.ToInt(args[5]) + left;
            return r;
        }

        // PHONES: THE REST OF THE HUD (NOT ORIGINAL, author 2026-12-31, DECISIONS "Phones: a HUD element steps aside of a control over it").
        // The groups at the right edge come in by the right safe-area inset (UEWorldFrameProducer.SafeRight; the mirror of the bolts'
        // and the left column's), and a group a control stands over steps aside (HudAside). A StatusGroup's place is
        // GetGroupFinalXY_2, so its fly-in and the items flying to it go along. The in-game menu's page (bMenuMode) keeps the
        // shipped places. The pictures' columns and rows are in the HUD's 640 x 480 units, from the shipped textures' filled parts
        // and the counts drawn on them.
        static bool Hp2Aside(UEInterpreter interp, object[] args, out UEWorldFrameProducer fp, out float f)
        {
            fp = (interp.Natives as UENativesCore)?.FrameProducer; f = 0f;
            if (fp is null || (fp.SafeRight == 0 && fp.Touch.Count == 0) || args is not { Length: > 6 } || UEInterpreter.ToBool(args[0])) return false;
            f = Hp2HudScale(interp, UEInterpreter.ToInt(args[2]));
            return f > 0f;
        }
        static UEScreenBox Hp2Picture(float x, float y, float f, float left, float top, float right, float bottom)
            => new(x + left * f, y + top * f, x + right * f, y + bottom * f);

        // Top right, one group: the card folio (x 416, with the canvas's extra width), the star (x 490) and the house crest (76 from the right
        // edge: its icon's 72 and 4), all at y 4.
        static int Hp2TopRightAside(UEInterpreter interp, object[] args)
        {
            if (!Hp2Aside(interp, args, out var fp, out float f)) return 0;
            float sizeX = UEInterpreter.ToInt(args[1]), extra = Hp2HudExtra((int)sizeX, 640, f), y = 4 * f;
            int shift = HudAside(fp, [Hp2Picture(416 * f + extra, y, f, 0, 0, 50, 61), Hp2Picture(490 * f + extra, y, f, 0, 0, 64, 64),
                Hp2Picture(sizeX - 76 * f, y, f, 0, 0, 74, 96)], -1, fp.SafeRight);
            Hp2HudBranch(shift > fp.SafeRight ? "top_right_aside" : shift > 0 ? "top_right_inset" : "top_right_in_place");
            return shift;
        }
        static object Hp2HousePoints(UEInterpreter interp, UEObject self, object[] args, Func<object> original)
        {
            object r = original();
            int shift = Hp2TopRightAside(interp, args);
            if (shift > 0) args[5] = UEInterpreter.ToInt(args[5]) - shift;
            return r;
        }

        // StatusGroupPolyIngr (right edge, y 166: bicorn and boomslang, one under the other) and StatusGroupPotions (bottom right).
        static object Hp2RightGroup(UEInterpreter interp, UEObject self, object[] args, Func<object> original)
        {
            object r = original();
            if (!Hp2Aside(interp, args, out var fp, out float f)) { Hp2HudBranch("right_in_place"); return r; }
            float x = UEInterpreter.ToInt(args[5]), y = UEInterpreter.ToInt(args[6]);
            int shift = HudAside(fp, [Hp2Picture(x, y, f, 0, 0, 64, self.Class.Name.ToString() == "StatusGroupPolyIngr" ? 132 : 64)], -1, fp.SafeRight);
            Hp2HudBranch(shift > fp.SafeRight ? "right_aside" : shift > 0 ? "right_inset" : "right_in_place");
            if (shift > 0) args[5] = UEInterpreter.ToInt(args[5]) - shift;
            return r;
        }

        // StatusGroupPotionIngr (bottom left: bark and mucus side by side): right of the stick. No inset of its own.
        static object Hp2PotionIngredients(UEInterpreter interp, UEObject self, object[] args, Func<object> original)
        {
            object r = original();
            int shift = Hp2Aside(interp, args, out var fp, out float f)
                ? HudAside(fp, [Hp2Picture(UEInterpreter.ToInt(args[5]), UEInterpreter.ToInt(args[6]), f, 0, 0, 132, 64)], 1) : 0;
            Hp2HudBranch(shift > 0 ? "ingredients_aside" : "ingredients_in_place");
            if (shift > 0) args[5] = UEInterpreter.ToInt(args[5]) + shift;
            return r;
        }

        // The Quidditch score (two shields at x 520 and 578, y 4, each with its number) and the bar (132 from the right edge, 80 from the
        // bottom one): drawn with the canvas origin moved left.
        static int Hp2QuidScoreAside(UEInterpreter interp, UEObject c, int extra)
        {
            if ((interp.Natives as UENativesCore)?.FrameProducer is not { } fp || (fp.SafeRight == 0 && fp.Touch.Count == 0)) return 0;
            float f = Hp2HudScale(interp, CanvasInt(c, "SizeY")), y = 4 * f;
            int shift = HudAside(fp, [Hp2Picture(520 * f + extra, y, f, 16, 9, 56, 60), Hp2Picture(578 * f + extra, y, f, 16, 9, 56, 60)], -1, fp.SafeRight);
            Hp2HudBranch(shift > fp.SafeRight ? "quid_score_aside" : shift > 0 ? "quid_score_inset" : "quid_score_no_control");
            return shift;
        }
        static object Hp2QuidBar(UEInterpreter interp, UEObject self, object[] args, Func<object> original)
        {
            if (args is not { Length: > 0 } || args[0] is not UEObject c || (interp.Natives as UENativesCore)?.FrameProducer is not { } fp
                || (fp.SafeRight == 0 && fp.Touch.Count == 0)) { Hp2HudBranch("quid_bar_in_place"); return original(); }
            float f = Hp2HudScale(interp, CanvasInt(c, "SizeY"));
            int shift = HudAside(fp, [Hp2Picture(CanvasInt(c, "SizeX") - 132 * f, CanvasInt(c, "SizeY") - 80 * f, f, 0, 1, 127, 78)], -1, fp.SafeRight);
            Hp2HudBranch(shift > fp.SafeRight ? "quid_bar_aside" : shift > 0 ? "quid_bar_inset" : "quid_bar_in_place");
            return HudWithOrigin(c, "OrgX", -shift, original);
        }

        static object HudWithOrigin(UEObject canvas, string prop, int extra, Func<object> original)
        {
            if (extra == 0) return original();
            object saved = canvas.GetProp(prop);
            canvas.Props.Put(prop, UEInterpreter.AsFloat(saved) + extra);
            try { return original(); }
            finally { canvas.Props.Put(prop, saved); }
        }

        // The branches the overrides took, counted only while a check asks (runtime_poc HeadlessHp2Improvements, hp2impr hud_scale).
        public static System.Collections.Concurrent.ConcurrentDictionary<string, int> Hp2HudBranches;
        static void Hp2HudBranch(string name) => Hp2HudBranches?.AddOrUpdate(name, 1, (_, n) => n + 1);
    }
}
