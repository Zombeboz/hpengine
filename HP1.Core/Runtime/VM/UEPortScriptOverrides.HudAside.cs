using System;

namespace HP1.UEScript
{
    // PHONES: A HUD ELEMENT STEPS ASIDE OF A TOUCH CONTROL OVER IT (NOT ORIGINAL, author 2026-12-31, DECISIONS "Phones: a HUD element
    // steps aside of a control over it"). One rule for HP1 and HP2: a group of the game's HUD keeps its own place while no on-screen
    // control drawn now (UEWorldFrameProducer.Touch, where the player has put it) stands over one of its pictures; else the whole group
    // moves towards the middle of the screen, x only, until every picture is HudGap clear of every control's box. The boxes are
    // empty without a phone's controls: the shipped place.
    public static partial class UEPortScriptOverrides
    {
        // The gap between a moved picture and the control, of the canvas height (by eye, the gap between Menu and Skip).
        internal const float HudGap = .02f;

        // How far (canvas pixels, >= 0) the pictures move in direction dir (-1 left, 1 right). start: what the group moves by anyway
        // (HP2: the right inset). start when nothing stands over it there, or when there is no room.
        static int HudAside(UEWorldFrameProducer fp, ReadOnlySpan<UEScreenBox> pictures, int dir, int start = 0)
        {
            UETouchBoxes touch = fp.Touch;
            if (touch.Count == 0) return start;
            float shift = start, gap = 0f, room = float.MaxValue;
            foreach (UEScreenBox p in pictures) room = MathF.Min(room, dir < 0 ? p.Left : fp.ViewportX - p.Right);
            for (bool again = true; again;)   // each step passes one control's box: at most pictures x controls steps
            {
                again = false;
                foreach (UEScreenBox p in pictures)
                    for (int i = 0; i < touch.Count; i++)
                    {
                        UEScreenBox c = touch[i];
                        float left = p.Left + dir * shift, right = p.Right + dir * shift;
                        if (!c.Meets(left - gap, p.Top, right + gap, p.Bottom)) continue;
                        gap = HudGap * fp.ViewportY;
                        float clear = MathF.Ceiling(dir < 0 ? p.Right + gap - c.Left : c.Right + gap - p.Left);
                        if (clear <= shift) continue;   // clear already but for the float's last bit
                        shift = clear;
                        if (shift > room) return start;
                        again = true;
                    }
            }
            return (int)shift;
        }
    }
}
