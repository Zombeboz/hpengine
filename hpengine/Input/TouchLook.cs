// NOT ORIGINAL (author 2026-12-31, DECISIONS "Phones: the on-screen controls' look"): how the on-screen controls look. One
// definition for every drawer: HP1/HP2's 2D pass (SdlHudPass) and HP3's Android overlay (UE2GpuDevice.Touch.cs) sample
// Levels, HP3's iOS views (ios/Hp3Touch.cs) show Cells of the same, the editor (TouchEditor.cs) asks At for each pixel.
//   a button   dark translucent glass, a round metal bezel (a dark line at both its edges, a soft highlight on top),
//              the symbol as a flat silhouette in the metal's light colour;
//   pressed    the glass and the bezel lighter, the symbol as it was;
//   the stick  the same glass in a thinner bezel; its knob a solid metal cap.
// One glass and one metal per game. A pure function of the place on the control: no bitmap in the repository, no state.
// The look alone: where a control is, how big, how opaque and what it does is TouchLayout's and TouchControls'.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace HPEngine.Input
{
    internal static class TouchLook
    {
        internal enum Look { Button, Pressed, Field, Knob }
        internal const int LookCount = 4;

        // Colours as 0xRRGGBB. Glass and, but for HP2's bronze, the metals are the game's palette on the phones' start screen
        // and in the launcher (MobileShell.Palettes, Desktop Th.Use): Top; gold = Title and Accent; silver = Text and Dim.
        // Those palettes have no bronze: HP2's is chosen by eye. Dark is Mid at 0.42 for all three.
        internal readonly record struct Tone(int Glass, int Light, int Mid);
        static readonly Tone[] Tones =
        {
            new(0x241A2C, 0xE9BA67, 0xDDA953),
            new(0x16241F, 0xDDAA7C, 0xA66E42),
            new(0x1B2230, 0xF2F5FA, 0xBFC9DA),
        };
        internal static Tone ToneOf(int game) => Tones[game - 1];

        static (float R, float G, float B) Rgb(int hex) => (((hex >> 16) & 255) / 255f, ((hex >> 8) & 255) / 255f, (hex & 255) / 255f);
        // The symbols' colour, over white texels (TouchControls.GlyphPixels).
        internal static (float R, float G, float B) Symbol(int game) => Rgb(Tones[game - 1].Light);

        // In shares of the control's radius (by eye).
        const float ButtonBezel = 0.12f, FieldBezel = 0.08f, Line = 0.03f;
        const float GlassAlpha = 0.76f, FieldGlassAlpha = 0.45f, LineAlpha = 0.8f, DarkShare = 0.42f;

        // The colour (straight alpha) at x, y from the control's centre, y down, in radii; pixel: a pixel's size in radii
        // (every edge is anti-aliased over one).
        internal static (float R, float G, float B, float A) At(int game, Look look, float x, float y, float pixel)
        {
            float d = MathF.Sqrt(x * x + y * y);
            float whole = Inside(1f, d, pixel);
            if (whole <= 0f) return default;
            Tone tone = Tones[game - 1];
            var light = Rgb(tone.Light); var mid = Rgb(tone.Mid);
            var dark = (R: mid.R * DarkShare, G: mid.G * DarkShare, B: mid.B * DarkShare);
            if (look == Look.Knob)
            {
                // a cap lit from the upper left
                float t = MathF.Sqrt((x + 0.3f) * (x + 0.3f) + (y + 0.4f) * (y + 0.4f)) / 1.5f;
                var cap = t < 0.5f ? Mix(light, mid, t * 2f) : Mix(mid, dark, t * 2f - 1f);
                cap = Mix(cap, dark, whole - Inside(1f - 2f * Line, d, pixel));
                return (cap.R, cap.G, cap.B, whole);
            }
            bool pressed = look == Look.Pressed;
            float bezel = look == Look.Field ? FieldBezel : ButtonBezel;
            var glass = Rgb(tone.Glass);
            if (pressed) glass = Mix(glass, mid, 0.3f);
            var c = (glass.R, glass.G, glass.B, A: whole * (look == Look.Field ? FieldGlassAlpha : GlassAlpha));
            float hole = Inside(1f - bezel, d, pixel);
            c = Over(c, dark, LineAlpha * (hole - Inside(1f - bezel - Line, d, pixel)));
            // the bezel: light above, dark below, the highlight along its middle at the top
            var metal = y < 0f ? Mix(mid, light, -y) : Mix(mid, dark, y * 0.75f);
            if (pressed) metal = Mix(metal, light, 0.6f);
            float up = d > 0f ? MathF.Max(0f, -y / d) : 0f, across = MathF.Max(0f, 1f - MathF.Abs(d - (1f - bezel * 0.5f)) / (bezel * 0.4f));
            metal = Mix(metal, (1f, 1f, 1f), 0.45f * up * up * up * across);
            metal = Mix(metal, dark, LineAlpha * (whole - Inside(1f - Line, d, pixel)));
            return Over(c, metal, whole - hole);
        }

        static float Inside(float edge, float d, float pixel) => Math.Clamp((edge - d) / pixel + 0.5f, 0f, 1f);
        static (float R, float G, float B) Mix((float R, float G, float B) a, (float R, float G, float B) b, float t) =>
            (a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);
        static (float R, float G, float B, float A) Over((float R, float G, float B, float A) under, (float R, float G, float B) c, float a)
        {
            float rest = under.A * (1f - a), sum = a + rest;
            if (sum <= 0f) return default;
            return ((c.R * a + under.R * rest) / sum, (c.G * a + under.G * rest) / sum, (c.B * a + under.B * rest) / sum, sum);
        }

        // The same as texels, for the GPU and UIKit: a row of LookCount square cells, RGBA rows, straight alpha. The control
        // is a little smaller than its cell, so that filtering never reaches the next one: a cell is drawn over the
        // control's square made Reach times larger. Each level is computed at its own size, not reduced from the one above.
        internal const float Reach = 1.125f;
        const int Cell = 512, LastCell = 32;
        internal static (int W, int H, byte[] Rgba)[] Levels(int game)
        {
            var levels = new List<(int, int, byte[])>();
            for (int cell = Cell; cell >= LastCell; cell /= 2) levels.Add((cell * LookCount, cell, Cells(game, cell)));
            return levels.ToArray();
        }

        internal static byte[] Cells(int game, int cell)
        {
            var px = new byte[cell * LookCount * cell * 4];
            float step = 2f * Reach / cell;
            Parallel.For(0, cell, y =>
            {
                for (int i = 0, o = y * cell * LookCount * 4; i < cell * LookCount; i++, o += 4)
                {
                    var c = At(game, (Look)(i / cell), (i % cell + 0.5f) * step - Reach, (y + 0.5f) * step - Reach, step);
                    px[o] = Byte(c.R); px[o + 1] = Byte(c.G); px[o + 2] = Byte(c.B); px[o + 3] = Byte(c.A);
                }
            });
            return px;
        }

        static byte Byte(float v) => (byte)(Math.Clamp(v, 0f, 1f) * 255f + 0.5f);
    }
}
