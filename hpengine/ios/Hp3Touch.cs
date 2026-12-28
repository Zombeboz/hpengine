#if IOS
using System;
using System.Collections.Generic;
using CoreGraphics;
using SDL;
using UIKit;

namespace HPEngine.Input
{
    // HP3 has its own renderer. Mirror HP1/HP2's translucent disc overlay over the
    // Metal view using the exact same CollectOverlay geometry and SDL finger handling.
    public static partial class TouchControls
    {
        static readonly List<UIView> hp3Views = new();
        static readonly List<OverlayDisc> hp3Discs = new();
        static readonly List<OverlayDisc> hp3Shown = new();
        static (CGRect Bounds, int Width, int Height)? hp3Surface;

        internal static bool Hp3Event(in SDL_Event e) => Feed(e);

        internal static unsafe void Hp3Context(SDL_Window* window, int w, int h, bool play)
        {
            CollectOverlay(hp3Discs, w, h, false, play);
            var ptr = SDL3.SDL_GetPointerProperty(SDL3.SDL_GetWindowProperties(window), "SDL.window.uikit.window", IntPtr.Zero);
            if (ptr == IntPtr.Zero || ObjCRuntime.Runtime.GetNSObject<UIWindow>(ptr) is not { } host) return;
            var bounds = host.Bounds;
            if (hp3Surface == (bounds, w, h) && SameDiscs(hp3Shown, hp3Discs)) return;
            hp3Surface = (bounds, w, h);
            hp3Shown.Clear();
            hp3Shown.AddRange(hp3Discs);

            while (hp3Views.Count < hp3Discs.Count)
            {
                var view = new UIView { UserInteractionEnabled = false, ClipsToBounds = true };
                host.AddSubview(view);
                hp3Views.Add(view);
            }

            double sx = w > 0 ? bounds.Width / w : 1.0;
            double sy = h > 0 ? bounds.Height / h : 1.0;
            double sr = Math.Min(sx, sy);
            for (int i = 0; i < hp3Discs.Count; i++)
            {
                var d = hp3Discs[i];
                var view = hp3Views[i];
                view.Hidden = false;
                view.Frame = new CGRect((d.X - d.R) * sx, (d.Y - d.R) * sy, 2 * d.R * sx, 2 * d.R * sy);
                view.Layer.CornerRadius = (nfloat)(d.R * sr);
                view.BackgroundColor = UIColor.FromRGBA(d.Red, d.Green, d.Blue, Math.Clamp(d.Alpha, 0f, 1f));
            }
            for (int i = hp3Discs.Count; i < hp3Views.Count; i++) hp3Views[i].Hidden = true;
        }

        static bool SameDiscs(List<OverlayDisc> a, List<OverlayDisc> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i] != b[i]) return false;
            return true;
        }
    }
}
#endif
