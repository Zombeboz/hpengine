// NOT ORIGINAL (DECISIONS 2026-12-28 "Phones: an in-engine start screen for the three games"): a phone has no launcher
// (launcher/Desktop is Avalonia, launcher/Launcher.swift is AppKit, and an app cannot start another process), so the
// engine itself shows the start screen there: the three games, which of them are on the device, Play.
//
// Look (author 2026-12-30, the redesign's variant B, MobileShell.Stage.cs): the desktop launcher's vocabulary — the three
// games' tabs, "Settings", the title in the launcher's serif in the game's accent colour, a status line, Play, a panel of
// rows, a footer — over the chosen game's picture, which covers the whole screen. Every control has its place from the
// screen alone. The palette is the desktop launcher's (launcher/Desktop/MainWindow.cs Th.Use), the pictures are the
// launcher's own at full width (launcher/shots/wide, read by Jpeg.cs), the words its translation tables (launcher/Desktop/Tr.cs).
// The sizes are the prototype's CSS pixels times `k` (its phone is 956 x 440, its tablet 1180 x 885).
//
// What it decides is the launcher's, by the launcher's own code (hpengine/packaging/LauncherPlay.cs, InstallRoot.cs):
// which folder is which installed game, each game's Play arguments, HP2's front end (New Game / Load Game and the six
// slots). The folders: <documents>/hp1, hp2, hp3 (author 2026-12-29); HP1's older name `game` (as the iOS target always
// had) is still taken when there is no hp1. The port's own files of every game are beside them, never inside:
// <documents>/HP1Data (phones only, DECISIONS 2026-12-29; a desktop keeps HP1's inside its folder), HP2Data, HP3Data.
//
// Drawing: the screen is composed on the CPU (rectangles, pictures, text from the bundled fonts through Core's outline
// filler, UENativeFont.CellCoverage) and shown as one quad of the engine's 2D shader (Hud/shaders/hud.hlsl, the CanvasTile
// branch) on an SDL GPU device of its own, which is released before the game starts and makes its own.
// Input: a tap, a swipe, the mouse, the keyboard, a gamepad (PadMap's buttons; a held direction repeats at the menus'
// pace, UEInput.NavRepeatDelay / NavRepeatInterval).
//
// "Settings" (author 2026-12-29 as "Options"), top right: everything else the screen offers is in a sheet on the right
// (MobileShell.Sheet.cs: the game's language and mods and its log; the editor of the on-screen controls, TouchEditor.cs,
// and About). Up from Play reaches it, Down goes back and on to the rows; the pad's Start opens and closes the sheet.
// The cursor's ring is drawn only after keyboard or gamepad input; a finger or the mouse hides it. MobileShell.TouchEditor (a phone's entry
// point sets it): the sheet has a "Touch controls" row; a desktop has no such row.
//
// Entry: Program.RunMobileShell(documents, args, place, language) — the one call of a phone's entry point; on a desktop
// `--mobile-shell <dir>` (HPEngineProgram.Run). Check-only arguments (tools/mobile/shell_check.py):
//   --mobile-shell-event [<visit>@]<frame>:<event>   (visit: the app's n-th start in a row of returns, default 1)
//                                          shot=<png> | tap=<item or x,y> | click=<item or x,y> | swipe=left|right |
//                                          pad=<A|B|Start|LB|RB|Up|Down|Left|Right|StickLeft|StickRight|StickUp|StickDown>[,<frames held>] |
//                                          key=<Return|Escape|Left|Right|Up|Down> | rescan | quit
//                                          picture=<name>,<png> (a bundled picture as Jpeg.cs read it)
//   --mobile-shell-print                   the chosen game's arguments are printed and no game starts
//   --mobile-shell-safe <l>,<t>,<r>,<b>    the safe area's insets in pixels (a phone's camera cut-out)
//   --mobile-shell-lang <code>             the interface language (Tr.Codes)
//   --mobile-shell-place <text>            where the player puts a game folder, as the sentence names it
//   --mobile-shell-also <dir>              MobileShell.Also
//   --mobile-shell-import <dir>            "Choose folder…" on a missing game's stage, the picker answering <dir> ("": closed)
//   --mobile-shell-for <seconds>            the player's own loop, closed after that time (nothing scripted)
//   --mobile-shell-reduce-motion           the system's "reduce motion" is on
//   event drag=<x0>,<y0>,<x1>,<y1>,<steps> a finger's even path, one move a frame, and its lift
//   event m-down|m-move|m-up=<x>,<y>       the mouse's button and way
//   event snap=<png>                       the frame as it is; shot=<png> first ends a running transition or press
//                                          event wait-import: holds the check's frames until the copy ended
//   --mobile-shell-touch-layout <file>     the "Touch controls" item and editor, the layout kept in <file> (a phone's
//                                          entry point keeps it itself)
//   event drag=<from>><to>                 (from, to: item or x,y) a finger down, moved and lifted
//   --mobile-shell-session <visit> <argument>  one more engine argument of the game started in that visit
// and the one argument a phone's entry point adds when it starts the app again after a game (MobileShell.AgainArgs):
//   --mobile-shell-back <visit>:<game>     this start is the <visit>-th in a row; game <game> (1..3) was played and is on the stage
using System.Diagnostics;
using System.Globalization;
using HP1.UEScript;
using HPEngine.Input;
using HPEngine.Launcher;
using HPEngine.Packaging;
using SDL;
using static SDL.SDL3;

namespace HPEngine
{
    static unsafe partial class Program
    {
        // documents: the folder the player copies the games into (hp1, hp2, hp3). place: that folder as the player
        // finds it ("Files → On My iPhone → HPEngine"); null: its path. language: the system's preferred language (any
        // form Tr.Primary reads: "ru", "pt-BR"); null: Tr.SystemLanguage. args: everything else, handed to the game.
        internal static int RunMobileShell(string documents, string[] args, string place = null, string language = null)
        {
            string[] play = MobileShell.Choose(documents, args, place, language, out string[] rest);
            if (play is null || MobileShell.PrintOnly) return MobileShell.ExitCode;
            // The games keep their state in statics (Core and the frontend), so a second game in one process is not possible;
            // the game's end is this call's end.
            int code = Run([.. play, .. rest, .. MobileShell.SessionArgs()]);
            if (UEHandheld.Is) MobileShell.Ended(code);
            return code;
        }

        // SDL's quit event reached the game (a phone: the system is taking the app down; a desktop: the application's Quit).
        internal static volatile bool SystemQuit;
    }

    static unsafe partial class MobileShell
    {
        public static bool PrintOnly;   // --mobile-shell-print

        // NOT ORIGINAL (author 2026-12-29, DECISIONS "Phones: quitting a game returns to the start screen"). On a phone a
        // game that ended by itself (its own Exit / Quit, any end with exit 0) is followed by the start screen, on the game
        // that was played. A second game cannot run in the process of a first one (their state is in statics), so the
        // entry point starts the APP again and ends this process (Android: AndroidEntry; iOS cannot, and ends the app).
        // Not after the system's quit (the app is being closed) and not after a failed start.
        public static int BackTo;       // after RunMobileShell: the game (1..3) the start screen comes back on; 0: the app ends
        public static bool StartsAgain; // the entry point can start the app again
        static int _visit = 1, _back, _played;
        static readonly List<(int Visit, string Argument)> Session = new();
        public static string[] SessionArgs() => Session.Where(s => s.Visit == _visit).Select(s => s.Argument).ToArray();
        public static void Ended(int code)
        {
            BackTo = code == 0 && !Program.SystemQuit ? _played : 0;
            Console.WriteLine($"[Shell] game {_played} ended: exit {code}, {(Program.SystemQuit ? "the system's quit" : "the game's end")}: "
                + (BackTo == 0 ? "the app ends" : StartsAgain ? "back to the start screen" : "back to the start screen wanted, this target ends the app"));
        }
        // The app's arguments for its next start after a game.
        public static string[] AgainArgs(string[] args)
        {
            var a = args.ToList();
            int i = a.IndexOf("--mobile-shell-back");
            if (i >= 0) a.RemoveRange(i, 2);
            return [.. a, "--mobile-shell-back", $"{_visit + 1}:{BackTo}"];
        }
        public static int ExitCode;   // Choose returned null: 0 the window was closed, 2 no window or GPU device, 3 a check's events ended without a choice

        public sealed record Game(int N, string Folder, string Root, bool Ready, string Why, string Title);

        const string Hp1Folder = "hp1", Hp1OldFolder = "game", Hp2Folder = "hp2", Hp3Folder = "hp3";
        // A second place a game folder is taken from as it lies when `documents` has none (Android: the app's folder on the
        // shared storage, Android/data/<package>/files, which a computer or a file manager can fill); null: none.
        public static string Also;
        // A phone's game import (Android: the system folder picker, android/AndroidImport.cs): starts copying the folder
        // the player names into `target`; whyNot is WhyNot for that game. null: none on this target (the player copies the
        // folder in by hand, as on iOS). With it a missing game's stage has "Choose folder…".
        public static Func<string, Func<string, string>, ImportJob> Import;

        // A game's folder: <documents>/<name>; without one, the same name in Also when it is there.
        static string GameDir(string documents, string name)
        {
            string own = Path.Combine(documents, name);
            return !Directory.Exists(own) && Also is not null && Directory.Exists(Path.Combine(Also, name)) ? Path.Combine(Also, name) : own;
        }

        // HP1's folder: hp1; without one, the older name `game` when that folder is there.
        static string Hp1Dir(string documents)
        {
            string hp1 = GameDir(documents, Hp1Folder), old = Path.Combine(documents, Hp1OldFolder);
            return !Directory.Exists(hp1) && Directory.Exists(old) ? old : hp1;
        }

        // The folder the port's HP2 and HP3 files are kept beside (HP2Data, HP3Data: the launcher's rule, beside HP1's game
        // folder): always in `documents`, wherever HP1's folder was taken from.
        static string Beside(string documents) => Path.Combine(documents, Hp1Folder);

        // Is `dir` game 1, 2 or 3, by the launcher's rules for a game folder the player names? null: yes; "": there is no
        // such folder; else what it lacks.
        public static string WhyNot(int game, string dir)
        {
            if (!Directory.Exists(dir)) return "";
            try
            {
                return game switch
                {
                    1 => InstallRoot.IsHp1(dir) ? null : Lacks(dir, "HPBase.u"),
                    2 => InstallRoot.Hp2Valid(dir) ? null : Lacks(dir, "hgame.u", "Engine.dll"),
                    _ => Hp3Scope.Why(dir) is null ? null : Lacks(dir, InstallRoot.Hp3Marker),
                };
            }
            // a folder another program put on the shared storage and the system does not let the app read
            catch (UnauthorizedAccessException) { return "the app is not allowed to read it"; }
        }

        // Which of the three games are in `documents`, by the launcher's rules for a game folder the player names.
        public static Game[] Detect(string documents)
        {
            string hp1 = Hp1Dir(documents), hp2 = GameDir(documents, Hp2Folder), hp3 = GameDir(documents, Hp3Folder);
            string w1 = WhyNot(1, hp1), w2 = WhyNot(2, hp2), w3 = WhyNot(3, hp3);
            bool r1 = w1 is null;
            // HP1's title by its edition, the launcher's rule (GameTitle.For) on the edition Core recognises by the game's
            // files; no folder or an unrecognised one: the launcher's neutral "Harry Potter".
            string title1 = GameTitle.For(!r1 ? null : UEEdition.Of(hp1).Data switch
            {
                UEEdition.DataSet.US153 => "US 1.53",
                UEEdition.DataSet.CITY_PL => "City re-release",
                UEEdition.DataSet.MODDED_EN => "Modded re-release",
                UEEdition.DataSet.UK11 => "UK 1.1",
                UEEdition.DataSet.RU_EA => "RU EA",
                _ => null,
            });
            return new[]
            {
                new Game(1, Path.GetFileName(hp1), hp1, r1, w1, title1),
                new Game(2, Hp2Folder, hp2, w2 is null, w2, Hp2FrontEnd.Title),
                new Game(3, Hp3Folder, hp3, w3 is null, w3, Hp3Scope.Title),
            };
        }

        // The engine's arguments for a game, the launcher's (StartMap / Hp2FrontEnd / Hp3Scope PlayArgs) but its
        // --launched-by-launcher: nobody captures the engine's output here, so a start-up failure shows the engine's own
        // dialog (FatalDialog), as a direct start does. hp2Cmdline: Hp2FrontEnd.CommandLine's.
        public static string[] PlayArgs(string documents, int game, string hp2Cmdline, string startMap = null)
        {
            string beside = Beside(documents);
            List<string> a = game switch
            {
                1 => [.. StartMap.PlayArgs(Hp1Dir(documents), startMap), "--hp1-data", PhoneFolders.Data(documents, 1)],   // HP1's port files beside the game folder (phones only)
                2 => Hp2FrontEnd.PlayArgs(GameDir(documents, Hp2Folder), Hp2FrontEnd.SaveDir(beside), hp2Cmdline),
                _ => Hp3Scope.PlayArgs(GameDir(documents, Hp3Folder), beside),
            };
            a.Remove(FatalDialog.LauncherFlag);
            return a.ToArray();
        }

        // ── palette: launcher/Desktop/MainWindow.cs Th.Use, per game ──────────────────────────────────────────────
        readonly record struct Rgb(float R, float G, float B)
        {
            public static Rgb Hex(int v) => new(((v >> 16) & 255) / 255f, ((v >> 8) & 255) / 255f, (v & 255) / 255f);
        }
        // Glow, StripeA, StripeB: the desktop's glow top right and the footer's striped line.
        sealed record Palette(Rgb Top, Rgb Mid, Rgb Bottom, Rgb Title, Rgb Accent, Rgb OnAccent, Rgb Dim, Rgb Text, Rgb Glow, Rgb StripeA, Rgb StripeB);
        static readonly Palette[] Palettes =
        {
            new(Rgb.Hex(0x241A2C), Rgb.Hex(0x17121E), Rgb.Hex(0x0B090F), Rgb.Hex(0xE9BA67), Rgb.Hex(0xDDA953), Rgb.Hex(0x17121E), Rgb.Hex(0xC9C3D1), Rgb.Hex(0xF5F2F7), Rgb.Hex(0xB03442), Rgb.Hex(0xA8323A), Rgb.Hex(0xDDA953)),
            new(Rgb.Hex(0x16241F), Rgb.Hex(0x101A17), Rgb.Hex(0x080D0B), Rgb.Hex(0x9EDDBB), Rgb.Hex(0x6FC29A), Rgb.Hex(0x0C1612), Rgb.Hex(0xBFCEC7), Rgb.Hex(0xF2F6F4), Rgb.Hex(0x2F966A), Rgb.Hex(0x2F7A55), Rgb.Hex(0xB9C6BF)),
            new(Rgb.Hex(0x1B2230), Rgb.Hex(0x131824), Rgb.Hex(0x090B11), Rgb.Hex(0xB3CBEC), Rgb.Hex(0x8DB4E0), Rgb.Hex(0x0F1522), Rgb.Hex(0xBFC9DA), Rgb.Hex(0xF2F5FA), Rgb.Hex(0x608AC8), Rgb.Hex(0x3A5A8C), Rgb.Hex(0xC9A24A)),
        };
        static readonly Rgb White = new(1, 1, 1), OkDot = Rgb.Hex(0xBDEBB8);
        // The stage's first picture per game (launcher/shots; the prototype's).
        static readonly string[] StageShot = { "hp1-norbert-charlie-moon", "hp2-dueling-club", "hp3-hagrid-buckbeak" };

        // ── fonts and pictures ────────────────────────────────────────────────────────────────────────────────────
        static byte[] Resource(string name)
        {
            using Stream s = typeof(MobileShell).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"no embedded {name} (HPEngine.csproj)");
            var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray();
        }
        static UETrueType[] _sans, _serif;
        static readonly Dictionary<(bool Serif, char C, int Px), (byte[] Cov, int W, int H, int Pad, float Advance)> Glyphs = new();
        static readonly Dictionary<string, (byte[] Rgba, int W, int H)> Pictures = new();
        static readonly HashSet<char> NoGlyph = new();

        static (byte[] Rgba, int W, int H) Picture(string name)
        {
            if (!Pictures.TryGetValue(name, out var p))
                // a phone's arrangement takes the 1920-wide set, a tablet's the 4K one (author 2026-12-30)
                Pictures[name] = p = Loading.Remove(name, out var early) ? early.Result : ReadPicture(name, IsTablet(_w, _h, _pointsW, _pointsH));
            return p;
        }

        static (byte[] Rgba, int W, int H) ReadPicture(string name, bool tablet)
        {
            long t0 = Stopwatch.GetTimestamp();
            byte[] rgba = Jpeg.Decode(Resource((name.StartsWith("editor.", StringComparison.Ordinal) ? "HPEngine." : tablet ? "HPEngine.shots." : "HPEngine.shots1920.") + name + ".jpg"), out int w, out int h);
            Console.WriteLine($"[Shell] picture {name}: {w}x{h}, read in {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F0} ms");
            return (rgba, w, h);
        }

        static UETrueType[] Chain(bool serif)
        {
            _sans ??= UENativeFonts.BundledLatin;
            // The launcher's title serif (launcher/fonts/CormorantGaramond-Bold.ttf, SIL OFL 1.1), then the bundled chain for
            // a letter it has not.
            return serif ? _serif ??= new[] { new UETrueType(Resource("HPEngine.fonts.CormorantGaramond-Bold.ttf")) }.Concat(_sans).ToArray() : _sans;
        }

        // A character's coverage cell at `px` pixels per em: the first font of the chain that has it; the line is the first font's.
        static (byte[] Cov, int W, int H, int Pad, float Advance) Glyph(bool serif, char c, int px)
        {
            if (Glyphs.TryGetValue((serif, c, px), out var g)) return g;
            var chain = Chain(serif);
            double s0 = (double)px / chain[0].UnitsPerEm;
            int ascent = (int)Math.Round(chain[0].WinAscent * s0), line = ascent + (int)Math.Round(chain[0].WinDescent * s0);
            int pad = px / 4 + 1;
            foreach (var tt in chain)
            {
                int gi = tt.GlyphIndex(c);
                if (gi == 0) continue;
                double s = (double)px / tt.UnitsPerEm;
                float adv = (float)(tt.Advance(gi) * s);
                int w = (int)MathF.Ceiling(adv) + 2 * pad;
                return Glyphs[(serif, c, px)] = (UENativeFont.CellCoverage(tt, gi, s, 1.0, pad, ascent, w, line), w, line, pad, adv);
            }
            if (c >= 0x20 && NoGlyph.Add(c)) Console.Error.WriteLine($"[Shell] no bundled font has U+{(int)c:X4}: not drawn");
            return Glyphs[(serif, c, px)] = (Array.Empty<byte>(), 0, line, 0, 0f);
        }

        // ── the frame, composed on the CPU ────────────────────────────────────────────────────────────────────────
        static byte[] _px; static int _w, _h;
        static int _pointsW, _pointsH;   // the window in the system's points (a hidden check window: its pixels)

        // Source over. A frame is opaque and stays so; on a cleared buffer the result is a premultiplied layer
        // (MobileShell.Motion.cs).
        static void Blend(int x, int y, Rgb c, float a)
        {
            if (a <= 0f || (uint)x >= (uint)_w || (uint)y >= (uint)_h) return;
            int o = (y * _w + x) * 4;
            if (a >= 1f) { _px[o] = (byte)(c.R * 255f + 0.5f); _px[o + 1] = (byte)(c.G * 255f + 0.5f); _px[o + 2] = (byte)(c.B * 255f + 0.5f); _px[o + 3] = 255; return; }
            _px[o] = (byte)(_px[o] + (c.R * 255f - _px[o]) * a + 0.5f);
            _px[o + 1] = (byte)(_px[o + 1] + (c.G * 255f - _px[o + 1]) * a + 0.5f);
            _px[o + 2] = (byte)(_px[o + 2] + (c.B * 255f - _px[o + 2]) * a + 0.5f);
            _px[o + 3] = (byte)(_px[o + 3] + (255f - _px[o + 3]) * a + 0.5f);
        }

        // A pixel centre's coverage by the rounded rectangle (x, y, w, h, radius r), anti-aliased over one pixel.
        static float Cover(float px, float py, float x, float y, float w, float h, float r)
        {
            float dx = MathF.Abs(px - (x + w / 2)) - (w / 2 - r), dy = MathF.Abs(py - (y + h / 2)) - (h / 2 - r);
            float d = MathF.Sqrt(MathF.Max(dx, 0) * MathF.Max(dx, 0) + MathF.Max(dy, 0) * MathF.Max(dy, 0)) + MathF.Min(MathF.Max(dx, dy), 0) - r;
            return Math.Clamp(0.5f - d, 0f, 1f);
        }

        // border > 0: only that many pixels inside the edge.
        static void Round(float x, float y, float w, float h, float r, Rgb c, float a, float border = 0)
        {
            if (_layoutOnly) return;
            for (int j = (int)MathF.Floor(y); j < (int)MathF.Ceiling(y + h); j++)
                for (int i = (int)MathF.Floor(x); i < (int)MathF.Ceiling(x + w); i++)
                {
                    float cov = Cover(i + 0.5f, j + 0.5f, x, y, w, h, r);
                    if (border > 0) cov -= Cover(i + 0.5f, j + 0.5f, x + border, y + border, w - 2 * border, h - 2 * border, MathF.Max(0, r - border));
                    Blend(i, j, c, cov * a);
                }
        }

        // The picture scaled to cover the rectangle (CSS background-size: cover), its column `focusX` (a share of its width)
        // at `anchorX` of the rectangle's width as far as the picture's edges allow, and at `focusY` down (CSS
        // background-position-y), bilinear; brightness and grey as
        // the CSS filters; `fade`: a pixel's weight towards a colour after the picture (the stage's two fades); clipped to
        // a rounded rectangle of radius r.
        static void Image((byte[] Rgba, int W, int H) im, float x, float y, float w, float h, float r, float brightness, bool grey,
            Func<int, int, (Rgb C, float A)> fade1 = null, Func<int, int, (Rgb C, float A)> fade2 = null, float focusY = 0.5f, float focusX = 0.5f, float anchorX = 0.5f)
        {
            float scale = MathF.Max(w / im.W, h / im.H), ox = Math.Clamp(focusX * im.W - anchorX * w / scale, 0, MathF.Max(0, im.W - w / scale)), oy = (im.H - h / scale) * focusY;
            Span<float> c = stackalloc float[3];
            for (int j = (int)MathF.Floor(y); j < (int)MathF.Ceiling(y + h); j++)
                for (int i = (int)MathF.Floor(x); i < (int)MathF.Ceiling(x + w); i++)
                {
                    float cov = r > 0 ? Cover(i + 0.5f, j + 0.5f, x, y, w, h, r) : 1f;
                    if (cov <= 0) continue;
                    float sx = Math.Clamp(ox + (i + 0.5f - x) / scale - 0.5f, 0, im.W - 1), sy = Math.Clamp(oy + (j + 0.5f - y) / scale - 0.5f, 0, im.H - 1);
                    int x0 = (int)sx, y0 = (int)sy, x1 = Math.Min(x0 + 1, im.W - 1), y1 = Math.Min(y0 + 1, im.H - 1);
                    float fx = sx - x0, fy = sy - y0;
                    for (int ch = 0; ch < 3; ch++)
                    {
                        float a0 = im.Rgba[(y0 * im.W + x0) * 4 + ch], a1 = im.Rgba[(y0 * im.W + x1) * 4 + ch];
                        float b0 = im.Rgba[(y1 * im.W + x0) * 4 + ch], b1 = im.Rgba[(y1 * im.W + x1) * 4 + ch];
                        c[ch] = ((a0 + (a1 - a0) * fx) * (1 - fy) + (b0 + (b1 - b0) * fx) * fy) / 255f;
                    }
                    if (grey) c[0] = c[1] = c[2] = 0.2126f * c[0] + 0.7152f * c[1] + 0.0722f * c[2];   // CSS grayscale(1)
                    var col = new Rgb(c[0] * brightness, c[1] * brightness, c[2] * brightness);
                    if (fade1?.Invoke(i, j) is { A: > 0 } f) col = new Rgb(col.R + (f.C.R - col.R) * f.A, col.G + (f.C.G - col.G) * f.A, col.B + (f.C.B - col.B) * f.A);
                    if (fade2?.Invoke(i, j) is { A: > 0 } g) col = new Rgb(col.R + (g.C.R - col.R) * g.A, col.G + (g.C.G - col.G) * g.A, col.B + (g.C.B - col.B) * g.A);
                    Blend(i, j, col, cov);
                }
        }

        static float Measure(string s, int px, bool serif) { float w = 0; foreach (char ch in s) w += Glyph(serif, ch, px).Advance; return w; }

        // One line, its top at y; returns its width.
        static float Text(string s, float x, float y, int px, bool serif, Rgb c, float a = 1f)
        {
            if (_layoutOnly) return Measure(s, px, serif);
            float pen = x;
            foreach (char ch in s)
            {
                var g = Glyph(serif, ch, px);
                int gx = (int)MathF.Round(pen) - g.Pad, gy = (int)MathF.Round(y);
                for (int j = 0; j < g.H && g.W > 0; j++)
                    for (int i = 0; i < g.W; i++)
                        if (g.Cov[j * g.W + i] is byte v and > 0) Blend(gx + i, gy + j, c, v / 255f * a);
                pen += g.Advance;
            }
            return pen - x;
        }

        // Greedy wrapping at spaces within `width`; a word wider than it stays whole on its own line.
        static List<string> Wrap(string s, int px, bool serif, float width)
        {
            var lines = new List<string>();
            string line = "";
            foreach (string word in s.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string tried = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && Measure(tried, px, serif) > width) { lines.Add(line); line = word; }
                else line = tried;
            }
            if (line.Length > 0) lines.Add(line);
            return lines;
        }

        // ── state ─────────────────────────────────────────────────────────────────────────────────────────────────
        enum Page { Main, Sheet, Hp2New, Hp2Load, Hp2Replace, Editor, About, Licences, List, Mods, ModsRemove, ResetSettings, Saves, SavesReplace }
        enum Kind { Primary, Secondary, Small }   // Small: a tab, "Settings", the update notice (or the sheet's "Done")
        sealed class Item
        {
            public string Id, Label; public float X, Y, W, H, R; public bool Enabled = true; public Kind Kind; public int Game;
            public Action Draw;   // a row drawn by its page, the cursor's ring included
            public (float X, float Y, float W, float H)? Face;   // what lights up under a finger when it is not the whole item
            public bool Has(float px, float py) => px >= X && px < X + W && py >= Y && py < Y + H;
        }

        static string _documents, _place;
        static ImportJob _import;              // a copy in progress, or its error still shown
        static int _importGame = -1;           // the stage's game it is for, 0..2
        static long _importShown = -1;
        static Game[] _games;
        static int _sel;                       // the game on the stage, 0..2
        static Page _page;
        static List<Hp2FrontEnd.Slot> _slots = new();
        static Hp2FrontEnd.Slot _replace;
        static readonly List<Item> Items = new();
        static string _focus;                  // the item the pad's cursor is on
        static bool _ring;                     // the last input was a key's or the pad's: the cursor is shown
        static bool Focused(Item it) => _ring && it.Id == _focus;
        static void Cursor(bool shown) { if (_ring != shown) { _ring = shown; _dirty = true; } }
        static bool Hp2Page => _page is Page.Hp2New or Page.Hp2Load or Page.Hp2Replace;
        static string[] _chosen;               // the engine's arguments once a game is started
        static bool _dirty = true, _quit;
        static (int L, int T, int R, int B) _safe;
        static float _k;
        public static readonly HashSet<string> Fired = new();   // the branches that ran, for the check's verdict

        static void Say(string branch, string line) { Fired.Add(branch); Console.WriteLine($"[Shell] {line}"); }

        static string Hp2Word(string page, string key) => Hp2FrontEnd.Ui("Startup", "IDDIALOG_FrontEndPage" + page, key);

        static void Rescan(bool first = false)
        {
            var now = Detect(_documents);
            if (!first && now.SequenceEqual(_games)) return;
            _games = now; Invalidate();
            foreach (var g in now)
                Console.WriteLine($"[Shell] game {g.N} ({g.Folder}): {(g.Ready ? "ready, " + g.Root : g.Why.Length == 0 ? "no folder " + g.Root : "not this game: " + g.Why)}");
            // the port's own HP2 saves: the front end's scan, as each start of HP2's Game.exe ran it (Hp2FrontEnd.Scan)
            _slots = now[1].Ready ? Hp2FrontEnd.Scan("", new Hp2FrontEnd.Files(Hp2FrontEnd.SaveDir(Beside(_documents))), Hp2FrontEnd.PortSave) : new();
            if (first) _sel = Math.Max(0, Array.FindIndex(now, g => g.Ready));
            if (first && _back >= 1 && _back <= now.Length && now[_back - 1].Ready) { _sel = _back - 1; Say("return", $"back from a game, on game {_back}"); }
            if (Hp2Page && !now[1].Ready) _page = Page.Main;
            _dirty = true;
        }

        static bool Copying => _import is { Finished: false };

        // The import's progress each frame: a new megabyte redraws the line; its end rescans the games.
        static void PollImport()
        {
            if (_import is null) return;
            if (!_import.Finished)
            {
                long shown = _import.Done >> 20 | (_import.Checked ? 1L << 40 : 0);
                if (shown != _importShown) { _importShown = shown; _dirty = true; }
                return;
            }
            if (_importShown == long.MinValue) return;   // already told; an error stays on the stage until the next choice
            _importShown = long.MinValue;
            Say(_import.Error is not null ? "import refused" : _import.Cancelled ? "import cancelled" : "import done",
                _import.Error is not null ? "import refused: " + _import.Error : _import.Cancelled ? "import cancelled" : "import done");
            if (_import.Error is null) _import = null;
            Rescan(); _dirty = true;
        }

        static void Select(int game, string by)
        {
            // the editor's sets, by the shoulders
            if (_page == Page.Editor) { if (by == "shoulder") StepSet(game - _sel, by); return; }
            if (_page != Page.Main || game == _sel || game < 0 || game > 2 || Copying) return;
            _sel = game; _dirty = true; _playBlocked = null; _focus = null; _mods = null;
            Say("select by " + by, $"stage: game {game + 1}, by {by}");
            Feel(Tick.Change);
            Settle(by);
        }

        static void Play(int game, string cmdline, string by)
        {
            if (Blocked(game)) return;
            _chosen = PlayArgs(_documents, game, cmdline, game == 1 ? _startMap : null); _played = game;
            Say($"play hp{game} by {by}", $"play: game {game}, by {by}: {string.Join(' ', _chosen)}");
        }

        static void Back(string by)
        {
            if (_page == Page.Editor) { EditorBack(by); return; }
            if (_page == Page.Main || _modJob != null) return;   // a mod's add: Cancel first
            // back where the page was opened from, the cursor on what opened it
            (_page, _focus) = _page switch
            {
                Page.Sheet => (Page.Main, "options"),
                Page.About => (Page.Sheet, "about"),
                Page.List => (_listFrom, _listOpener),
                Page.Mods => (_modsFrom, "mods"),
                Page.ModsRemove => (Page.Mods, null),
                Page.ResetSettings => (Page.Sheet, "resetsettings"),
                Page.Saves => (Page.Sheet, "saves"),
                Page.SavesReplace => (Page.Saves, null),
                Page.Licences => (Page.About, "licences"),
                Page.Hp2New => (Page.Main, "hp2new"),
                Page.Hp2Load => (Page.Main, "hp2load"),
                _ => (Page.Hp2New, (string)null),
            };
            _dirty = true;
            Say("back by " + by, $"back to {_page}, by {by}");
        }

        static void Activate(Item it, string by)
        {
            if (it is null || !it.Enabled) return;
            Say("activate by " + by, $"activate {it.Id}, by {by}");
            if (it.Id is not ("game1" or "game2" or "game3")) Feel(Tick.Press);   // a tab ticks when the game changes
            if (_page == Page.Mods) { ModsActivate(it.Id, by); return; }
            if (_page == Page.List && it.Id != "back") { ChooseFromList(int.Parse(it.Id.AsSpan(3), CultureInfo.InvariantCulture)); return; }
            if (it.Id == "removeyes") { RemoveMod(true); return; }
            if (it.Id == "resetyes") { ResetSettings(by); return; }
            if (it.Id == "savesyes") { ReplaceSaves(by); return; }
            var files = new Hp2FrontEnd.Files(Hp2FrontEnd.SaveDir(Beside(_documents)));
            switch (it.Id)
            {
                case "import":
                    {
                        // the folder goes into <documents>/<name> even when the game's (unusable) folder was found in Also
                        var g = _games[_sel];
                        int n = g.N;
                        _importGame = _sel; _importShown = -1; _dirty = true;
                        _import = Import(Path.Combine(_documents, n == 1 ? Hp1Folder : n == 2 ? Hp2Folder : Hp3Folder), dir => WhyNot(n, dir));
                        LetGo();   // the picker took the screen meanwhile
                        break;
                    }
                case "cancel": if (_import is not null) _import.Cancel = true; break;
                case "options": OpenSheet(); break;
                case "done": Back(by); break;
                case "sharelog": ShareLog(it); break;
                case "resetsettings": _page = Page.ResetSettings; _focus = null; _dirty = true; break;
                case "saves": OpenSaves(); break;
                case "exportsaves": PickSaves(export: true); break;
                case "importsaves": PickSaves(export: false); break;
                case "language": OpenLanguages(); break;
                case "uilanguage": OpenUiLanguages(); break;
                case "mods": _modsFrom = _page; _page = Page.Mods; _focus = null; _modError = null; _scroll = 0; ModsChanged(); break;
                case "about": case "check": case "autocheck": case "release": case "releasepage": case "source": case "licences": AboutActivate(it.Id, by); break;
                case "touch": LetGo(); EnterEditor(by); break;
                case "game1":
                case "game2":
                case "game3":
                    if (Hp2Page) { _page = Page.Main; _focus = null; _dirty = true; }
                    Select(it.Game, by);
                    break;
                case "play": Play(_sel + 1, null, by); break;
                case "hp2new": _page = Page.Hp2New; _focus = null; _dirty = true; break;
                case "hp2load": _page = Page.Hp2Load; _focus = null; _dirty = true; break;
                case "back": case "no": Back(by); break;
                case "yes":
                    if (Hp2FrontEnd.NewGame(_replace, () => true, files)) Play(2, Hp2FrontEnd.CommandLine(Hp2FrontEnd.Launch.NewGame, _replace.N, ""), by);
                    break;
                default:
                    var slot = _slots[it.Id[^1] - '1'];
                    if (_page == Page.Hp2New)
                    {
                        // a used slot asks first (the original's MessageBoxW of Select_Game_0001)
                        if (Hp2FrontEnd.AsksToReplace(slot)) { _replace = slot; _page = Page.Hp2Replace; _focus = null; _dirty = true; }
                        else if (Hp2FrontEnd.NewGame(slot, () => true, files)) Play(2, Hp2FrontEnd.CommandLine(Hp2FrontEnd.Launch.NewGame, slot.N, ""), by);
                    }
                    else if (Hp2FrontEnd.LoadGame(slot)) Play(2, Hp2FrontEnd.CommandLine(Hp2FrontEnd.Launch.LoadGame, slot.N, ""), by);
                    break;
            }
        }

        // The pad's cursor one step in a direction (0 up, 1 right, 2 down, 3 left, UEInput's order). On the stage Left and
        // Right change the game; on the pages the cursor goes to the nearest item that way (the distance along the
        // direction plus twice the distance across it: the start screen's own rule).
        static void Step(int dir, string by)
        {
            if (_page == Page.Editor) { EditorStep(dir, by); return; }
            if (_page == Page.Main) { StepMain(dir, by); return; }
            if (_page == Page.Sheet) { StepSheet(dir, by); return; }
            if (_page == Page.Mods && ModsStep(dir, by)) return;
            if (_page == Page.Licences && dir is 0 or 2) { Scroll(dir == 0 ? -_scrollStep : _scrollStep, by); return; }
            var from = Items.Find(i => i.Id == _focus);
            if (from is null) return;
            (float dx, float dy) = dir switch { 0 => (0f, -1f), 1 => (1f, 0f), 2 => (0f, 1f), _ => (-1f, 0f) };
            Item best = null; float bestScore = float.MaxValue;
            foreach (var it in Items)
            {
                if (it == from || !it.Enabled || it.Id.StartsWith("game", StringComparison.Ordinal)) continue;   // the tabs: LB / RB
                if (dir is 1 or 3 && it.Id is "options" or "release") continue;               // the corners: Up and Down only
                float vx = it.X + it.W / 2 - (from.X + from.W / 2), vy = it.Y + it.H / 2 - (from.Y + from.H / 2);
                float along = vx * dx + vy * dy, across = MathF.Abs(vx * dy) + MathF.Abs(vy * dx);
                if (along <= 0.5f) continue;
                float score = along + 2 * across;
                if (score < bestScore) { bestScore = score; best = it; }
            }
            if (best is null) return;
            _focus = best.Id; _dirty = true;
            Say("focus by " + by, $"focus {best.Id}, by {by}");
        }

        // ── layout and drawing ────────────────────────────────────────────────────────────────────────────────────
        static void Compose()
        {
            _px.AsSpan().Fill(255);   // opaque: a layer may have been drawn here since (MobileShell.Motion.cs)
            if (_page == Page.Editor) { ComposeEditor(); PrintFrame(); return; }
            long started = Stopwatch.GetTimestamp();
            var at = Arrange();
            _k = at.K;
            var game = _games[_sel];
            var pal = Palettes[_sel];
            Items.Clear();
            if (_page is Page.Main or Page.Sheet) ComposeStage(at, pal);   // the sheet lies over the stage as it is
            else if (Hp2Page) ComposeHp2(at, pal);
            else
            {
                // a page over the stage's picture, dark, so the page reads
                Backdrop(at, pal, Shot(), game.Ready ? 0.45f : 0.35f, !game.Ready);
                if (_page is Page.About) ComposeAbout(PageAt(at));
                else if (_page is Page.Licences) ComposeLicences(PageAt(at));
                else if (_page is Page.List) ComposeList(at);
                else if (_page is Page.Mods) ComposeMods(PageAt(at));
                else if (_page is Page.ModsRemove) ComposeModsRemove(at);
                else if (_page is Page.ResetSettings) ComposeResetSettings(at);
                else if (_page is Page.Saves) ComposeSaves(PageAt(at));
                else if (_page is Page.SavesReplace) ComposeSavesReplace(at);
            }
            if (_page == Page.Main && !Items.Exists(i => i.Id == _focus && i.Enabled)) _focus = PrimaryItem()?.Id;

            if (_page == Page.Sheet) { DrawItems(at, pal); Items.Clear(); ComposeSheet(at); }
            _px.CopyTo(_bare, 0);     // the page without its items: what a pressed one shrinks over (MobileShell.Press.cs)
            DrawItems(at, pal);
            PressComposed(at, pal);
            Say("arrangement " + (at.Tablet ? "tablet" : "phone"), $"arrangement: {(at.Tablet ? "tablet" : "phone")} ({_w}x{_h} px, window {_pointsW}x{_pointsH} points)");
            PrintFrame();
            Console.WriteLine($"[Shell] composed in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} ms; cursor {(_ring ? _focus : "not shown")}");
        }

        static void DrawItems(Arrangement at, Palette pal)
        {
            foreach (var it in Items) DrawItem(at, pal, it);
        }

        static void DrawItem(Arrangement at, Palette pal, Item it)
        {
            if (it.Draw != null) { it.Draw(); return; }
            float k = at.K;
            bool focused = Focused(it);
            float rad = it.Kind == Kind.Small ? it.H / 2 : 12 * k;
            int labelPx = (int)MathF.Round((it.Kind == Kind.Small ? 15 : at.Tablet ? 21 : 19) * k);
            if (focused) Ring(it, rad);
            if (it.Kind == Kind.Primary) Round(it.X, it.Y, it.W, it.H, rad, pal.Accent, 1f);
            else
            {
                // a second button: the mockup's ghost button (a white 35 % outline) on the launcher's Surface2 (white 10 %)
                Round(it.X, it.Y, it.W, it.H, rad, White, 0.10f);
                Round(it.X, it.Y, it.W, it.H, rad, White, 0.35f, MathF.Max(1, k));
            }
            Rgb ink = it.Kind == Kind.Primary ? pal.OnAccent : pal.Text;
            float labelY = it.Y + (it.H - Glyph(false, ' ', labelPx).H) / 2;
            Text(it.Label, it.X + (it.W - Measure(it.Label, labelPx, false)) / 2, labelY, labelPx, false, ink, it.Enabled ? 1f : 0.4f);
        }

        static void PrintFrame() =>
            Console.WriteLine($"[Shell] frame: {_page}, stage game {_sel + 1} ({(_games[_sel].Ready ? "ready" : "missing")}), {_w}x{_h} px, safe insets {_safe.L},{_safe.T},{_safe.R},{_safe.B}, scale {_k.ToString("0.###", CultureInfo.InvariantCulture)}; items "
                + string.Join(" ", Items.Select(i => string.Create(CultureInfo.InvariantCulture, $"{i.Id}[{i.X:0},{i.Y:0},{i.W:0},{i.H:0}{(i.Enabled ? "" : ",off")}]"))));

        // ── the device ────────────────────────────────────────────────────────────────────────────────────────────
        static SDL_Window* _window;
        static SDL_GPUDevice* _dev;
        static SDL_GPUGraphicsPipeline* _pipe;
        static SDL_GPUSampler* _sampler;
        static SDL_GPUTexture* _frameTex, _target;
        static SDL_GPUBuffer* _quad;
        static SDL_GPUTransferBuffer* _up, _down;
        static bool _d3d12, _hidden;

        static SDL_GPUShader* Shader(string stage, string entry, SDL_GPUShaderFormat fmt, SDL_GPUShaderStage kind, uint samplers)
        {
            byte[] code = Shaders.Load("hud", stage, fmt), ep = System.Text.Encoding.UTF8.GetBytes(entry + "\0");
            fixed (byte* c = code) fixed (byte* e = ep)
            {
                // D3D12 takes the sampler count of the shared layout (SdlRenderer.SetSamplers)
                var ci = new SDL_GPUShaderCreateInfo
                {
                    code_size = (nuint)code.Length,
                    code = c,
                    entrypoint = e,
                    format = fmt,
                    stage = kind,
                    num_samplers = samplers > 0 && _d3d12 ? 4u : samplers,
                    num_uniform_buffers = 1
                };
                return SDL_CreateGPUShader(_dev, &ci);
            }
        }

        static bool Open(int w, int h)
        {
            if (!SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO | SDL_InitFlags.SDL_INIT_GAMEPAD)) return false;
            _dev = SDL_CreateGPUDevice(Shaders.Supported, false, (byte*)null);
            if (_dev == null) return false;
            string driver = SDL_GetGPUDeviceDriver(_dev);
            _d3d12 = driver == "direct3d12";
            var fmt = Shaders.Pick(SDL_GetGPUShaderFormats(_dev));
            if (fmt == 0) { Console.Error.WriteLine("[Shell] no shader blob for the device's formats"); return false; }
            Console.WriteLine($"[Shell] GPU: {driver}, shaders {Shaders.Name(fmt)}{Renderer.AdapterInfo(_dev)}");
            // The window as the game's (SdlRenderer.Create): hidden for a check, else resizable in the display's pixels, full
            // screen on a phone.
            var flags = _hidden ? SDL_WindowFlags.SDL_WINDOW_HIDDEN : SDL_WindowFlags.SDL_WINDOW_RESIZABLE | SDL_WindowFlags.SDL_WINDOW_HIGH_PIXEL_DENSITY;
            if (UEHandheld.Device) flags |= SDL_WindowFlags.SDL_WINDOW_FULLSCREEN;
            _window = SDL_CreateWindow("HPEngine", w, h, flags);
            if (_window == null) return false;
            if (!_hidden)
            {
                if (!SDL_ClaimWindowForGPUDevice(_dev, _window)) return false;
                SDL_SetGPUSwapchainParameters(_dev, _window, SDL_GPUSwapchainComposition.SDL_GPU_SWAPCHAINCOMPOSITION_SDR, SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_VSYNC);
            }
            var vs = Shader("vert", "vs_main", fmt, SDL_GPUShaderStage.SDL_GPU_SHADERSTAGE_VERTEX, 0);
            var fs = Shader("frag", "fs_main", fmt, SDL_GPUShaderStage.SDL_GPU_SHADERSTAGE_FRAGMENT, 1);
            if (vs == null || fs == null) return false;
            // The 2D pass's vertex (SdlHudPass.EnsureHud): pos, uv, colour; the CanvasTile branch, opaque.
            var attrs = stackalloc SDL_GPUVertexAttribute[3];
            attrs[0] = new SDL_GPUVertexAttribute { location = 0, format = SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT2, offset = 0 };
            attrs[1] = new SDL_GPUVertexAttribute { location = 1, format = SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT2, offset = 8 };
            attrs[2] = new SDL_GPUVertexAttribute { location = 2, format = SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT4, offset = 16 };
            var vbd = new SDL_GPUVertexBufferDescription { slot = 0, pitch = 32, input_rate = SDL_GPUVertexInputRate.SDL_GPU_VERTEXINPUTRATE_VERTEX };
            var ctd = new SDL_GPUColorTargetDescription { format = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM };
            var pci = new SDL_GPUGraphicsPipelineCreateInfo
            {
                vertex_shader = vs,
                fragment_shader = fs,
                vertex_input_state = new SDL_GPUVertexInputState { vertex_buffer_descriptions = &vbd, num_vertex_buffers = 1, vertex_attributes = attrs, num_vertex_attributes = 3 },
                primitive_type = SDL_GPUPrimitiveType.SDL_GPU_PRIMITIVETYPE_TRIANGLELIST,
                rasterizer_state = new SDL_GPURasterizerState { fill_mode = SDL_GPUFillMode.SDL_GPU_FILLMODE_FILL, cull_mode = SDL_GPUCullMode.SDL_GPU_CULLMODE_NONE },
                target_info = new SDL_GPUGraphicsPipelineTargetInfo { color_target_descriptions = &ctd, num_color_targets = 1 },
            };
            _pipe = SDL_CreateGPUGraphicsPipeline(_dev, &pci);
            _fadePipe = FadePipeline(pci, ctd.format);
            bool motion = OpenMotion(pci, ctd.format);
            SDL_ReleaseGPUShader(_dev, vs); SDL_ReleaseGPUShader(_dev, fs);
            var si = new SDL_GPUSamplerCreateInfo
            {
                min_filter = SDL_GPUFilter.SDL_GPU_FILTER_NEAREST,
                mag_filter = SDL_GPUFilter.SDL_GPU_FILTER_NEAREST,
                address_mode_u = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                address_mode_v = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                address_mode_w = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
            };
            _sampler = SDL_CreateGPUSampler(_dev, &si);
            // the whole target in fractions (the screen uniform 1 x 1), as the 2D pass's gamma quad
            float[] v = { 0, 0, 0, 0, 1, 1, 1, 1,  1, 0, 1, 0, 1, 1, 1, 1,  1, 1, 1, 1, 1, 1, 1, 1,
                          0, 0, 0, 0, 1, 1, 1, 1,  1, 1, 1, 1, 1, 1, 1, 1,  0, 1, 0, 1, 1, 1, 1, 1 };
            var bci = new SDL_GPUBufferCreateInfo { usage = SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_VERTEX, size = (uint)(v.Length * 4) };
            _quad = SDL_CreateGPUBuffer(_dev, &bci);
            var tci = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, size = bci.size };
            var tb = SDL_CreateGPUTransferBuffer(_dev, &tci);
            if (!motion || _pipe == null || _fadePipe == null || _sampler == null || _quad == null || tb == null) return false;
            new ReadOnlySpan<float>(v).CopyTo(new Span<float>((void*)SDL_MapGPUTransferBuffer(_dev, tb, false), v.Length));
            SDL_UnmapGPUTransferBuffer(_dev, tb);
            var cmd = SDL_AcquireGPUCommandBuffer(_dev);
            var cp = SDL_BeginGPUCopyPass(cmd);
            var src = new SDL_GPUTransferBufferLocation { transfer_buffer = tb };
            var dst = new SDL_GPUBufferRegion { buffer = _quad, size = bci.size };
            SDL_UploadToGPUBuffer(cp, &src, &dst, false);
            SDL_EndGPUCopyPass(cp);
            SDL_SubmitGPUCommandBuffer(cmd);
            SDL_ReleaseGPUTransferBuffer(_dev, tb);
            return true;
        }

        // The frame's textures and buffers at the window's pixel size.
        static bool Resize()
        {
            int pw, ph; SDL_GetWindowSizeInPixels(_window, &pw, &ph);
            int w = pw, h = ph;
            if (w <= 0 || h <= 0) return false;
            int qw, qh; SDL_GetWindowSize(_window, &qw, &qh);
            if (qw != _pointsW || qh != _pointsH) { _pointsW = qw; _pointsH = qh; _dirty = true; }
            if (w == _w && h == _h && _frameTex != null) return true;
            SDL_WaitForGPUIdle(_dev);
            if (_frameTex != null) { SDL_ReleaseGPUTexture(_dev, _frameTex); SDL_ReleaseGPUTexture(_dev, _fromTex); SDL_ReleaseGPUTexture(_dev, _target); SDL_ReleaseGPUTransferBuffer(_dev, _up); SDL_ReleaseGPUTransferBuffer(_dev, _down); }
            _fadeSince = double.NaN; _fadeNext = false;
            _w = w; _h = h; _px = new byte[w * h * 4]; _bare = new byte[w * h * 4];
            MotionResized();
            for (int i = 3; i < _px.Length; i += 4) _px[i] = 255;
            SDL_GPUTexture* Tex(SDL_GPUTextureUsageFlags usage)
            {
                var ci = new SDL_GPUTextureCreateInfo
                {
                    type = SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D,
                    format = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM,
                    usage = usage,
                    width = (uint)w,
                    height = (uint)h,
                    layer_count_or_depth = 1,
                    num_levels = 1
                };
                return SDL_CreateGPUTexture(_dev, &ci);
            }
            _frameTex = Tex(SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
            _fromTex = Tex(SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
            _target = Tex(SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET | SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
            var up = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, size = (uint)_px.Length };
            _up = SDL_CreateGPUTransferBuffer(_dev, &up);
            var down = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_DOWNLOAD, size = (uint)_px.Length };
            _down = SDL_CreateGPUTransferBuffer(_dev, &down);
            _dirty = true;
            return _frameTex != null && _fromTex != null && _target != null && _up != null && _down != null;
        }

        // The safe area's insets in pixels (SDL_GetWindowSafeArea is in window coordinates).
        static (int, int, int, int) SafeInsets()
        {
            int ww, wh; SDL_GetWindowSize(_window, &ww, &wh);
            SDL_Rect r;
            if (ww <= 0 || wh <= 0 || !SDL_GetWindowSafeArea(_window, &r)) return (0, 0, 0, 0);
            float sx = (float)_w / ww, sy = (float)_h / wh;
            return ((int)MathF.Round(r.x * sx), (int)MathF.Round(r.y * sy), (int)MathF.Round((ww - r.x - r.w) * sx), (int)MathF.Round((wh - r.y - r.h) * sy));
        }

        // The composed frame through the 2D shader into the target; shown in the window; `shot`: read back and written.
        static void Draw(bool upload, string shot)
        {
            var cmd = SDL_AcquireGPUCommandBuffer(_dev);
            if (cmd == null) return;
            if (upload)
            {
                FadeStart();
                new ReadOnlySpan<byte>(_px).CopyTo(new Span<byte>((void*)SDL_MapGPUTransferBuffer(_dev, _up, true), _px.Length));
                SDL_UnmapGPUTransferBuffer(_dev, _up);
                var cp = SDL_BeginGPUCopyPass(cmd);
                var info = new SDL_GPUTextureTransferInfo { transfer_buffer = _up, pixels_per_row = (uint)_w, rows_per_layer = (uint)_h };
                var reg = new SDL_GPUTextureRegion { texture = _frameTex, w = (uint)_w, h = (uint)_h, d = 1 };
                SDL_UploadToGPUTexture(cp, &info, &reg, true);
                SDL_EndGPUCopyPass(cp);
            }
            bool moving = Moving;
            Quads.Clear();
            if (moving) MotionQuads(); else PressQuads();
            if (Quads.Count > 0) UploadQuads(cmd);
            _drawn++;
            // a transition adds the two games' parts up from black
            var color = new SDL_GPUColorTargetInfo { texture = _target, load_op = moving ? SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR : SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE };
            var vu = stackalloc float[4]; vu[0] = 1; vu[1] = 1;
            SDL_PushGPUVertexUniformData(cmd, 0, (nint)vu, 16);
            var fu = stackalloc float[4];   // mode 0: CanvasTile, no alpha test
            SDL_PushGPUFragmentUniformData(cmd, 0, (nint)fu, 16);
            var pass = SDL_BeginGPURenderPass(cmd, &color, 1, null);
            var sb = stackalloc SDL_GPUTextureSamplerBinding[4];
            if (!moving)
            {
                var vb = new SDL_GPUBufferBinding { buffer = _quad };
                SDL_BindGPUVertexBuffers(pass, 0, &vb, 1);
                SDL_BindGPUGraphicsPipeline(pass, _pipe);
                for (int i = 0; i < 4; i++) sb[i] = new SDL_GPUTextureSamplerBinding { texture = Fading ? _fromTex : _frameTex, sampler = _sampler };
                SDL_BindGPUFragmentSamplers(pass, 0, sb, _d3d12 ? 4u : 1u);
                SDL_DrawGPUPrimitives(pass, 6, 1, 0, 0);
                if (Fading) FadeOver(pass, sb);
            }
            DrawQuads(pass, sb);
            SDL_EndGPURenderPass(pass);
            if (shot != null)
            {
                var cp = SDL_BeginGPUCopyPass(cmd);
                var reg = new SDL_GPUTextureRegion { texture = _target, w = (uint)_w, h = (uint)_h, d = 1 };
                var info = new SDL_GPUTextureTransferInfo { transfer_buffer = _down };
                SDL_DownloadFromGPUTexture(cp, &reg, &info);
                SDL_EndGPUCopyPass(cp);
            }
            _presented = false;
            if (!_hidden && !PhoneSurface.Gone(_window))
            {
                SDL_GPUTexture* sc; uint sw, sh;
                if (SDL_WaitAndAcquireGPUSwapchainTexture(cmd, _window, &sc, &sw, &sh) && sc != null)
                {
                    var blit = new SDL_GPUBlitInfo
                    {
                        source = new SDL_GPUBlitRegion { texture = _target, w = (uint)_w, h = (uint)_h },
                        destination = new SDL_GPUBlitRegion { texture = sc, w = sw, h = sh },
                        load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE,
                        filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR,
                    };
                    SDL_BlitGPUTexture(cmd, &blit);
                    _presented = true;
                }
            }
            if (shot == null && !(moving && Script.Count > 0)) { SDL_SubmitGPUCommandBuffer(cmd); return; }
            var fence = SDL_SubmitGPUCommandBufferAndAcquireFence(cmd);
            SDL_WaitForGPUFences(_dev, true, &fence, 1);
            SDL_ReleaseGPUFence(_dev, fence);
            if (shot == null) return;   // a check waits for each frame of a transition: the time it prints is the whole frame's
            var rgba = new byte[_px.Length];
            new ReadOnlySpan<byte>((void*)SDL_MapGPUTransferBuffer(_dev, _down, false), rgba.Length).CopyTo(rgba);
            SDL_UnmapGPUTransferBuffer(_dev, _down);
            Png.WriteOpaque(shot, _w, _h, rgba);
            Say("shot", $"shot {shot} ({_w}x{_h}, the device's frame)");
        }

        static void Close()
        {
            foreach (nint pad in Pads) SDL_CloseGamepad((SDL_Gamepad*)pad);
            Pads.Clear();
            if (_dev != null)
            {
                SDL_WaitForGPUIdle(_dev);
                if (_frameTex != null) { SDL_ReleaseGPUTexture(_dev, _frameTex); SDL_ReleaseGPUTexture(_dev, _fromTex); SDL_ReleaseGPUTexture(_dev, _target); SDL_ReleaseGPUTransferBuffer(_dev, _up); SDL_ReleaseGPUTransferBuffer(_dev, _down); }
                CloseMotion();
                if (_fadePipe != null) SDL_ReleaseGPUGraphicsPipeline(_dev, _fadePipe);
                if (_quad != null) SDL_ReleaseGPUBuffer(_dev, _quad);
                if (_sampler != null) SDL_ReleaseGPUSampler(_dev, _sampler);
                if (_pipe != null) SDL_ReleaseGPUGraphicsPipeline(_dev, _pipe);
                if (_window != null && !_hidden) SDL_ReleaseWindowFromGPUDevice(_dev, _window);
                SDL_DestroyGPUDevice(_dev);
            }
            if (_window != null) SDL_DestroyWindow(_window);
            _dev = null; _window = null; _frameTex = null;
            // the frame, the pictures and the glyph cells are the start screen's alone
            _px = null; _bare = null; _under = null; Pictures.Clear(); Loading.Clear(); Glyphs.Clear();
            SDL_PumpEvents();
        }

        // ── input ─────────────────────────────────────────────────────────────────────────────────────────────────
        static readonly List<nint> Pads = new();
        static uint _padButtons, _stick;            // PadMap's direction bits: the d-pad's, the left stick's
        static float _stickX, _stickY;
        static int _heldDir = -1; static float _repeatIn;

        static Item At(float x, float y) => Items.Find(i => i.Enabled && i.Has(x, y));

        static int HeldDir()
        {
            uint bits = _padButtons | _stick;
            return (bits & 1u << PadMap.Up) != 0 ? 0 : (bits & 1u << PadMap.Right) != 0 ? 1 : (bits & 1u << PadMap.Down) != 0 ? 2 : (bits & 1u << PadMap.Left) != 0 ? 3 : -1;
        }

        // A direction's press and its repeat while held, as the games' menus (UEInput.MenuNavRepeat).
        static void PadRepeat(float dt)
        {
            int dir = HeldDir();
            if (dir != _heldDir)
            {
                _heldDir = dir; _repeatIn = UEInput.NavRepeatDelay;
                if (dir >= 0) Step(dir, (_stick != 0 ? "stick" : "pad"));
                return;
            }
            if (dir < 0) return;
            _repeatIn -= dt;
            if (_repeatIn > 0f) return;
            _repeatIn += UEInput.NavRepeatInterval;
            Fired.Add("pad repeat");
            Step(dir, _stick != 0 ? "stick repeat" : "pad repeat");
        }

        // A / Return / Space.
        static void Press(string by)
        {
            if (_page == Page.Editor) EditorPress(by);
            else Activate(Items.Find(i => i.Id == _focus), by);
        }

        static void OnEvent(in SDL_Event e)
        {
            SlideshowEvent((SDL_EventType)e.type);
            NewGesture(e);
            if ((SDL_EventType)e.type == SDL_EventType.SDL_EVENT_FINGER_DOWN
                || (SDL_EventType)e.type == SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN && (uint)e.button.which != uint.MaxValue) Cursor(false);
            Hints(e);
            if (_page == Page.Editor && EditorPointer(e)) return;
            if (ScrollEvent(e)) return;
            if (PointerEvent(e)) { TickNow(); return; }
            switch ((SDL_EventType)e.type)
            {
                case SDL_EventType.SDL_EVENT_QUIT: case SDL_EventType.SDL_EVENT_WINDOW_CLOSE_REQUESTED: _quit = true; break;
                case SDL_EventType.SDL_EVENT_WINDOW_PIXEL_SIZE_CHANGED:
                case SDL_EventType.SDL_EVENT_WINDOW_RESIZED:
                case SDL_EventType.SDL_EVENT_WINDOW_SAFE_AREA_CHANGED:
                case SDL_EventType.SDL_EVENT_WINDOW_EXPOSED:
                    _dirty = true; break;
                // back from Files with a game copied in
                // ...or from the background with a new surface to draw on
                case SDL_EventType.SDL_EVENT_WINDOW_FOCUS_GAINED:
                case SDL_EventType.SDL_EVENT_DID_ENTER_FOREGROUND:
                case SDL_EventType.SDL_EVENT_WINDOW_RESTORED: Invalidate(); Rescan(); _dirty = true; break;
                case SDL_EventType.SDL_EVENT_GAMEPAD_ADDED:
                    if (SDL_OpenGamepad(e.gdevice.which) is var pad && pad != null) { Pads.Add((nint)pad); Console.WriteLine($"[Shell] gamepad: {SDL_GetGamepadName(pad)}"); }
                    break;
                case SDL_EventType.SDL_EVENT_GAMEPAD_BUTTON_DOWN:
                case SDL_EventType.SDL_EVENT_GAMEPAD_BUTTON_UP:
                    {
                        int b = e.gbutton.button; bool down = e.gbutton.down;
                        if (down) Cursor(true);
                        if (b is PadMap.Up or PadMap.Down or PadMap.Left or PadMap.Right) { _padButtons = down ? _padButtons | 1u << b : _padButtons & ~(1u << b); break; }
                        if (!down) break;
                        if (b is PadMap.LB or PadMap.RB) { Select(_sel + (b == PadMap.RB ? 1 : -1), "shoulder"); break; }
                        if (b == PadMap.Start) { StartButton("pad"); break; }
                        // A and B as the launcher's (PadMap.For; no popup here, and the HP2 tab's own keys are not the start screen's)
                        var action = PadMap.For(b, false, false);
                        if (action == PadAction.Activate) Press("pad");
                        else if (action == PadAction.Back) Back("pad");
                        break;
                    }
                case SDL_EventType.SDL_EVENT_GAMEPAD_AXIS_MOTION:
                    if (e.gaxis.axis == (byte)SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTX) _stickX = e.gaxis.value / 32767f;
                    else if (e.gaxis.axis == (byte)SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTY) _stickY = e.gaxis.value / 32767f;
                    else break;
                    _stick = PadMap.Stick(_stickX, _stickY);
                    if (_stick != 0) Cursor(true);
                    break;
                case SDL_EventType.SDL_EVENT_KEY_DOWN:
                    if (e.key.scancode is SDL_Scancode.SDL_SCANCODE_UP or SDL_Scancode.SDL_SCANCODE_RIGHT or SDL_Scancode.SDL_SCANCODE_DOWN
                        or SDL_Scancode.SDL_SCANCODE_LEFT or SDL_Scancode.SDL_SCANCODE_RETURN or SDL_Scancode.SDL_SCANCODE_KP_ENTER or SDL_Scancode.SDL_SCANCODE_SPACE) Cursor(true);
                    switch (e.key.scancode)
                    {
                        case SDL_Scancode.SDL_SCANCODE_UP: Step(0, "key"); break;
                        case SDL_Scancode.SDL_SCANCODE_RIGHT: Step(1, "key"); break;
                        case SDL_Scancode.SDL_SCANCODE_DOWN: Step(2, "key"); break;
                        case SDL_Scancode.SDL_SCANCODE_LEFT: Step(3, "key"); break;
                        case SDL_Scancode.SDL_SCANCODE_RETURN:
                        case SDL_Scancode.SDL_SCANCODE_KP_ENTER:
                        case SDL_Scancode.SDL_SCANCODE_SPACE:
                            if (!e.key.repeat) Press("key");
                            break;
                        case SDL_Scancode.SDL_SCANCODE_ESCAPE: case SDL_Scancode.SDL_SCANCODE_AC_BACK: Back("key"); break;
                    }
                    break;
            }
            TickNow();
        }

        // ── a check's events (--mobile-shell-event), pushed to SDL's queue so they take the events' own route ───────
        static readonly List<(int Frame, string Event)> Script = new();

        static void Push(SDL_EventType type, Action<nint> fill = null)
        {
            var e = new SDL_Event { type = (uint)type };
            fill?.Invoke((nint)(&e));
            SDL_PushEvent(&e);
        }

        static (float X, float Y) PointOf(string what)
        {
            if (Items.Find(i => i.Id == what) is { } it) return (it.X + it.W / 2, it.Y + it.H / 2);
            var p = what.Split(',');
            if (p.Length != 2) throw new ArgumentException($"--mobile-shell-event: no item \"{what}\" on the screen (items: {string.Join(", ", Items.Select(i => i.Id))})");
            return (float.Parse(p[0], CultureInfo.InvariantCulture), float.Parse(p[1], CultureInfo.InvariantCulture));
        }

        static void Finger(bool down, float x, float y) => Finger(down ? SDL_EventType.SDL_EVENT_FINGER_DOWN : SDL_EventType.SDL_EVENT_FINGER_UP, x, y);
        static void Finger(SDL_EventType type, float x, float y) => Push(type,
            p => { var e = (SDL_Event*)p; e->tfinger.fingerID = (SDL_FingerID)1; e->tfinger.x = x / _w; e->tfinger.y = y / _h; });

        static void PadEvent(string control, bool down)
        {
            int button = control switch { "A" => PadMap.A, "B" => PadMap.B, "Start" => PadMap.Start, "LB" => PadMap.LB, "RB" => PadMap.RB, "Up" => PadMap.Up, "Down" => PadMap.Down, "Left" => PadMap.Left, "Right" => PadMap.Right, _ => -1 };
            if (button >= 0)
            {
                Push(down ? SDL_EventType.SDL_EVENT_GAMEPAD_BUTTON_DOWN : SDL_EventType.SDL_EVENT_GAMEPAD_BUTTON_UP,
                    p => { var e = (SDL_Event*)p; e->gbutton.button = (byte)button; e->gbutton.down = down; });
                return;
            }
            var (axis, value) = control switch
            {
                "StickLeft" => (SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTX, -32767),
                "StickRight" => (SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTX, 32767),
                "StickUp" => (SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTY, -32767),
                "StickDown" => (SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTY, 32767),
                _ => throw new ArgumentException("--mobile-shell-event: unknown pad control " + control),
            };
            Push(SDL_EventType.SDL_EVENT_GAMEPAD_AXIS_MOTION, p => { var e = (SDL_Event*)p; e->gaxis.axis = (byte)axis; e->gaxis.value = (short)(down ? value : 0); });
        }

        // The events of this frame; a shot's path when one is due.
        static string RunScript(int frame)
        {
            string shot = null;
            for (int n = 0; n < Script.Count; n++)
            {
                var (at, ev) = Script[n];
                if (at != frame) continue;
                int eq = ev.IndexOf('=');
                string what = eq < 0 ? ev : ev[..eq], arg = eq < 0 ? "" : ev[(eq + 1)..];
                switch (what)
                {
                    case "shot": shot = arg; _shotAsIs = false; break;
                    case "snap": shot = arg; _shotAsIs = true; break;
                    case "quit": Push(SDL_EventType.SDL_EVENT_QUIT); break;
                    case "rescan": Rescan(); break;
                    case "pick": DesktopPick(arg); break;
                    case "wait-mod": while (_modJob is { Finished: false }) Thread.Sleep(10); PollMods(); break;
                    case "wait-update": while (CheckingForUpdates) { Thread.Sleep(10); PollUpdates(); } break;
                    case "wait-import": while (Copying) Thread.Sleep(10); PollImport(); break;
                    case "picture": { var p = arg.Split(',', 2); var im = Picture(p[0]); Png.WriteOpaque(p[1], im.W, im.H, im.Rgba); Say("picture", $"picture {p[0]} -> {p[1]}"); break; }
                    case "tap": { var (x, y) = PointOf(arg); Finger(true, x, y); Script.Add((frame + 1, $"finger-up={x.ToString(CultureInfo.InvariantCulture)},{y.ToString(CultureInfo.InvariantCulture)}")); break; }
                    case "swipe":
                        {
                            // across the middle of the screen, a fifth of its width
                            float x0 = _w * (arg == "left" ? 0.6f : 0.4f), x1 = _w * (arg == "left" ? 0.4f : 0.6f);
                            Finger(true, x0, _h / 2f); Script.Add((frame + 1, $"finger-up={x1.ToString(CultureInfo.InvariantCulture)},{(_h / 2f).ToString(CultureInfo.InvariantCulture)}"));
                            break;
                        }
                    case "finger-up": { var (x, y) = PointOf(arg); Finger(false, x, y); break; }
                    case "drag" when !arg.Contains('>'):
                        {
                            // <x0>,<y0>,<x1>,<y1>,<steps>: a finger down, that many even moves, one a frame, and lifted
                            var v = arg.Split(',').Select(a => float.Parse(a, CultureInfo.InvariantCulture)).ToArray();
                            Finger(true, v[0], v[1]);
                            for (int i = 1; i <= (int)v[4]; i++)
                                Script.Add((frame + i, string.Create(CultureInfo.InvariantCulture, $"finger-move={v[0] + (v[2] - v[0]) * i / v[4]},{v[1] + (v[3] - v[1]) * i / v[4]}")));
                            Script.Add((frame + (int)v[4] + 1, string.Create(CultureInfo.InvariantCulture, $"finger-up={v[2]},{v[3]}")));
                            break;
                        }
                    case "drag":
                        {
                            var p = arg.Split('>', 2);
                            var (x, y) = PointOf(p[0]); var (tx, ty) = PointOf(p[1]);
                            string to = tx.ToString(CultureInfo.InvariantCulture) + "," + ty.ToString(CultureInfo.InvariantCulture);
                            Finger(true, x, y); Script.Add((frame + 1, "finger-move=" + to)); Script.Add((frame + 2, "finger-up=" + to));
                            break;
                        }
                    case "finger-move": { var (x, y) = PointOf(arg); Finger(SDL_EventType.SDL_EVENT_FINGER_MOTION, x, y); break; }
                    case "click":
                    case "click-up":
                        {
                            var (x, y) = PointOf(arg);
                            int sw, sh; SDL_GetWindowSize(_window, &sw, &sh);
                            int ww = sw, wh = sh;
                            bool down = what == "click";
                            Push(down ? SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN : SDL_EventType.SDL_EVENT_MOUSE_BUTTON_UP,
                                p => { var e = (SDL_Event*)p; e->button.button = 1; e->button.down = down; e->button.x = x * ww / _w; e->button.y = y * wh / _h; });
                            if (down) Script.Add((frame + 1, $"click-up={x.ToString(CultureInfo.InvariantCulture)},{y.ToString(CultureInfo.InvariantCulture)}"));
                            break;
                        }
                    case "pad": { var p = arg.Split(','); PadEvent(p[0], true); Script.Add((frame + (p.Length > 1 ? int.Parse(p[1]) : 1), "pad-up=" + p[0])); break; }
                    case "pad-up": PadEvent(arg, false); break;
                    case "key":
                        {
                            var sc = arg switch
                            {
                                "Return" => SDL_Scancode.SDL_SCANCODE_RETURN,
                                "Escape" => SDL_Scancode.SDL_SCANCODE_ESCAPE,
                                "Left" => SDL_Scancode.SDL_SCANCODE_LEFT,
                                "Right" => SDL_Scancode.SDL_SCANCODE_RIGHT,
                                "Up" => SDL_Scancode.SDL_SCANCODE_UP,
                                "Down" => SDL_Scancode.SDL_SCANCODE_DOWN,
                                _ => throw new ArgumentException("--mobile-shell-event: unknown key " + arg),
                            };
                            Push(SDL_EventType.SDL_EVENT_KEY_DOWN, p => { var e = (SDL_Event*)p; e->key.scancode = sc; e->key.down = true; });
                            Push(SDL_EventType.SDL_EVENT_KEY_UP, p => { var e = (SDL_Event*)p; e->key.scancode = sc; });
                            break;
                        }
                    default: if (!FingerEvent(what, arg)) throw new ArgumentException("--mobile-shell-event: unknown event " + ev); break;
                }
            }
            return shot;
        }

        // ── the start screen: returns the chosen game's engine arguments (null: none, ExitCode says why) and, in `rest`,
        // the arguments that are not its own ───────────────────────────────────────────────────────────────────────
        public static string[] Choose(string documents, string[] args, string place, string language, out string[] rest)
        {
            var others = new List<string>();
            int w = 1280, h = 720;
            (int, int, int, int)? safe = null;
            var events = new List<(int Visit, int Frame, string Event)>();
            double seconds = double.PositiveInfinity;
            for (int i = 0; i < args.Length; i++)
                switch (args[i])
                {
                    case "--mobile-shell-event":
                        {
                            string ev = args[++i]; int c = ev.IndexOf(':'), v = ev.IndexOf('@');
                            events.Add((v >= 0 && v < c ? int.Parse(ev[..v]) : 1, int.Parse(ev[(v >= 0 && v < c ? v + 1 : 0)..c]), ev[(c + 1)..]));
                            break;
                        }
                    case "--mobile-shell-session": Session.Add((int.Parse(args[i + 1]), args[i + 2])); i += 2; break;
                    case "--mobile-shell-back": { string[] b = args[++i].Split(':'); _visit = int.Parse(b[0]); _back = int.Parse(b[1]); break; }
                    case "--mobile-shell-safe": { var s = args[++i].Split(',').Select(int.Parse).ToArray(); safe = (s[0], s[1], s[2], s[3]); break; }
                    case "--mobile-shell-lang": language = args[++i]; break;
                    case "--mobile-shell-print": PrintOnly = true; break;
                    case "--mobile-shell-for": seconds = double.Parse(args[++i], CultureInfo.InvariantCulture); break;
                    case "--mobile-shell-reduce-motion": CheckReduceMotion(); break;
                    case "--mobile-shell-place": place = args[++i]; break;
                    case "--mobile-shell-also": Also = Path.GetFullPath(args[++i]); break;
                    case "--mobile-shell-import":
                        {
                            // a stand-in for the system folder picker: the folder is this one, copied on a worker thread
                            string from = args[++i];
                            Import = (target, whyNot) =>
                            {
                                var job = new ImportJob();
                                if (from.Length == 0) job.Dismiss();
                                else new Thread(() => GameImport.Run(new DirectoryTree(from), target, whyNot, job)) { IsBackground = true }.Start();
                                return job;
                            };
                            break;
                        }
                    case "--mobile-shell-touch-layout": TouchEditor = true; TouchControls.Layout = LoadTouchLayout(Path.GetFullPath(args[++i])); break;
                    case "--size": { var p = args[i + 1].Split('x'); w = int.Parse(p[0]); h = int.Parse(p[1]); others.Add(args[i]); others.Add(args[++i]); break; }   // the game's too
                    default: others.Add(args[i]); break;
                }
            rest = others.ToArray();
            _hidden = args.Contains("--hidden-game");
            bool scripted = events.Count > 0;
            foreach (var ev in events) if (ev.Visit == _visit) Script.Add((ev.Frame, ev.Event));
            _documents = Path.GetFullPath(documents);
            _place = place ?? _documents;
            _systemLanguage = language is null ? Tr.SystemLanguage() : Tr.Primary(language);
            Tr.Lang = UiChoice() ?? _systemLanguage;   // the choice in Settings, else the system's
            // A run nobody sees takes no focus and keeps the screen saver, as the game's hidden runs (HPEngineProgram.Run).
            if (_hidden) { SDL_SetHint("SDL_VIDEO_ALLOW_SCREENSAVER", "1"); if (OperatingSystem.IsMacOS()) SDL_SetHint(SDL_HINT_MAC_BACKGROUND_APP, "1"); }
            Console.WriteLine($"[Shell] start: documents {_documents}, language {Tr.Lang}{(_hidden ? ", hidden" : "")}{(scripted ? $", {Script.Count} check events" : "")}{(_visit > 1 ? $", visit {_visit}" : "")}");
            try
            {
                GameImport.RemoveStale(_documents);
                if (!Open(w, h)) { Console.Error.WriteLine("[Crash] the start screen could not be opened (" + SDL_GetError() + ")"); ExitCode = 2; return null; }
                UpdatesOpen();
                Rescan(first: true);
                var clock = Stopwatch.StartNew();
                double last = 0, lastScan = 0;
                int lastEvent = Script.Count > 0 ? Script.Max(s => s.Frame) : 0;
                for (int frame = 0; _chosen is null && !_quit && !(clock.Elapsed.TotalSeconds > seconds); frame++)
                {
                    if (!Resize()) { SDL_Delay(50); SDL_PumpEvents(); continue; }
                    var insets = safe ?? SafeInsets();
                    if (insets != _safe) { _safe = insets; _dirty = true; }
                    // The controls' safe area, before any event or frame of the editor: the game's own source
                    // (TouchControls.ReadSafeArea), so the editor places Menu and Skip on the game's pixels
                    if (safe is null) TouchControls.ReadSafeArea(_window);
                    else TouchLayout.SafeInsets = ((float)insets.Item1 / _w, (float)insets.Item2 / _h, (float)insets.Item3 / _w, (float)insets.Item4 / _h);
                    _checkTime = scripted ? frame / 60.0 : double.NaN;
                    string shot = scripted ? RunScript(frame) : null;
                    SDL_Event e;
                    // nothing to draw and no direction held: wait for the next event instead of spinning
                    if (!scripted && !(_dirty && !Moving) && HeldDir() < 0 && !Fading && !Animating && !PrepareLayers()
                        && SDL_WaitEventTimeout(&e, Copying || _modJob != null ? 100 : 250)) OnEvent(e);
                    while (SDL_PollEvent(&e)) OnEvent(e);
                    // A check steps a sixtieth of a second per frame; a player's screen the time that passed.
                    double now = clock.Elapsed.TotalSeconds;
                    PadRepeat(scripted ? 1f / 60f : (float)(now - last));
                    TickNow();
                    last = now;
                    PollImport();
                    PollUpdates();
                    PollMods();
                    PollSaves();
                    if (!scripted && _page == Page.Main && !Copying && now - lastScan >= 1.0) { lastScan = now; Rescan(); }   // a game copied in while the screen is up
                    Slideshow(scripted ? frame / 60.0 : now);
                    if (_chosen is not null || _quit) break;
                    if (shot != null && !_shotAsIs) FinishMotion();
                    bool animated = StepMotion();
                    bool composed = _dirty && !Moving;   // in a transition only the GPU works; its end composes
                    if (composed) { _dirty = false; Compose(); }
                    if (composed || animated || shot != null || Fading) DrawTimed(composed, shot);
                    else if (scripted) PrepareLayers();
                    // the swapchain paces a seen window; a surface gone does not, and the slideshow's fade needs no more
                    if (!scripted && !composed && (Fading && !Moving || animated && !_presented)) SDL_Delay(8);
                    if (!_hidden && !_shown) { _shown = true; SDL_ShowWindow(_window); }
                    if (composed) StartAutomaticCheck();
                    if (scripted && frame > lastEvent + 2 && Script.TrueForAll(s => s.Frame <= frame))
                    {
                        Console.Error.WriteLine("[Shell] the check's events ended and no game was started");
                        ExitCode = 3; return null;
                    }
                }
                if (_chosen is null) Console.WriteLine("[Shell] closed, no game started");
                return _chosen;
            }
            finally
            {
                Console.WriteLine("[Shell] branches: " + string.Join("; ", Fired.OrderBy(s => s, StringComparer.Ordinal)));
                Console.WriteLine($"[Shell] frames uploaded: {_draws}");
                Console.WriteLine($"[Shell] frames drawn: {_drawn}, of them for a check's picture alone {_drawnForShot}");
                Close();
            }
        }
        static bool _shown;
    }
}
