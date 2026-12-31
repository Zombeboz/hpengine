using System;

namespace HP1.UEScript
{
    // PHONES: HP1'S COUNTERS CLEAR OF THE MENU BUTTON (NOT ORIGINAL, author 2026-12-31, DECISIONS "Phones: HP1's counters").
    // The four counters (beans, fire seeds, stars, house points) are baseHudItem actors: baseHudItem.Paint draws Image and the number at
    // X = Canvas.SizeX - xOffset, yOffset sliding down to yFinalOffset; BeansHudItem.Paint calls it and draws the beans at the same X,
    // SeedHudItem / StarHudItem.Paint set xOffset (3/4 and 1/2 of the canvas) and call it. A counter whose picture, at its final height,
    // a control stands over is drawn further left (HudAside). The countdown clock and bar (baseHud.DrawCountdown) the same.
    public static partial class UEPortScriptOverrides
    {
        // The columns the shipped pictures fill, of their 128 (HPMenu.Icons beancounter, beans1..4, FireSeedIcon, StarIcon, pointsIcon: the
        // ribbon under each; checked against the textures by runtime_poc HeadlessHp1Counters); the rest of a tile is transparent.
        internal const float Hp1CounterLeft = 21f / 128, Hp1CounterRight = 107f / 128;

        // xOffset is larger for the call only. BeansHudItem.Paint's own call of baseHudItem.Paint comes here again and finds the
        // counter already clear: it is not moved twice.
        static object Hp1CounterPaint(UEInterpreter interp, UEObject self, object[] args, Func<object> original)
        {
            float shift = args is { Length: > 0 } && args[0] is UEObject canvas ? Hp1CounterShift(interp, self, canvas) : 0f;
            Hp1HudBranches?.AddOrUpdate((shift > 0f ? "counter_moved " : "counter_in_place ") + self.Class.Name, 1, (_, n) => n + 1);
            if (shift <= 0f) return original();
            object saved = self.GetProp("xOffset");
            self.Props.Put("xOffset", UEInterpreter.AsFloat(saved) + shift);
            try { return original(); }
            finally { self.Props.Put("xOffset", saved); }
        }

        // Whole canvas pixels to the left.
        static float Hp1CounterShift(UEInterpreter interp, UEObject self, UEObject canvas)
        {
            UEWorldFrameProducer fp = (interp.Natives as UENativesCore)?.FrameProducer;
            if (fp is null || fp.Touch.Count == 0 || UEInterpreter.TextureProxyFor(self.GetProp("Image")) is not UEObject image) return 0f;
            float x = CanvasInt(canvas, "SizeX") - self.GetF("xOffset"), top = self.GetF("yFinalOffset"), w = image.GetI("USize");
            return HudAside(fp, [new UEScreenBox(x + w * Hp1CounterLeft, top, x + w * Hp1CounterRight, top + image.GetI("VSize"))], -1);
        }

        // baseHud.DrawCountdown(Canvas): TimerBarEmpty and TimerBarFull at (SizeX - 256 - 8, SizeY - 160), of which the clock and the bar
        // fill columns 51..255 and rows 107..153 (checked against the textures by HeadlessHp1Counters). Drawn with the canvas
        // origin moved left.
        internal static readonly (int Left, int Top, int Right, int Bottom) Hp1TimerFilled = (51, 107, 256, 154);
        static object Hp1Countdown(UEInterpreter interp, UEObject self, object[] args, Func<object> original)
        {
            if (args is not { Length: > 0 } || args[0] is not UEObject c || !UEInterpreter.ToBool(self.GetProp("bCountingDown"))
                || (interp.Natives as UENativesCore)?.FrameProducer is not { } fp) return original();
            float x = CanvasInt(c, "SizeX") - 256 - 8, y = CanvasInt(c, "SizeY") - 160;
            int shift = HudAside(fp, [new UEScreenBox(x + Hp1TimerFilled.Left, y + Hp1TimerFilled.Top, x + Hp1TimerFilled.Right, y + Hp1TimerFilled.Bottom)], -1);
            Hp1HudBranches?.AddOrUpdate(shift > 0 ? "countdown_moved" : "countdown_in_place", 1, (_, n) => n + 1);
            return HudWithOrigin(c, "OrgX", -shift, original);
        }

        // The branches the override took, counted only while a check asks (runtime_poc HeadlessHp1Counters).
        public static System.Collections.Concurrent.ConcurrentDictionary<string, int> Hp1HudBranches;
    }
}
