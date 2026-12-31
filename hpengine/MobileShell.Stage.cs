// NOT ORIGINAL (author 2026-12-30, DECISIONS "Phones: the start screen is the desktop launcher's, picture full screen"):
// the stage and HP2's slot pages in the desktop launcher's vocabulary (the redesign's prototype B): the three games' tabs
// top left in a fixed order, "Settings" top right, the title, one status line, the primary button(s), one panel of rows
// that is the same for every game, a footer under a striped line, and the chosen game's picture over the whole screen.
//
// EVERY anchor here comes from the screen (its size and safe area) alone, never from the game, the language or the state:
// nothing may move when the player taps (tools/mobile/shell_check.py `anchors`). Lengths are the prototype's CSS pixels,
// multiplied by K where they are used.
using System.Globalization;
using HPEngine.Launcher;
using HPEngine.Packaging;

namespace HPEngine
{
    static unsafe partial class MobileShell
    {
        sealed record Arrangement(bool Tablet, float K, float W, float H, float X0, float Right, float Top, float BarH, float ColW,
            float TitleY, float TitleH, float TitleFs, float StatusY, float PlayY, float PlayH, float PanelY, float RowH,
            float FootH, float FootTop, float SafeB)
        {
            public float PanelH => 2 * RowH + 3;
            // The rows panel is as wide as HP2's two primary buttons with their gap (author 2026-12-30), not the column.
            public float NewW => Tablet ? 160 : 132;
            public float LoadW => Tablet ? 210 : 170;
            public float PanelW => MathF.Min(ColW, NewW + 12 + LoadW);
        }

        // The tablet's arrangement is taken when all three hold, else the phone's:
        //   the screen is wider than tall;
        //   width : height is 31 : 20 (1.55) or less — 4:3-like: every iPad (4:3 = 1.33, 1.43 .. 1.45, the mini's 1.52) and a
        //     5:4 or 3:2 screen; a 16:10 tablet (1.6) and every phone (16:9 and longer) keep the phone's;
        //   the shorter side is 600 points or more (Android's own tablet line, sw600dp; the smallest iPad has 744), so a
        //     small 4:3 window or screen keeps the phone's larger parts.
        static bool IsTablet(int w, int h, int pointsW, int pointsH) => w > h && w * 20 <= h * 31 && Math.Min(pointsW, pointsH) >= 600;

        static Arrangement Arrange()
        {
            bool tab = IsTablet(_w, _h, _pointsW, _pointsH);
            float k = tab ? MathF.Min(_w / 1180f, _h / 885f) : MathF.Min(_w / 900f, _h / 440f);
            float w = _w / k, h = _h / k, l = _safe.L / k, t = _safe.T / k, r = _safe.R / k, b = _safe.B / k;
            float x0 = MathF.Max(tab ? 28 : 20, l + 8), right = w - MathF.Max(tab ? 28 : 20, r + 8);
            float top = t + (tab ? 22 : 8), barH = tab ? 48 : 44;
            float colW = MathF.Min(tab ? 560 : Math.Clamp(MathF.Round(w * 0.47f), 356, 448), right - x0);
            float titleH = tab ? 140 : 84, titleY = top + barH + (tab ? 40 : 8);
            float statusY = titleY + titleH + (tab ? 14 : 6);
            float playY = statusY + 20 + (tab ? 22 : 12), playH = tab ? 68 : 52;
            float footH = tab ? 34 + b : b > 0 ? b + 24 : 34;
            return new(tab, k, w, h, x0, right, top, barH, colW, titleY, titleH, tab ? 64 : 40, statusY, playY, playH,
                playY + playH + (tab ? 26 : 14), tab ? 68 : 48, footH, h - footH - 3, b);
        }

        // ── the pictures ──────────────────────────────────────────────────────────────────────────────────────────
        // Each picture's place per format: Shots.PansOf (launcher/Desktop/Tr.cs), one table with the desktop launchers.
        static Rgb Mix(Rgb a, Rgb b, float t) => new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);

        // The picture's top left corner on the screen and its scale.
        static (float X, float Y, float Scale) PicturePlace(Arrangement at, string name, int w, int h)
        {
            var pans = Shots.PansOf(name);
            var (pan, anchor) = at.Tablet ? (pans.Tablet, Shots.TabletAnchor) : (float)_w / _h < 1.975f ? (pans.Wide, Shots.WideAnchor) : (pans.Phone, Shots.PhoneAnchor);
            float scale = MathF.Max((float)_w / w, (float)_h / h), pw = w * scale, ph = h * scale;
            float solid = at.Tablet ? 0 : (at.X0 + at.ColW * 0.5f) * at.K;   // the left fade is solid up to here (Backdrop's side[])
            return (Math.Clamp((float)anchor.X * _w - (float)pan.X * pw, MathF.Min(0, _w - pw), solid), Math.Clamp((float)anchor.Y * _h - (float)pan.Y * ph, MathF.Min(0, _h - ph), 0), scale);
        }

        // The picture over the whole screen (cover), under the prototype's three fades: from the left under the column, from
        // the footer upwards (solid below the striped line) and from the top under the tabs. The fades' colours are the
        // palette's. Every pixel of the frame is written; rows are independent, so they are composed in parallel.
        // name null: the fades alone, premultiplied, on a cleared buffer (MobileShell.Motion.cs).
        static void Backdrop(Arrangement at, Palette pal, string name, float brightness, bool grey)
        {
            if (_layoutOnly) return;
            var im = name == null ? (Rgba: null, W: 1, H: 1) : Picture(name);
            var (ox, oy, scale) = PicturePlace(at, name, im.W, im.H);
            float k = at.K, colEnd = at.X0 + at.ColW;
            var x0s = new int[_w]; var x1s = new int[_w]; var fxs = new float[_w]; var side = new float[_w];
            for (int i = 0; i < _w; i++)
            {
                float sx = Math.Clamp((i + 0.5f - ox) / scale - 0.5f, 0, im.W - 1);
                x0s[i] = (int)sx; x1s[i] = Math.Min((int)sx + 1, im.W - 1); fxs[i] = sx - (int)sx;
                float x = (i + 0.5f) / k;
                if (at.Tablet)
                {
                    float a = 0.30f * at.W, c = 0.68f * at.W;
                    side[i] = 0.92f * Math.Clamp((c - x) / (c - a), 0f, 1f);
                }
                else
                {
                    float a = at.X0 + at.ColW * 0.5f, b = colEnd - 20, c = MathF.Max(b + 1, MathF.Min(at.W - 60, colEnd + 190));
                    side[i] = x <= a ? 1f : x <= b ? 1f - 0.2f * (x - a) / (b - a) : 0.8f * Math.Clamp((c - x) / (c - b), 0f, 1f);
                }
            }
            Parallel.For(0, _h, j =>
            {
                float sy = Math.Clamp((j + 0.5f - oy) / scale - 0.5f, 0, im.H - 1);
                int y0 = (int)sy, y1 = Math.Min(y0 + 1, im.H - 1);
                float fy = sy - y0, y = (j + 0.5f) / k, d = at.FootTop - y;
                Rgb under = pal.Bottom; float bottom;
                if (d <= 0) bottom = 1;
                else if (!at.Tablet) bottom = Math.Clamp(1f - d / (0.4f * at.FootTop), 0f, 1f);
                else
                {
                    float p = d / at.FootTop;
                    under = p < 0.04f ? Mix(pal.Bottom, pal.Mid, p / 0.04f) : pal.Mid;
                    bottom = p <= 0.04f ? 1f : p <= 0.34f ? 1f - 0.12f * (p - 0.04f) / 0.30f : 0.88f * Math.Clamp((0.66f - p) / 0.32f, 0f, 1f);
                }
                float top = 0.88f * Math.Clamp(1f - y / 110f, 0f, 1f);
                int o = j * _w * 4, r0 = y0 * im.W, r1 = y1 * im.W;
                var src = im.Rgba;
                Span<float> c = stackalloc float[3];
                for (int i = 0; i < _w; i++, o += 4)
                {
                    int a = (r0 + x0s[i]) * 4, b = (r0 + x1s[i]) * 4, e = (r1 + x0s[i]) * 4, f = (r1 + x1s[i]) * 4;
                    float fx = fxs[i];
                    if (src == null) c.Clear();
                    else for (int ch = 0; ch < 3; ch++)
                    {
                        float u = src[a + ch] + (src[b + ch] - src[a + ch]) * fx, v = src[e + ch] + (src[f + ch] - src[e + ch]) * fx;
                        c[ch] = (u + (v - u) * fy) / 255f;
                    }
                    if (grey) c[0] = c[1] = c[2] = 0.2126f * c[0] + 0.7152f * c[1] + 0.0722f * c[2];   // CSS grayscale(1)
                    var col = new Rgb(c[0] * brightness, c[1] * brightness, c[2] * brightness);
                    if (at.Tablet) col = Mix(Mix(col, under, bottom), pal.Mid, side[i]);
                    else col = Mix(Mix(col, pal.Mid, side[i]), under, bottom);
                    col = Mix(col, pal.Top, top);
                    _px[o] = (byte)(col.R * 255f + 0.5f); _px[o + 1] = (byte)(col.G * 255f + 0.5f); _px[o + 2] = (byte)(col.B * 255f + 0.5f);
                    _px[o + 3] = src == null ? (byte)(255f * (1 - (1 - side[i]) * (1 - bottom) * (1 - top)) + 0.5f) : (byte)255;
                }
            });
        }

        // The base without a picture: linear-gradient(180deg, top, mid 55%, bottom) and the desktop's glow top right.
        static void Gradient(Palette pal)
        {
            for (int y = 0; y < _h; y++)
            {
                float t = (y + 0.5f) / _h;
                var c = t < 0.55f ? Mix(pal.Top, pal.Mid, t / 0.55f) : Mix(pal.Mid, pal.Bottom, (t - 0.55f) / 0.45f);
                for (int x = 0; x < _w; x++)
                {
                    float dx = (x + 0.5f - 0.78f * _w) / (0.58f * _w), dy = (y + 0.5f) / (0.62f * _h);
                    float d = dx * dx + dy * dy;
                    Blend(x, y, d < 1 ? Mix(c, pal.Glow, 0.25f * (1 - MathF.Sqrt(d))) : c, 1f);
                }
            }
        }

        // ── text and icons ────────────────────────────────────────────────────────────────────────────────────────
        static int Px(Arrangement at, float css) => (int)MathF.Round(css * at.K);

        // One line in `width`: a smaller size down to 4/5 of `px`, then cut with an ellipsis.
        static (string S, int Px) Sized(string s, int px, float width, bool serif = false)
        {
            int least = px * 4 / 5;
            while (px > least && Measure(s, px, serif) > width) px--;
            return (serif ? s : Fit(s, px, width), px);
        }

        // A line's top for its middle at `cy`.
        static float Mid(float cy, int px, bool serif = false) => cy - Glyph(serif, ' ', px).H / 2f;

        static void Triangle(float x, float y, float size, Rgb c)
        {
            // M7,4.5 L20,12 L7,19.5 Z in a 24 box
            float u = size / 24f;
            (float X, float Y) a = (x + 7 * u, y + 4.5f * u), b = (x + 20 * u, y + 12 * u), d = (x + 7 * u, y + 19.5f * u);
            static float Side((float X, float Y) p, (float X, float Y) q, float px, float py) =>
                ((q.X - p.X) * (py - p.Y) - (q.Y - p.Y) * (px - p.X)) / MathF.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y));
            for (int j = (int)a.Y; j <= (int)d.Y + 1; j++)
                for (int i = (int)a.X; i <= (int)b.X + 1; i++)
                {
                    float px = i + 0.5f, py = j + 0.5f;
                    Blend(i, j, c, Math.Clamp(0.5f + MathF.Min(Side(a, b, px, py), MathF.Min(Side(b, d, px, py), Side(d, a, px, py))), 0f, 1f));
                }
        }

        static void Chevron(float cx, float cy, float u, Rgb c, float a, int way)   // way: 0 right, 1 down, 2 left
        {
            float w = 1.6f * u;
            if (way == 1) { Line(cx - 5 * u, cy - 2.5f * u, cx, cy + 2.5f * u, w, c, a); Line(cx, cy + 2.5f * u, cx + 5 * u, cy - 2.5f * u, w, c, a); return; }
            float d = way == 0 ? 1 : -1;
            Line(cx - 2.5f * d * u, cy - 5 * u, cx + 2.5f * d * u, cy, w, c, a);
            Line(cx + 2.5f * d * u, cy, cx - 2.5f * d * u, cy + 5 * u, w, c, a);
        }

        static void Circle(float cx, float cy, float r, float width, Rgb c, float a) =>
            Round(cx - r, cy - r, 2 * r, 2 * r, r, c, a, width);

        static void Gear(float cx, float cy, float u, Rgb c)
        {
            Circle(cx, cy, 6.9f * u, 1.8f * u, c, 1f);
            Circle(cx, cy, 3.9f * u, 1.8f * u, c, 1f);
            const float d = 0.70710678f;   // the eight teeth's directions, 45 degrees apart
            ReadOnlySpan<float> xs = [1, d, 0, -d, -1, -d, 0, d], ys = [0, d, 1, d, 0, -d, -1, -d];
            for (int i = 0; i < 8; i++)
            {
                float dx = xs[i], dy = ys[i];
                Line(cx + 7 * u * dx, cy + 7 * u * dy, cx + 9.5f * u * dx, cy + 9.5f * u * dy, 1.8f * u, c, 1f);
            }
        }

        static void Dashed(float x, float y, float w, float h, float r, float width, float dash, Rgb c, float a)
        {
            if (_layoutOnly) return;
            for (int j = (int)MathF.Floor(y); j < (int)MathF.Ceiling(y + h); j++)
                for (int i = (int)MathF.Floor(x); i < (int)MathF.Ceiling(x + w); i++)
                {
                    float cov = Cover(i + 0.5f, j + 0.5f, x, y, w, h, r) - Cover(i + 0.5f, j + 0.5f, x + width, y + width, w - 2 * width, h - 2 * width, MathF.Max(0, r - width));
                    if (cov <= 0) continue;
                    // along the horizontal edges by x, along the vertical ones by y
                    float along = MathF.Min(j - y, y + h - j) < MathF.Min(i - x, x + w - i) ? i - x : j - y;
                    if ((int)(along / dash) % 2 == 0) Blend(i, j, c, cov * a);
                }
        }

        // ── the frame of every stage page: the footer, the tabs, "Settings" ────────────────────────────────────────
        static void Footer(Arrangement at, Palette pal)
        {
            float k = at.K, top = at.FootTop * k;
            // repeating-linear-gradient(115deg, a 0 8px, b 8px 16px), 3 px high
            for (int j = (int)top; j < _h && !_layoutOnly; j++)
                for (int i = 0; i < _w; i++)
                {
                    if (j < (int)(top + 3 * k)) Blend(i, j, ((i * 0.906f + j * 0.423f) / k) % 16 < 8 ? pal.StripeA : pal.StripeB, 1f);
                    else Blend(i, j, default, 0.34f);
                }
            float textY = at.FootTop + 3 + (at.FootH > 34 ? 4 : 0), cy = (textY + 15) * k;
            int px = Px(at, at.Tablet ? 14 : 13.5f);
            float version = Text("HPEngine " + AppVersion.Current, at.X0 * k, Mid(cy, px), px, false, pal.Dim);
            float notice = UpdateNotice(at, pal, cy);
            PadHints(at, pal, cy, at.X0 * k + version + 16 * k, notice);
        }

        // "HPEngine X is available · What's new" at the right of the footer, one control: it opens the release's page. Its
        // rectangle does not depend on the words. Returns where the footer's free room ends.
        static float UpdateNotice(Arrangement at, Palette pal, float cy)
        {
            if (_known is not { } found) return at.Right * at.K;
            float k = at.K, w = MathF.Min(at.Tablet ? 500 : 440, at.Right - at.X0 - 120);
            float y = MathF.Min(at.FootTop + 3 + (at.FootH > 34 ? 4 : 0) - 7, at.H - at.SafeB - 44);
            var it = new Item { Id = "release", Label = Tr.F("HPEngine %@ is available", found.Version), X = (at.Right - w) * k, Y = y * k, W = w * k, H = 44 * k, Kind = Kind.Small };
            int px = Px(at, at.Tablet ? 14 : 13.5f);
            string news = Tr.T("What's new");
            float icon = 16 * k, gap = 6 * k, dot = Measure(" · ", px, false), nw = Measure(news, px, false);
            string line = Fit(it.Label, px, it.W - icon - gap - dot - nw - 12 * k);
            float start = it.X + it.W - 6 * k - (icon + gap + Measure(line, px, false) + dot + nw);
            it.Face = (start - 8 * k, cy - 14 * k, it.X + it.W - start + 8 * k, 28 * k);
            it.Draw = () =>
            {
                float x = start, ty = Mid(cy, px);
                // the cursor around the words, not the control's whole (fixed) rectangle
                if (Focused(it)) Round(x - 8 * k, cy - 14 * k, it.X + it.W - x + 8 * k, 28 * k, 10 * k, pal.Title, 1f, 3 * k);
                Circle(x + icon / 2, cy, icon / 2, 1.3f * k, pal.Accent, 1f);
                Line(x + icon / 2, cy - 4 * k, x + icon / 2, cy + 3.5f * k, 1.3f * k, pal.Accent, 1f);
                Line(x + icon / 2 - 3 * k, cy + 0.5f * k, x + icon / 2, cy + 3.5f * k, 1.3f * k, pal.Accent, 1f);
                Line(x + icon / 2 + 3 * k, cy + 0.5f * k, x + icon / 2, cy + 3.5f * k, 1.3f * k, pal.Accent, 1f);
                x += icon + gap;
                x += Text(line, x, ty, px, false, pal.Accent);
                x += Text(" · ", x, ty, px, false, pal.Dim);
                Text(news, x, ty, px, false, pal.Accent);
            };
            Items.Add(it);
            return start - 22 * k;
        }

        // A game's tab, in mockup pixels.
        static (float X, float Y, float W, float H) TabAt(Arrangement at, int g)
        {
            float gap = 6, w = MathF.Min(at.Tablet ? 168 : 132, (at.Right - SettingsW(at) - 8 - (at.X0 - 4) - 2 * gap) / 3);
            return (at.X0 - 4 + g * (w + gap), at.Top, w, at.BarH);
        }
        static float SettingsW(Arrangement at) => at.Tablet ? 152 : 136;

        // Under the chosen game's tab: a plate and a line in the accent colour.
        static void TabPlate(Arrangement at, Palette pal, int g)
        {
            float k = at.K;
            var (x, y, w, h) = TabAt(at, g);
            Round(x * k, y * k, w * k, h * k, 10 * k, White, 0.10f);
            Round((x + 16) * k, (y + h - 5) * k, (w - 32) * k, 2 * k, k, pal.Accent, 1f);
        }

        // plate: the chosen tab has its plate (a transition's plate goes from tab to tab: MobileShell.Motion.cs).
        static void TabBar(Arrangement at, Palette pal, bool plate = true)
        {
            float k = at.K, settingsW = SettingsW(at), settingsX = at.Right - settingsW;
            for (int g = 0; g < 3; g++)
            {
                var tab = TabAt(at, g);
                var it = new Item { Id = "game" + (g + 1), Label = Tr.T("Harry Potter") + " " + (g + 1), X = tab.X * k, Y = tab.Y * k, W = tab.W * k, H = tab.H * k, Kind = Kind.Small, Game = g, Enabled = !Copying };
                it.Draw = () =>
                {
                    bool on = it.Game == _sel;
                    if (on && plate) TabPlate(at, pal, it.Game);
                    var (s, px) = Sized(it.Label, Px(at, at.Tablet ? 19 : 16), it.W - 8 * k);
                    Text(s, it.X + (it.W - Measure(s, px, false)) / 2, Mid(it.Y + it.H / 2, px), px, false, on ? pal.Text : pal.Dim);
                    if (Focused(it)) Ring(it, 10 * k);
                };
                Items.Add(it);
            }
            var settings = new Item { Id = "options", Label = Tr.T("Settings"), X = settingsX * k, Y = at.Top * k, W = settingsW * k, H = at.BarH * k, Kind = Kind.Small };
            settings.Draw = () =>
            {
                Quiet(settings, pal, 10 * k);
                float icon = 18 * k, space = 6 * k;
                var (s, px) = Sized(settings.Label, Px(at, at.Tablet ? 18 : 16), settings.W - icon - space - 20 * k);
                float x = settings.X + (settings.W - icon - space - Measure(s, px, false)) / 2, cy = settings.Y + settings.H / 2;
                Gear(x + icon / 2, cy, icon / 24f, pal.Text);
                Text(s, x + icon + space, Mid(cy, px), px, false, pal.Text);
            };
            Items.Add(settings);
        }

        // The desktop's quiet button: an accent 55 % outline on a white 5.5 % face.
        static void Quiet(Item it, Palette pal, float radius)
        {
            float k = _k;
            Round(it.X, it.Y, it.W, it.H, radius, White, 0.055f);
            Round(it.X, it.Y, it.W, it.H, radius, pal.Accent, 0.55f, MathF.Max(1, k));
            if (Focused(it)) Ring(it, radius);
        }

        // A primary-button row's button: filled with the accent (Primary) or quiet; `triangle` before the label.
        static void Action(Arrangement at, Palette pal, string id, string label, float x, float w, Kind kind, bool triangle = false, bool enabled = true)
        {
            float k = at.K;
            var it = new Item { Id = id, Label = label, X = x * k, Y = at.PlayY * k, W = w * k, H = at.PlayH * k, R = 12 * k, Kind = kind, Enabled = enabled };
            it.Draw = () =>
            {
                Rgb ink = it.Kind == Kind.Primary ? pal.OnAccent : pal.Text;
                if (it.Kind == Kind.Primary) { Round(it.X, it.Y, it.W, it.H, 12 * k, pal.Accent, 1f); if (Focused(it)) Ring(it, 12 * k); }
                else Quiet(it, pal, 12 * k);
                float icon = triangle ? 14 * k : 0, space = triangle ? 9 * k : 0;
                var (s, px) = Sized(it.Label, Px(at, at.Tablet ? 22 : 19), it.W - icon - space - 16 * k);
                float tx = it.X + (it.W - icon - space - Measure(s, px, false)) / 2, cy = it.Y + it.H / 2;
                if (triangle) Triangle(tx, cy - icon / 2, icon, ink);
                Text(s, tx + icon + space, Mid(cy, px), px, false, ink, it.Enabled ? 1f : 0.4f);
            };
            Items.Add(it);
        }

        // ── the stage ─────────────────────────────────────────────────────────────────────────────────────────────
        static void ComposeStage(Arrangement at, Palette pal, Part parts = Part.All)
        {
            float k = at.K, x = at.X0 * k, colW = at.ColW * k;
            var game = _games[_sel];
            if ((parts & Part.Picture) != 0) Backdrop(at, pal, Shot(), game.Ready ? 1f : 0.70f, !game.Ready);
            if ((parts & Part.Fades) != 0) Backdrop(at, pal, null, 1f, false);
            if ((parts & Part.Chrome) != 0) { Footer(at, pal); TabBar(at, pal, plate: (parts & Part.Picture) != 0); }
            if ((parts & Part.Column) == 0) return;

            // the title: a fixed box, at most two lines standing on its bottom edge; a longer one gets a smaller size
            string name = Tr.T(game.Title);
            float fs = at.TitleFs;
            var lines = Wrap(name, Px(at, fs), true, colW);
            while (fs > 20 && (lines.Count > 2 || lines.Any(l => Measure(l, Px(at, fs), true) > colW)))
                lines = Wrap(name, Px(at, --fs), true, colW);
            int titlePx = Px(at, fs);
            float lineH = fs * 1.04f * k, ty = (at.TitleY + at.TitleH) * k - lines.Count * lineH;
            // the serif's cell is 1.21 em with the letters low in it: raised so they stand where the prototype's line box puts them
            foreach (string l in lines) { Text(l, x, ty - 0.24f * fs * k, titlePx, true, pal.Title); ty += lineH; }

            // The status line. A target with an import (Android): the player is asked for the folder; the copy's progress or
            // its refusal are shown for the game they belong to.
            var job = _importGame == _sel ? _import : null;
            bool asks = !game.Ready && Import is not null, copying = job is { Finished: false }, blocked = game.Ready && _playBlocked != null;
            int statusPx = Px(at, at.Tablet ? 18 : 15);
            float cy = (at.StatusY + 10) * k, sx = x + 16 * k;
            if (!blocked)
            {
                string status = game.Ready ? Tr.T("Ready to play")
                    : !copying ? Tr.T("Not installed")
                    : job.Total == 0 ? Tr.T("Looking for the game") : !job.Checked ? Tr.T("Checking the game files")
                    : Tr.F("Copying… %@ of %@", GameImport.Megabytes(job.Done), GameImport.Megabytes(job.Total));
                Rgb ink = game.Ready ? OkDot : pal.Dim;
                if (game.Ready) Round(x, cy - 4 * k, 8 * k, 8 * k, 4 * k, ink, 1f);
                else Circle(x + 4 * k, cy, 4 * k, 1.5f * k, ink, 1f);
                status = Fit(status, statusPx, colW - 16 * k);
                float used = Text(status, sx, Mid(cy, statusPx), statusPx, false, ink);
                if (game.Ready && _sel == 1 && _slots.Count(s => s.Used) is int saved and > 0)
                    Text(Fit(Tr.SavedGames(saved), statusPx, colW - 30 * k - used), sx + used + 14 * k, Mid(cy, statusPx), statusPx, false, pal.Dim);
            }

            // the primary button(s), at one place for every game
            if (game.Ready && _sel == 1)
            {
                // HP2's front end, as its Game.exe: Load Game is the primary one once a slot is used, else New Game
                bool any = _slots.Any(s => s.Used);
                Action(at, pal, "hp2new", Hp2Word("MainMenu", "IDC_NewGame"), at.X0, at.NewW, any ? Kind.Secondary : Kind.Primary);
                Action(at, pal, "hp2load", Hp2Word("MainMenu", "IDC_LoadGame"), at.X0 + at.NewW + 12, at.LoadW, any ? Kind.Primary : Kind.Secondary, enabled: any);
            }
            else if (game.Ready) Action(at, pal, "play", Tr.T("Play"), at.X0, at.Tablet ? 160 : 136, Kind.Primary, triangle: true);
            else if (asks) Action(at, pal, copying ? "cancel" : "import", Tr.T(copying ? "Cancel" : "Choose folder…"), at.X0, at.Tablet ? 250 : 200, copying ? Kind.Secondary : Kind.Primary);

            if (game.Ready) StageRows(at, pal);
            else Zone(at, pal, game, job, asks, copying);

            // why Play did not start the game, under the panel (the panel stays usable: a mod is turned off there)
            if (blocked)
            {
                int px = Px(at, at.Tablet ? 15 : 12);
                float y = (at.PanelY + at.PanelH + 4) * k, step = px * 1.25f;
                float tx = x + 16 * k, textW = (at.Right - at.X0 - 16) * k;
                Circle(x + 4 * k, y + step / 2, 4 * k, 4 * k, Warn, 1f);
                var said = Wrap(PhoneText.Of(_playBlocked), px, false, textW);
                int room = Math.Max(1, (int)((at.FootTop * k - y) / step));
                for (int i = 0; i < said.Count && i < room; i++, y += step)
                    Text(i == room - 1 && said.Count > room ? Fit(said[i] + " " + said[i + 1], px, textW) : said[i], tx, y, px, false, Warn);
            }
        }

        // The panel of a game that is there: the same two rows for every game. A row that does not apply stays in its place,
        // dimmed, with the reason.
        static void StageRows(Arrangement at, Palette pal)
        {
            float k = at.K;
            var info = Info();
            Round(at.X0 * k, at.PanelY * k, at.PanelW * k, at.PanelH * k, 14 * k, White, 0.055f);
            Round(at.X0 * k, at.PanelY * k, at.PanelW * k, at.PanelH * k, 14 * k, pal.Accent, 0.55f, MathF.Max(1, k));
            Round(at.X0 * k + k, (at.PanelY + 1 + at.RowH) * k, at.PanelW * k - 2 * k, MathF.Max(1, k), 0, White, 0.08f);

            void Row(int n, string id, string label, string value, string why, bool combo)
            {
                var it = new Item { Id = id, Label = label, X = at.X0 * k, Y = (at.PanelY + 1 + n * (at.RowH + 1)) * k, W = at.PanelW * k, H = at.RowH * k, Kind = Kind.Secondary, Enabled = why == null };
                it.Draw = () =>
                {
                    float cy = it.Y + it.H / 2, right = it.X + it.W - 12 * k;
                    int namePx = Px(at, at.Tablet ? 19 : 16), valuePx = Px(at, at.Tablet ? 16 : 14);
                    var (name, npx) = Sized(it.Label, namePx, it.W * 0.42f);
                    Text(name, it.X + 16 * k, Mid(cy, npx), npx, false, pal.Text, it.Enabled ? 1f : 0.45f);
                    float room = it.W - 36 * k - Measure(name, npx, false) - 16 * k;
                    if (why != null)
                    {
                        var (s, px) = Sized(why, valuePx, room);
                        Text(s, right - Measure(s, px, false), Mid(cy, px), px, false, pal.Dim, 0.85f);
                    }
                    else if (combo)
                    {
                        float cw = (at.Tablet ? 190 : 160) * k, ch = (at.Tablet ? 42 : 36) * k, cx = it.X + it.W - 12 * k - cw, top = cy - ch / 2;
                        Round(cx, top, cw, ch, 10 * k, White, 0.055f);
                        Round(cx, top, cw, ch, 10 * k, pal.Accent, 0.55f, MathF.Max(1, k));
                        var (s, px) = Sized(value, valuePx + Px(at, 1), cw - 44 * k);
                        Text(s, cx + 12 * k, Mid(cy, px), px, false, pal.Text);
                        Chevron(cx + cw - 18 * k, cy, k, pal.Text, 1f, 1);
                    }
                    else
                    {
                        var (s, px) = Sized(value, valuePx, room - 14 * k);
                        Text(s, right - 14 * k - Measure(s, px, false), Mid(cy, px), px, false, pal.Dim);
                        Chevron(right - 4 * k, cy, k, pal.Text, 1f, 0);
                    }
                    if (Focused(it)) Round(it.X + 2 * k, it.Y + 2 * k, it.W - 4 * k, it.H - 4 * k, 12 * k, pal.Title, 1f, 3 * k);
                };
                Items.Add(it);
            }

            var menu = info.Menu is { Visible: true } m ? m : null;
            // nothing to choose: the row says which language the edition has (author 2026-12-30), and opens nothing
            string only = info.Menu is { Languages: { Count: 1 } one } ? Tr.T(one[0].Label) : Tr.T("Game default");
            Row(0, "language", Tr.T("Language"), menu == null ? null : LanguageLabel(menu, menu.Index), menu == null ? only : null, true);
            Row(1, "mods", Tr.T("Mods"),
                info.Mods == 0 ? Tr.T("None") : Tr.F("%@ of %@ on", info.ModsOn.ToString(CultureInfo.InvariantCulture), info.Mods.ToString(CultureInfo.InvariantCulture)),
                _games[_sel].N == 3 ? Tr.T("Not for this game") : null, false);
        }

        // A game that is not there: in the panel's place, how to put it there (or why the chosen folder was refused).
        static void Zone(Arrangement at, Palette pal, Game game, ImportJob job, bool asks, bool copying)
        {
            float k = at.K, x = at.X0 * k, y = at.PanelY * k, w = at.ColW * k, h = at.PanelH * k;
            Round(x, y, w, h, 14 * k, White, 0.04f);
            Dashed(x, y, w, h, 14 * k, MathF.Max(1, 1.5f * k), 5 * k, pal.Accent, 0.55f);
            if (copying)
            {
                float share = job.Total > 0 ? Math.Clamp((float)job.Done / job.Total, 0f, 1f) : 0f;
                Round(x + 18 * k, y + h / 2 - 3 * k, w - 36 * k, 6 * k, 3 * k, White, 0.18f);
                if (share > 0) Round(x + 18 * k, y + h / 2 - 3 * k, MathF.Max(6 * k, (w - 36 * k) * share), 6 * k, 3 * k, pal.Accent, 1f);
                return;
            }
            string text = job?.Error is string refused ? PhoneText.Of(refused)
                : asks ? (game.Why.Length == 0 ? "" : Tr.F("The folder %@ in %@ is not this game (%@).", game.Folder, game.Root[..^(game.Folder.Length + 1)], PhoneText.Of(game.Why)) + " ")
                    + Tr.T("Choose the folder of your installed PC game (the one with System and Maps inside). It is copied into the app.")
                : game.Why.Length == 0 ? Tr.F("Copy your installed PC game folder into %@ and name it %@.", _place, game.Folder)
                : Tr.F("The folder %@ in %@ is not this game (%@).", game.Folder, _place, PhoneText.Of(game.Why));
            Circle(x + 33 * k, y + h / 2, 11 * k, 2 * k, pal.Dim, 1f);
            Circle(x + 33 * k, y + h / 2, 3.5f * k, 2 * k, pal.Dim, 1f);
            // the whole sentence inside the zone: a smaller size until it fits
            float fs = at.Tablet ? 17 : 14, textW = w - 76 * k;
            var lines = Wrap(text, Px(at, fs), false, textW);
            while (fs > 9 && lines.Count * fs * 1.35f * k > h - 12 * k) lines = Wrap(text, Px(at, --fs), false, textW);
            int px = Px(at, fs);
            float step = fs * 1.35f * k, ly = y + (h - lines.Count * step) / 2;
            foreach (string l in lines) { Text(Fit(l, px, textW), x + 58 * k, Mid(ly + step / 2, px), px, false, pal.Dim); ly += step; }
        }

        // ── HP2's New Game / Load Game over the stage's palette: Back and the heading, the six slots three by two ───
        static void ComposeHp2(Arrangement at, Palette pal)
        {
            float k = at.K;
            Gradient(pal);
            Footer(at, pal);
            TabBar(at, pal);
            float y = at.Top + at.BarH + (at.Tablet ? 16 : 6), bw = at.Tablet ? 130 : 110;
            var back = new Item { Id = "back", Label = Tr.T("Back"), X = at.X0 * k, Y = y * k, W = bw * k, H = 44 * k, Kind = Kind.Secondary };
            back.Draw = () =>
            {
                Quiet(back, pal, 10 * k);
                var (s, px) = Sized(back.Label, Px(at, at.Tablet ? 17 : 16), back.W - 34 * k);
                float tx = back.X + (back.W - 20 * k - Measure(s, px, false)) / 2, cy = back.Y + back.H / 2;
                Chevron(tx + 5 * k, cy, k, pal.Accent, 1f, 2);
                Text(s, tx + 20 * k, Mid(cy, px), px, false, pal.Accent);
            };
            if (_page != Page.Hp2Replace) Items.Add(back);

            string section = _page == Page.Hp2New ? "NewGame" : "LoadGame";
            string head = _page == Page.Hp2Replace ? Hp2FrontEnd.Ui("HPMenu", "All", "Select_Game_0002") : Hp2Word(section, "IDC_Title");
            float hx = _page == Page.Hp2Replace ? at.X0 : at.X0 + bw + 16;
            var (title, titlePx) = Sized(head, Px(at, at.Tablet ? 40 : 32), (at.Right - hx) * k, true);
            Text(title, hx * k, Mid((y + 22) * k, titlePx, true) - 2 * k, titlePx, true, pal.Title);

            string note = _page == Page.Hp2Replace
                ? Hp2FrontEnd.Label(_replace, "", "").TrimEnd(' ', '-') + ": " + Hp2FrontEnd.Ui("HPMenu", "All", "Select_Game_0001")
                : Hp2Word(section, "IDC_Instructions");
            float ny = y + 44 + (at.Tablet ? 16 : 8), gy = ny + (at.Tablet ? 34 : 26);
            var (said, notePx) = Sized(note, Px(at, at.Tablet ? 16 : 14), (at.Right - at.X0) * k);
            Text(said, at.X0 * k, Mid((ny + 9) * k, notePx), notePx, false, pal.Dim);

            if (_page == Page.Hp2Replace)
            {
                void Answer(string id, string label, float x) => Items.Add(new Item { Id = id, Label = label, X = x * k, Y = gy * k, W = 160 * k, H = at.PlayH * k, Kind = Kind.Secondary });
                Answer("yes", Tr.T("Yes"), at.X0);
                Answer("no", Tr.T("No"), at.X0 + 172);
                _focus ??= "no";
                return;
            }
            float gap = at.Tablet ? 14 : 10, sw = (at.Right - at.X0 - 2 * gap) / 3, sh = MathF.Min((at.FootTop - 8 - gy - gap) / 2, at.Tablet ? 230 : 130);
            foreach (var s in _slots)
                Slot(at, pal, s, section, (at.X0 + (s.N - 1) % 3 * (sw + gap)) * k, (gy + (s.N - 1) / 3 * (sh + gap)) * k, sw * k, sh * k);
            _focus ??= Items.Find(i => i.Enabled && i.Id.StartsWith("slot", StringComparison.Ordinal))?.Id ?? "back";
        }
    }
}
