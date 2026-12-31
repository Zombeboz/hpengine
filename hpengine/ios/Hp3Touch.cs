#if IOS
using System;
using System.Collections.Generic;
using CoreAnimation;
using CoreGraphics;
using SDL;
using UIKit;

namespace HPEngine.Input
{
    // HP3 has its own renderer. Mirror HP1/HP2's translucent overlay over the
    // Metal view using the exact same CollectOverlay geometry, look (TouchLook.cs) and SDL finger handling.
    // A control is a view of two image views: its look and its symbol (OverlayDisc.Glyph).
    public static partial class TouchControls
    {
        static readonly List<UIView> hp3Views = new();
        static readonly List<OverlayDisc> hp3Discs = new();
        static readonly List<OverlayDisc> hp3Shown = new();
        static (CGRect Bounds, int Width, int Height)? hp3Surface;
        static UIImage[] lookImages, glyphImages;

        // The looks and the symbols as images, all made with the first overlay: none is made at a first touch.
        static void Hp3Images()
        {
            if (lookImages != null) return;
            const int cell = 512;
            byte[] looks = TouchLook.Cells(3, cell);
            lookImages = new UIImage[TouchLook.LookCount];
            for (int i = 0; i < lookImages.Length; i++) lookImages[i] = CellImage(looks, cell * lookImages.Length, cell, i, (1f, 1f, 1f));
            byte[] glyphs = GlyphPixels(out int w, out int c);
            glyphImages = new UIImage[GlyphCount];
            for (int i = 0; i < glyphImages.Length; i++) glyphImages[i] = CellImage(glyphs, w, c, i, TouchLook.Symbol(3));
        }

        // One cell of a row of square cells (RGBA, straight alpha), tinted.
        static UIImage CellImage(byte[] px, int w, int c, int index, (float R, float G, float B) tint)
        {
            var cell = new byte[c * c * 4];   // premultiplied, as CoreGraphics wants it
            for (int y = 0; y < c; y++)
                for (int x = 0; x < c; x++)
                {
                    int s = (y * w + index * c + x) * 4, o = (y * c + x) * 4;
                    float a = px[s + 3] / 255f;
                    cell[o] = (byte)(px[s] * tint.R * a + 0.5f);
                    cell[o + 1] = (byte)(px[s + 1] * tint.G * a + 0.5f);
                    cell[o + 2] = (byte)(px[s + 2] * tint.B * a + 0.5f);
                    cell[o + 3] = px[s + 3];
                }
            using var space = CGColorSpace.CreateDeviceRGB();
            using var ctx = new CGBitmapContext(cell, c, c, 8, c * 4, space, CGImageAlphaInfo.PremultipliedLast);
            using var image = ctx.ToImage();
            return UIImage.FromImage(image);
        }

        // Shown several times smaller than made: reduced through mipmaps, not from four neighbours (thin lines would break up).
        static UIImageView Picture()
        {
            var view = new UIImageView { UserInteractionEnabled = false };
            view.Layer.MinificationFilter = CALayer.FilterTrilinear;
            return view;
        }

        internal static unsafe void Hp3Context(SDL_Window* window, int w, int h, bool play, int skip, bool loading, bool flying, bool canFire, bool menuExit)
        {
            CollectOverlay(hp3Discs, w, h, false, play, skip: skip, loading: loading, flying: flying, canFire: canFire, menuExit: menuExit);
            var ptr = SDL3.SDL_GetPointerProperty(SDL3.SDL_GetWindowProperties(window), "SDL.window.uikit.window", IntPtr.Zero);
            if (ptr == IntPtr.Zero || ObjCRuntime.Runtime.GetNSObject<UIWindow>(ptr) is not { } host) return;
            var bounds = host.Bounds;
            if (hp3Surface == (bounds, w, h) && SameDiscs(hp3Shown, hp3Discs)) return;
            hp3Surface = (bounds, w, h);
            hp3Shown.Clear();
            hp3Shown.AddRange(hp3Discs);

            Hp3Images();
            while (hp3Views.Count < hp3Discs.Count)
            {
                var view = new UIView { UserInteractionEnabled = false };
                view.AddSubview(Picture());
                view.AddSubview(Picture());
                host.AddSubview(view);
                hp3Views.Add(view);
            }

            double sx = w > 0 ? bounds.Width / w : 1.0;
            double sy = h > 0 ? bounds.Height / h : 1.0;
            for (int i = 0; i < hp3Discs.Count; i++)
            {
                var d = hp3Discs[i];
                var view = hp3Views[i];
                view.Hidden = false;
                view.Frame = new CGRect((d.X - d.R) * sx, (d.Y - d.R) * sy, 2 * d.R * sx, 2 * d.R * sy);
                var look = (UIImageView)view.Subviews[0];
                double past = d.R * (TouchLook.Reach - 1);
                look.Frame = new CGRect(-past * sx, -past * sy, 2 * d.R * TouchLook.Reach * sx, 2 * d.R * TouchLook.Reach * sy);
                look.Image = lookImages[(int)d.Look];
                look.Alpha = d.Alpha;
                var symbol = (UIImageView)view.Subviews[1];
                symbol.Frame = view.Bounds;
                symbol.Image = d.Glyph == Glyph.None ? null : glyphImages[(int)d.Glyph];
                symbol.Alpha = d.GlyphAlpha;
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
