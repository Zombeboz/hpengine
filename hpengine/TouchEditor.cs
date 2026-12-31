// NOT ORIGINAL (author 2026-12-29, DECISIONS "Phones: one editor of the on-screen controls, drawn by the app"): the editor
// of the touch layout (Input/TouchLayout.cs), a page of the phone's start screen (MobileShell.cs), one for iOS and Android.
// It replaces the iOS-only UIKit editor of PR #49. Built after mockup B of 2026-12-29 ("a card beside the control"):
// the controls in place over a picture of the game, one for each set of each game, dimmed (author 2026-12-30; it was a plain
// black screen, author 2026-12-29); a tap on one opens a card beside it (size, opacity, for the stick also where it
// appears); a drag moves it; a row at the bottom: On foot / On the broom (/ Duel / Lesson, HP2) or HP3's On foot
// / In flight, Settings (a sheet: camera speed, hand, stick, pointer, reset), Done. The controls are TouchControls' own overlay (CollectLayout: the discs,
// colours, opacity and symbols the game draws), only composed on the CPU as the rest of the start screen.
//
// Gamepad and keyboard: a direction moves the cursor over the controls and the row (to the nearest one that way); A opens
// the card or presses; in a card or the sheet Up/Down choose the row and Left/Right change it; the card's "Move" row lets
// the directions move the control until A or B; B / Escape goes back, at last out of the editor; LB/RB change the set.
// The cursor is drawn once a pad or a key was used.
//
// Frontend only: it reads and writes the touch layout and, for the Pointer row, [HPEngine] TouchPointer in the three games'
// settings files (the sheet's rows are one for all games), never Core.
using System.Globalization;
using HP1.UEScript;
using HPEngine.Input;
using HPEngine.Launcher;
using HPEngine.Packaging;
using SDL;

namespace HPEngine
{
    static unsafe partial class MobileShell
    {
        // A phone's entry point sets it (a desktop check: --mobile-shell-touch-layout <file>): the stage has the
        // "Touch controls" item. The layout itself is TouchControls.Layout, loaded and kept by the entry point.
        public static bool TouchEditor;

        // The layout kept in a file (Android: in the app's own files; iOS keeps its NSUserDefaults key, IosEntry).
        internal static TouchLayout LoadTouchLayout(string file) =>
            new(File.Exists(file) ? File.ReadAllText(file) : null, text =>
            {
                try { File.WriteAllText(file, text); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"[Editor] the layout is not saved: {e.Message}"); }
            });

        enum ControlSet { Foot, Broom, Duel, Flight, Lesson }
        static ControlSet _set;
        // The sets of the game on the stage. HP3 never flies a broom (WorldFrame.PlayerOnBroom is HP1 and HP2 only); it flies
        // Buckbeak and the dragon (UEHp3TouchState.Flying). The broom's and the flight's controls share their places with on foot.
        static ControlSet[] Sets() => _sel switch
        {
            0 => [ControlSet.Foot, ControlSet.Broom],
            1 => [ControlSet.Foot, ControlSet.Broom, ControlSet.Duel, ControlSet.Lesson],
            _ => [ControlSet.Foot, ControlSet.Flight],
        };
        static string SetId(ControlSet set) => set switch { ControlSet.Foot => "foot", ControlSet.Broom => "broom", ControlSet.Duel => "duel", ControlSet.Lesson => "lesson", _ => "flight" };
        static void StepSet(int by, string how) { var sets = Sets(); SetControls(sets[((Array.IndexOf(sets, _set) + by) % sets.Length + sets.Length) % sets.Length], how); }
        static TouchPart? _part;          // the control whose card is open (or that is being moved)
        static bool _sheet, _moving, _padMode;
        static string _cursor = "done";   // the pad's: a control or a row item; in a card or the sheet one of its rows
        // The finger (or the mouse) that is down: the item under it, where it went down, the control's centre then.
        static (string Item, float X, float Y, float CX, float CY, bool Dragged)? _press;
        static ulong _pressFinger;
        static byte[] _glyphs; static int _glyphsW, _glyphsH;
        static readonly List<(string Id, float X, float Y, float W, float H)> Rows = new();   // a card's or the sheet's rows, for the cursor's ring
        static (float X, float Y, float W) _slider;

        static readonly Rgb Warning = Rgb.Hex(0xE5484D);
        const float SizeStep = 0.05f, OpacityStep = 0.05f, CameraStep = 0.25f, MoveStep = 0.02f;

        static TouchLayout Controls => TouchControls.Layout;

        static (string Id, TouchPart Part)[] Shown() => _set == ControlSet.Lesson
            ? [("cross", TouchPart.Lesson), ("menu", TouchPart.Pause)]
            : _set == ControlSet.Duel
            ? [("move", TouchPart.Move), ("duel1", TouchPart.Attack), ("duel2", TouchPart.Second), ("duel3", TouchPart.Shield), ("menu", TouchPart.Pause), ("skip", TouchPart.Skip)]
            : [("move", TouchPart.Move), ("jump", TouchPart.Jump), ("cast", TouchPart.Cast), ("menu", TouchPart.Pause), ("skip", TouchPart.Skip)];

        static TouchPart? PartOf(string id) { foreach (var s in Shown()) if (s.Id == id) return s.Part; return null; }
        static string IdOf(TouchPart part) => Shown().First(s => s.Part == part).Id;

        static void EnterEditor(string by)
        {
            _page = Page.Editor; _set = ControlSet.Foot; _part = null; _sheet = _moving = false; _press = null; _cursor = "done";
            _padMode = by is "pad" or "key"; _dirty = true;
            Say("editor opened by " + by, $"editor: opened by {by}");
        }

        static void LeaveEditor(string by)
        {
            Controls.Save();
            _page = Page.Sheet; _focus = "touch"; _part = null; _press = null; LetGo(); _dirty = true;
            _glyphs = null;
            _under = null;
            foreach (var set in Sets()) Pictures.Remove(PictureOf(set));
            Say("editor done by " + by, $"editor: done, by {by}");
        }

        // Every change of the layout is kept at once (a phone may take the app down at any moment).
        static void Changed(string branch, string line) { Controls.Save(); _dirty = true; Say("editor " + branch, "editor: " + line); }

        static void SetControls(ControlSet set, string by)
        {
            if (Array.IndexOf(Sets(), set) < 0) return;
            _set = set; _part = null; _sheet = _moving = false; _dirty = true;
            _cursor = _cursor is "foot" or "broom" or "duel" or "flight" or "lesson" ? SetId(set) : "done";
            Say($"editor set {set}", $"editor: set {set}, by {by}");
        }

        static void CloseCard()
        {
            if (_part is { } p) _cursor = IdOf(p);
            else if (_sheet) _cursor = "settings";
            _part = null; _sheet = _moving = false; _dirty = true;
        }

        static void EditorActivate(string id, string by)
        {
            if (PartOf(id) is { } part)
            {
                _part = part; _sheet = _moving = false; _dirty = true;
                _cursor = _padMode ? "position" : id;
                Say("editor card by " + by, $"editor: card of {id}, by {by}");
                return;
            }
            switch (id)
            {
                case "foot": SetControls(ControlSet.Foot, by); break;
                case "broom": SetControls(ControlSet.Broom, by); break;
                case "duel": SetControls(ControlSet.Duel, by); break;
                case "lesson": SetControls(ControlSet.Lesson, by); break;
                case "flight": SetControls(ControlSet.Flight, by); break;
                case "settings":
                    _sheet = !_sheet; _part = null; _moving = false; _dirty = true; _cursor = _sheet && _padMode ? "camera" : "settings";
                    Say("editor settings by " + by, $"editor: settings {(_sheet ? "opened" : "closed")}, by {by}");
                    break;
                case "done": LeaveEditor(by); break;
                case "size_minus": Resize(-1); break;
                case "size_plus": Resize(1); break;
                case "opacity_minus": Fade(-1); break;
                case "opacity_plus": Fade(1); break;
                case "inplace": Stick(false); break;
                case "underfinger": Stick(true); break;
                case "right": Hand(false); break;
                case "left": Hand(true); break;
                case "direct": Pointer(false); break;
                case "trackpad": Pointer(true); break;
                case "reset":
                    Controls.Reset(Controls.LeftHanded);
                    Pointer(false);
                    Changed("reset", "reset to the defaults");
                    break;
                case "position":
                    if (_part is { } moving) { _moving = true; _cursor = "position"; _dirty = true; Say("editor move mode", $"editor: the directions move {IdOf(moving)}"); }
                    break;
            }
        }

        static float Steps(float value, int by, float step, float min, float max) => Math.Clamp(MathF.Round((value + by * step) / step) * step, min, max);

        static void Resize(int by)
        {
            if (_part is not { } p) return;
            Controls.SetScale(p, Steps(Controls.Scale(p), by, SizeStep, .65f, 1.6f));
            Changed("size", string.Create(CultureInfo.InvariantCulture, $"{IdOf(p)} size {Controls.Scale(p):0.00}"));
        }

        static void Fade(int by)
        {
            if (_part is not { } p) return;
            Controls.SetOpacity(p, Steps(Controls.OpacityOf(p), by, OpacityStep, .15f, 1f));
            Changed("opacity", string.Create(CultureInfo.InvariantCulture, $"{IdOf(p)} opacity {Controls.OpacityOf(p):0.00}"));
        }

        // The Pointer row is the settings key [HPEngine] TouchPointer (UEConfig.TouchPointerKey), not the layout: written to
        // all three games' settings (a game not imported yet reads it once it is), shown from the game on the stage.
        static bool Trackpad
        {
            get
            {
                try { return string.Equals(GameLanguage.LoadKey(PhoneFolders.DataDir(_documents, _games[_sel].N), UEConfig.HPEngineSection, UEConfig.TouchPointerKey), UEConfig.TouchPointerTrackpadValue, StringComparison.OrdinalIgnoreCase); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
            }
        }

        static void Pointer(bool trackpad)
        {
            for (int game = 1; game <= 3; game++)
            {
                try
                {
                    if (!GameLanguage.SaveKey(PhoneFolders.DataDir(_documents, game), UEConfig.HPEngineSection, UEConfig.TouchPointerKey, trackpad ? UEConfig.TouchPointerTrackpadValue : null))
                        Console.Error.WriteLine($"[Editor] game {game}: the pointer is not saved: its Default.ini is not writable");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"[Editor] game {game}: the pointer is not saved: {e.Message}"); }
            }
            _dirty = true;
            Say("editor pointer", $"editor: pointer {(trackpad ? "trackpad" : "under the finger")}");
        }

        static void Stick(bool floating) { Controls.Floating = floating; Changed("stick", $"stick {(floating ? "under the finger" : "in place")}"); }

        static void Hand(bool left)
        {
            if (Controls.LeftHanded != left) Controls.Mirror();
            Changed("hand", $"{(left ? "left" : "right")}-handed");
        }

        static void Camera(float value)
        {
            Controls.Sensitivity = MathF.Round(value * 20) / 20;
            Changed("camera", string.Create(CultureInfo.InvariantCulture, $"camera speed {Controls.Sensitivity:0.00}"));
        }

        // A control's centre stays inside the safe area (and, TouchLayout.Circle, the whole of it on the screen).
        static void MovePart(TouchPart part, float x, float y) =>
            Controls.Move(part, Math.Clamp(x, _safe.L, Math.Max(_safe.L, _w - _safe.R)), Math.Clamp(y, _safe.T, Math.Max(_safe.T, _h - _safe.B)), _w, _h);

        // ── the cursor (pad, keyboard) ────────────────────────────────────────────────────────────────────────────
        static string[] RowsNow() => _sheet ? ["camera", "hand", "stick", "pointer", "reset"]
            : _part is TouchPart.Move ? ["position", "size", "opacity", "stick"] : ["position", "size", "opacity"];

        // Returns false for the first press that only shows the cursor's place in an open card (opened by touch).
        static bool ShowCursor()
        {
            bool was = _padMode;
            _padMode = true; _dirty = true;
            if ((_part is not null || _sheet) && !RowsNow().Contains(_cursor)) { _cursor = RowsNow()[0]; return false; }
            return was || _part is null;
        }

        static void EditorStep(int dir, string by)
        {
            if (_press is not null || !ShowCursor()) return;
            if (_moving && _part is { } m)
            {
                var c = Controls.Circle(m, _w, _h);
                float d = MoveStep * _h;
                MovePart(m, c.X + (dir == 1 ? d : dir == 3 ? -d : 0), c.Y + (dir == 2 ? d : dir == 0 ? -d : 0));
                var n = Controls.Circle(m, _w, _h);
                Changed("moved by " + by.Split(' ')[0], string.Create(CultureInfo.InvariantCulture, $"{IdOf(m)} to {n.X:0},{n.Y:0}, by {by}"));
                return;
            }
            if (_part is not null || _sheet)
            {
                var rows = RowsNow();
                int i = Math.Max(0, Array.IndexOf(rows, _cursor));
                if (dir is 0 or 2) { _cursor = rows[Math.Clamp(i + (dir == 2 ? 1 : -1), 0, rows.Length - 1)]; Say("editor row by " + by.Split(' ')[0], $"editor: row {_cursor}, by {by}"); return; }
                int step = dir == 1 ? 1 : -1;
                switch (_cursor)
                {
                    case "size": Resize(step); break;
                    case "opacity": Fade(step); break;
                    case "camera": Camera(Controls.Sensitivity + step * CameraStep); break;
                    case "hand": Hand(step > 0); break;              // the segments: Right-handed | Left-handed, as drawn
                    case "stick": Stick(step > 0); break;            // In place | Under the finger
                    case "pointer": Pointer(step > 0); break;        // Under the finger | Trackpad
                }
                return;
            }
            var from = Items.Find(i => i.Id == _cursor);
            if (from is null) return;
            (float dx, float dy) = dir switch { 0 => (0f, -1f), 1 => (1f, 0f), 2 => (0f, 1f), _ => (-1f, 0f) };
            Item best = null; float bestScore = float.MaxValue;
            foreach (var it in Items)
            {
                if (it == from) continue;
                float vx = it.X + it.W / 2 - (from.X + from.W / 2), vy = it.Y + it.H / 2 - (from.Y + from.H / 2);
                float along = vx * dx + vy * dy, across = MathF.Abs(vx * dy) + MathF.Abs(vy * dx);
                if (along <= 0.5f) continue;
                float score = along + 2 * across;
                if (score < bestScore) { bestScore = score; best = it; }
            }
            if (best is null) return;
            _cursor = best.Id;
            Say("editor cursor by " + by.Split(' ')[0], $"editor: cursor {_cursor}, by {by}");
        }

        // A / Return.
        static void EditorPress(string by)
        {
            if (_press is not null || !ShowCursor()) return;
            if (_moving) { _moving = false; _cursor = "position"; return; }
            if (_sheet)
            {
                if (_cursor == "hand") Hand(!Controls.LeftHanded);
                else if (_cursor == "stick") Stick(!Controls.Floating);
                else if (_cursor == "pointer") Pointer(!Trackpad);
                else if (_cursor == "reset") EditorActivate("reset", by);
            }
            else if (_part is not null)
            {
                if (_cursor == "position") EditorActivate("position", by);
                else if (_cursor == "stick") Stick(!Controls.Floating);
            }
            else EditorActivate(_cursor, by);
        }

        static void EditorBack(string by)
        {
            _padMode |= by is "pad" or "key"; _dirty = true;
            Say("editor back by " + by, $"editor: back, by {by}");
            if (_press is not null) return;
            if (_moving) { _moving = false; _cursor = "position"; }
            else if (_part is not null || _sheet) CloseCard();
            else LeaveEditor(by);
        }

        // ── the finger and the mouse ──────────────────────────────────────────────────────────────────────────────
        static string EditorAt(float x, float y)
        {
            string control = null; float best = 1.25f;   // as TouchControls.Inside: a little larger than drawn
            for (int i = Items.Count - 1; i >= 0; i--)
            {
                var it = Items[i];
                if (it.R > 0)
                {
                    float d = MathF.Sqrt((x - it.X - it.R) * (x - it.X - it.R) + (y - it.Y - it.R) * (y - it.Y - it.R)) / it.R;
                    if (d <= best) { best = d; control = it.Id; }
                }
                else if (control is null && it.Has(x, y)) return it.Id;
            }
            return control;
        }

        static void PointerDown(float x, float y)
        {
            if (_padMode || _moving) { _padMode = false; _moving = false; _dirty = true; }
            string item = EditorAt(x, y);
            var c = item is not null && PartOf(item) is { } p ? Controls.Circle(p, _w, _h) : default;
            _press = (item, x, y, c.X, c.Y, false);
            if (item == "camera") SlideTo(x);
        }

        static void SlideTo(float x) => Camera(.25f + Math.Clamp((x - _slider.X) / _slider.W, 0f, 1f) * 2.75f);

        static void PointerMove(float x, float y)
        {
            if (_press is not { } press) return;
            if (press.Item == "camera") { SlideTo(x); return; }
            if (press.Item is null || PartOf(press.Item) is not { } p) return;
            float dx = x - press.X, dy = y - press.Y;
            if (!press.Dragged && dx * dx + dy * dy < 64 * _k * _k) return;   // 8 mockup pixels: a tap
            _press = press with { Dragged = true };
            _part = null; _sheet = false; _dirty = true;
            MovePart(p, press.CX + dx, press.CY + dy);
        }

        static void PointerUp(float x, float y, string by)
        {
            PointerMove(x, y);
            if (_press is not { } press) return;
            _press = null; _dirty = true;
            if (press.Dragged)
            {
                var c = Controls.Circle(PartOf(press.Item).Value, _w, _h);
                _cursor = press.Item;
                Changed("dragged by " + by, string.Create(CultureInfo.InvariantCulture, $"{press.Item} dragged to {c.X:0},{c.Y:0}, by {by}"));
                return;
            }
            if (press.Item == "camera") return;
            string item = EditorAt(x, y);
            if (item != press.Item) return;
            if (item is null) CloseCard();
            else EditorActivate(item, by);
        }

        // The editor's part of OnEvent: the finger and the mouse (the rest, pad and keys, takes the screen's own route).
        static bool EditorPointer(in SDL_Event e)
        {
            switch ((SDL_EventType)e.type)
            {
                case SDL_EventType.SDL_EVENT_FINGER_DOWN:
                    if (_press is null) { _pressFinger = (ulong)e.tfinger.fingerID; PointerDown(e.tfinger.x * _w, e.tfinger.y * _h); }
                    return true;
                case SDL_EventType.SDL_EVENT_FINGER_MOTION:
                    if (_pressFinger == (ulong)e.tfinger.fingerID) PointerMove(e.tfinger.x * _w, e.tfinger.y * _h);
                    return true;
                case SDL_EventType.SDL_EVENT_FINGER_UP:
                    if (_pressFinger == (ulong)e.tfinger.fingerID) PointerUp(e.tfinger.x * _w, e.tfinger.y * _h, "touch");
                    return true;
                case SDL_EventType.SDL_EVENT_FINGER_CANCELED:
                    if (_press is { } gone && _pressFinger == (ulong)e.tfinger.fingerID) { if (gone.Dragged) Controls.Save(); _press = null; _dirty = true; }
                    return true;
                case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN:
                case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_UP:
                case SDL_EventType.SDL_EVENT_MOUSE_MOTION:
                    {
                        bool motion = e.type == (uint)SDL_EventType.SDL_EVENT_MOUSE_MOTION;
                        if ((motion ? (uint)e.motion.which : (uint)e.button.which) == uint.MaxValue || (!motion && e.button.button != 1)) return true;   // SDL_TOUCH_MOUSEID
                        int ww, wh; SDL3.SDL_GetWindowSize(_window, &ww, &wh);
                        float x = (motion ? e.motion.x : e.button.x) * _w / Math.Max(1, ww), y = (motion ? e.motion.y : e.button.y) * _h / Math.Max(1, wh);
                        if (motion) { if (_pressFinger == ulong.MaxValue) PointerMove(x, y); }
                        else if (e.button.down) { if (_press is null) { _pressFinger = ulong.MaxValue; PointerDown(x, y); } }
                        else if (_pressFinger == ulong.MaxValue) PointerUp(x, y, "mouse");
                        return true;
                    }
                default: return false;
            }
        }

        // ── drawing ───────────────────────────────────────────────────────────────────────────────────────────────
        static int Px(float mockup) => (int)MathF.Round(mockup * _k);
        static int LineHeight(int px, bool serif = false) => Glyph(serif, ' ', px).H;
        static int Fit(string s, int px, bool serif, float width) => Measure(s, px, serif) <= width ? px : (int)(px * width / Measure(s, px, serif));

        static void Centered(string s, float x, float y, float w, float h, int px, Rgb c, float a = 1f)
        {
            px = Fit(s, px, false, w);
            Text(s, x + (w - Measure(s, px, false)) / 2, y + (h - LineHeight(px)) / 2, px, false, c, a);
        }

        static void Item_(string id, float x, float y, float w, float h, float r = 0) => Items.Add(new Item { Id = id, Label = id, X = x, Y = y, W = w, H = h, R = r, Kind = Kind.Small });

        static void Ring(float x, float y, float w, float h, float r)
        {
            Round(x - 6 * _k, y - 6 * _k, w + 12 * _k, h + 12 * _k, r + 6 * _k, White, 0.25f, 3 * _k);
            Round(x - 3 * _k, y - 3 * _k, w + 6 * _k, h + 6 * _k, r + 3 * _k, White, 1f, 3 * _k);
        }

        static void CircleRing((float X, float Y, float R) c, float outside, float width, Rgb color, float a) =>
            Round(c.X - c.R - outside, c.Y - c.R - outside, 2 * (c.R + outside), 2 * (c.R + outside), c.R + outside, color, a, width);

        // Segments in one pill; the chosen one lighter, its text and a bar along its foot in the game's accent.
        static void Segments(float x, float y, float w, float h, float r, Palette pal, (string Id, string Label, float W)[] parts, string chosen, float fill)
        {
            Round(x, y, w, h, r, pal.Mid, fill);
            float at = x, bar = 3 * _k;
            foreach (var (id, label, sw) in parts)
            {
                bool on = id == chosen;
                for (int j = (int)y; j < (int)MathF.Ceiling(y + h); j++)
                    for (int i = (int)MathF.Round(at); i < (int)MathF.Round(at + sw); i++)
                    {
                        float cov = Cover(i + 0.5f, j + 0.5f, x, y, w, h, r);
                        if (on) Blend(i, j, White, cov * 0.30f);
                        if (on) Blend(i, j, pal.Accent, Math.Clamp(cov - Cover(i + 0.5f, j + 0.5f, x, y - bar, w, h, r), 0f, 1f));
                        if (at > x && i == (int)MathF.Round(at)) Blend(i, j, White, cov * 0.35f);
                    }
                Centered(label, at + 6 * _k, y, sw - 12 * _k, h, Px(14), on ? pal.Title : pal.Text);
                Item_(id, at, y, sw, h);
                at += sw;
            }
            Round(x, y, w, h, r, White, 0.35f, MathF.Max(1, _k));
        }

        static void Panel(float x, float y, float w, float h, Palette pal)
        {
            Round(x, y, w, h, 14 * _k, pal.Mid, 0.95f);
            Round(x, y, w, h, 14 * _k, White, 0.22f, MathF.Max(1, _k));
            Item_("panel", x, y, w, h);
        }

        static void StepButton(string id, float x, float y, float s, bool plus)
        {
            Round(x, y, s, s, 11 * _k, White, 0.10f);
            Round(x, y, s, s, 11 * _k, White, 0.35f, MathF.Max(1, _k));
            float arm = 14 * _k, t = 2 * _k;
            Round(x + (s - arm) / 2, y + (s - t) / 2, arm, t, 0, White, 1f);
            if (plus) Round(x + (s - t) / 2, y + (s - arm) / 2, t, arm, 0, White, 1f);
            Item_(id, x, y, s, s);
        }

        static string Title(TouchPart part) => part switch
        {
            TouchPart.Move => Tr.T("Movement"),
            TouchPart.Jump => Tr.T(_set == ControlSet.Broom ? "Boost" : _set == ControlSet.Flight ? "Flap" : "Jump"),
            TouchPart.Cast => Tr.T(_set == ControlSet.Broom ? "Brake" : "Cast"),
            TouchPart.Pause => Tr.T("Menu"),
            TouchPart.Skip => Tr.T("Skip"),
            TouchPart.Lesson => Tr.T("Lesson"),
            // the spells' names as the game has them
            TouchPart.Attack => "Rictusempra",
            TouchPart.Second => "Mimblewimble",
            _ => "Expelliarmus",
        };

        // The card's place: above the control, else beside or below it, inside the safe area, over as little of it, of
        // the other controls and of the bottom row as can be; further off when every place beside it covers something.
        static (float X, float Y) CardPlace(TouchPart part, float cw, float ch, (float X, float Y, float W, float H) row)
        {
            var c = Controls.Circle(part, _w, _h);
            float gap = 14 * _k, m = 10 * _k;
            float left = _safe.L + m, right = MathF.Max(left, _w - _safe.R - m - cw), top = _safe.T + m, bottom = MathF.Max(top, _h - _safe.B - m - ch);
            (float X, float Y)[] tried = [(c.X - cw / 2, c.Y - c.R - gap - ch), (c.X + c.R + gap, c.Y - ch / 2), (c.X - c.R - gap - cw, c.Y - ch / 2), (c.X - cw / 2, c.Y + c.R + gap),
                (c.X + c.R + gap, c.Y - c.R - gap - ch), (c.X - c.R - gap - cw, c.Y - c.R - gap - ch)];   // beside and above: over neither neighbour
            var obstacles = new List<(float X, float Y, float W, float H, float Weight)> { (c.X - c.R, c.Y - c.R, 2 * c.R, 2 * c.R, 1000), (row.X, row.Y, row.W, row.H, 10) };   // Done stays in sight
            foreach (var (_, other) in Shown())
                if (other != part) { var o = Controls.Circle(other, _w, _h); obstacles.Add((o.X - o.R, o.Y - o.R, 2 * o.R, 2 * o.R, 1)); }
            (float X, float Y) best = default; float least = float.MaxValue, near = float.MaxValue;
            void Try(float tx, float ty, bool nearest)
            {
                float x = Math.Clamp(tx, left, right), y = Math.Clamp(ty, top, bottom);
                float covered = 0, away = (x + cw / 2 - c.X) * (x + cw / 2 - c.X) + (y + ch / 2 - c.Y) * (y + ch / 2 - c.Y);
                foreach (var b in obstacles)
                    covered += b.Weight * MathF.Max(0, MathF.Min(x + cw, b.X + b.W) - MathF.Max(x, b.X)) * MathF.Max(0, MathF.Min(y + ch, b.Y + b.H) - MathF.Max(y, b.Y));
                if (covered < least || nearest && covered == least && away < near) { least = covered; near = away; best = (x, y); }
            }
            foreach (var t in tried) Try(t.X, t.Y, false);
            if (least > 0)
            {
                // No place beside the control is clear (the others moved close to it): against another control or an edge,
                // the nearest such place to the control of those that cover least.
                List<float> xs = [c.X - cw / 2, left, right], ys = [c.Y - ch / 2, top, bottom];
                foreach (var b in obstacles) { xs.Add(b.X - gap - cw); xs.Add(b.X + b.W + gap); ys.Add(b.Y - gap - ch); ys.Add(b.Y + b.H + gap); }
                foreach (float x in xs) foreach (float y in ys) Try(x, y, true);
                Fired.Add("editor card away");
            }
            return best;
        }

        static void Card(TouchPart part, Palette pal, (float, float, float, float) row)
        {
            string title = Title(part), under = _set == ControlSet.Broom && part is TouchPart.Jump or TouchPart.Cast || _set == ControlSet.Flight && part == TouchPart.Jump ? Tr.F("On foot: %@", Tr.T(part == TouchPart.Jump ? "Jump" : "Cast")) : null;
            float pad = 16 * _k, rowH = 40 * _k, gap = 10 * _k, stepper = 162 * _k;
            float labelW = new[] { "Size", "Opacity", "Position" }.Max(l => Measure(Tr.T(l), Px(14), false));
            float cw = MathF.Max(268 * _k, labelW + 12 * _k + stepper + 2 * pad);
            string[] stick = [Tr.T("In place"), Tr.T("Under the finger")];
            if (part == TouchPart.Move) cw = MathF.Max(cw, 2 * stick.Max(l => Measure(l, Px(14), false) + 24 * _k) + 2 * pad);
            bool position = _padMode;
            float ch = pad + LineHeight(Px(22), true) + (under is null ? 0 : LineHeight(Px(12))) + gap
                + (position ? rowH + gap : 0) + 2 * rowH + gap + (part == TouchPart.Move ? 2 * gap + rowH : 0) + pad;
            var (x, y) = CardPlace(part, cw, ch, row);
            Panel(x, y, cw, ch, pal);
            float inner = x + pad, iw = cw - 2 * pad, at = y + pad;
            Text(title, inner, at, Fit(title, Px(22), true, iw), true, pal.Title); at += LineHeight(Px(22), true);
            if (under is not null) { Text(under, inner, at, Px(12), false, pal.Dim); at += LineHeight(Px(12)); }
            at += gap;
            void Label(string l) => Text(Tr.T(l), inner, at + (rowH - LineHeight(Px(14))) / 2, Px(14), false, pal.Text);
            void Row(string id) => Rows.Add((id, inner, at, iw, rowH));
            void Cursor(string id) { if (_padMode && _cursor == id) Ring(inner - 8 * _k, at, iw + 16 * _k, rowH, 11 * _k); }
            if (position)
            {
                Row("position"); Cursor("position"); Label("Position");
                float bw = stepper;
                Round(inner + iw - bw, at, bw, rowH, 11 * _k, White, 0.10f);
                Round(inner + iw - bw, at, bw, rowH, 11 * _k, White, 0.35f, MathF.Max(1, _k));
                Centered(Tr.T("Move"), inner + iw - bw, at, bw, rowH, Px(14), pal.Text);
                Item_("position", inner + iw - bw, at, bw, rowH);
                at += rowH + gap;
            }
            void Stepper(string id, string label, float value)
            {
                Row(id); Cursor(id); Label(label);
                StepButton(id + "_minus", inner + iw - stepper, at, rowH, false);
                Centered(string.Create(CultureInfo.InvariantCulture, $"{value * 100:0} %"), inner + iw - stepper + rowH, at, stepper - 2 * rowH, rowH, Px(14), pal.Text);
                StepButton(id + "_plus", inner + iw - rowH, at, rowH, true);
                at += rowH;
            }
            Stepper("size", "Size", Controls.Scale(part)); at += gap;
            Stepper("opacity", "Opacity", Controls.OpacityOf(part));
            if (part == TouchPart.Move)
            {
                at += 2 * gap;
                Row("stick"); Cursor("stick");
                Segments(inner, at, iw, rowH, 11 * _k, pal, [("inplace", stick[0], iw / 2), ("underfinger", stick[1], iw / 2)], Controls.Floating ? "underfinger" : "inplace", 1f);
            }
        }

        static void Sheet(Palette pal)
        {
            float pad = 16 * _k, rowH = 38 * _k, gap = 8 * _k;
            string[] labels = [Tr.T("Camera speed"), Tr.T("Hand"), Tr.T("Stick"), Tr.T("Pointer")];
            string[] hand = [Tr.T("Right-handed"), Tr.T("Left-handed")], stick = [Tr.T("In place"), Tr.T("Under the finger")];
            string[] pointer = [Tr.T("Under the finger"), Tr.T("Trackpad")];
            float labelW = MathF.Max(120 * _k, labels.Max(l => Measure(l, Px(14), false)) + 16 * _k);
            float segW = 2 * hand.Concat(stick).Concat(pointer).Max(l => Measure(l, Px(14), false) + 24 * _k);
            float cw = MathF.Min(_w - _safe.L - _safe.R - 16 * _k, MathF.Max(440 * _k, labelW + segW + 2 * pad));
            float ch = pad + LineHeight(Px(22), true) + gap + 4 * (rowH + gap) + rowH + pad;
            float x = (_safe.L + _w - _safe.R - cw) / 2, y = _safe.T + 12 * _k;
            Panel(x, y, cw, ch, pal);
            float inner = x + pad, iw = cw - 2 * pad, at = y + pad, cx = inner + labelW, ww = iw - labelW;
            string head = Tr.T("Touch controls");
            Text(head, inner, at, Fit(head, Px(22), true, iw), true, pal.Title); at += LineHeight(Px(22), true) + gap;
            void Row(string id, string label)
            {
                Rows.Add((id, inner, at, iw, rowH));
                if (_padMode && _cursor == id) Ring(inner - 8 * _k, at, iw + 16 * _k, rowH, 11 * _k);
                if (label is not null) Text(label, inner, at + (rowH - LineHeight(Px(14))) / 2, Px(14), false, pal.Text);
            }
            Row("camera", labels[0]);
            float sw = ww - 52 * _k, ty = at + rowH / 2, share = (Controls.Sensitivity - .25f) / 2.75f;
            _slider = (cx, ty, sw);
            Round(cx, ty - 2 * _k, sw, 4 * _k, 2 * _k, White, 0.25f);
            Round(cx, ty - 2 * _k, sw * share, 4 * _k, 2 * _k, pal.Accent, 1f);
            Round(cx + sw * share - 11 * _k, ty - 11 * _k, 22 * _k, 22 * _k, 11 * _k, White, 1f);
            Item_("camera", cx - 14 * _k, at, sw + 28 * _k, rowH);
            Centered(Controls.Sensitivity.ToString("0.0#", CultureInfo.InvariantCulture), cx + sw + 8 * _k, at, 44 * _k, rowH, Px(14), pal.Text);
            at += rowH + gap;
            Row("hand", labels[1]);
            Segments(cx, at, ww, rowH, 11 * _k, pal, [("right", hand[0], ww / 2), ("left", hand[1], ww / 2)], Controls.LeftHanded ? "left" : "right", 1f);
            at += rowH + gap;
            Row("stick", labels[2]);
            Segments(cx, at, ww, rowH, 11 * _k, pal, [("inplace", stick[0], ww / 2), ("underfinger", stick[1], ww / 2)], Controls.Floating ? "underfinger" : "inplace", 1f);
            at += rowH + gap;
            Row("pointer", labels[3]);
            Segments(cx, at, ww, rowH, 11 * _k, pal, [("direct", pointer[0], ww / 2), ("trackpad", pointer[1], ww / 2)], Trackpad ? "trackpad" : "direct", 1f);
            at += rowH + gap;
            string reset = Tr.T("Reset");
            float bw = MathF.Max(110 * _k, Measure(reset, Px(14), false) + 32 * _k), bx = inner + iw - bw;
            Rows.Add(("reset", bx, at, bw, rowH));
            if (_padMode && _cursor == "reset") Ring(bx, at, bw, rowH, 11 * _k);
            Round(bx, at, bw, rowH, 11 * _k, pal.Mid, 1f);
            Round(bx, at, bw, rowH, 11 * _k, White, 0.10f);
            Round(bx, at, bw, rowH, 11 * _k, White, 0.35f, MathF.Max(1, _k));
            Centered(reset, bx, at, bw, rowH, Px(14), pal.Text);
            Item_("reset", bx, at, bw, rowH);
        }

        // The bottom row's widths (in pixels) at scale s of the mockup's sizes, and its whole width.
        static ((string Id, string Label, float W)[] Sets, float Settings, float Done, float Total) RowWidths(float s)
        {
            float W(string l) => Measure(l, (int)MathF.Round(14 * _k * s), false) + 40 * _k * s;
            var sets = Sets().Select(t => (SetId(t), Tr.T(t switch
            {
                ControlSet.Foot => "On foot",
                ControlSet.Broom => "On the broom",
                ControlSet.Duel => "Duel",
                ControlSet.Lesson => "Lesson",
                _ => "In flight",
            }), 0f)).ToArray();
            var measured = sets.Select(t => (t.Item1, t.Item2, W(t.Item2))).ToArray();
            float settings = W(Tr.T("Settings")), done = W(Tr.T("Done"));
            float setsW = measured.Sum(t => t.Item3);
            return (measured, settings, done, (setsW > 0 ? setsW + 12 * _k * s : 0) + settings + 12 * _k * s + done);
        }

        // The row: bottom centre of the safe area, between the default stick and Cast when it can be.
        static (float X, float Y, float W, float H) BottomRow(Palette pal, bool draw)
        {
            var defaults = new TouchLayout();
            var stick = defaults.Circle(TouchPart.Move, _w, _h); var cast = defaults.Circle(TouchPart.Cast, _w, _h);
            float cx = (_safe.L + _w - _safe.R) / 2f;
            float room = 2 * MathF.Min(cx - (stick.X + stick.R), cast.X - cast.R - cx) - 12 * _k;
            float s = Math.Clamp(room / RowWidths(1).Total, 0.72f, 1f);
            var row = RowWidths(s);
            float h = 38 * _k, x = cx - row.Total / 2, y = _h - _safe.B - 13 * _k - h, gap = 12 * _k * s;
            var whole = (x, y, row.Total, h);
            if (!draw) return whole;
            float setsW = row.Sets.Sum(t => t.W), afterSets = setsW > 0 ? setsW + gap : 0;
            if (_padMode && _part is null && !_sheet)
            {
                float at = x;
                foreach (var t in row.Sets) { if (_cursor == t.Id) Ring(at, y, t.W, h, h / 2); at += t.W; }
                if (_cursor == "settings") Ring(x + afterSets, y, row.Settings, h, h / 2);
                if (_cursor == "done") Ring(x + row.Total - row.Done, y, row.Done, h, h / 2);
            }
            if (setsW > 0) Segments(x, y, setsW, h, h / 2, pal, row.Sets, SetId(_set), 0.92f);
            float sx = x + afterSets, dx = x + row.Total - row.Done;
            Round(sx, y, row.Settings, h, h / 2, pal.Mid, 0.92f);
            Round(sx, y, row.Settings, h, h / 2, _sheet ? pal.Accent : White, _sheet ? 1f : 0.35f, MathF.Max(1, _k));
            Centered(Tr.T("Settings"), sx, y, row.Settings, h, (int)MathF.Round(14 * _k * s), pal.Text);
            Item_("settings", sx, y, row.Settings, h);
            Round(dx, y, row.Done, h, h / 2, pal.Accent, 1f);
            Centered(Tr.T("Done"), dx, y, row.Done, h, (int)MathF.Round(14 * _k * s), pal.OnAccent);
            Item_("done", dx, y, row.Done, h);
            return whole;
        }

        // A symbol of TouchControls.GlyphPixels over a disc's square, filtered as the GPU's linear sampler does.
        static void Symbol(TouchControls.OverlayDisc d)
        {
            _glyphs ??= TouchControls.GlyphPixels(out _glyphsW, out _glyphsH);
            int cell = _glyphsH;
            float x0 = d.X - d.R, y0 = d.Y - d.R, scale = cell / (2 * d.R);
            for (int j = (int)MathF.Floor(y0); j < (int)MathF.Ceiling(d.Y + d.R); j++)
                for (int i = (int)MathF.Floor(x0); i < (int)MathF.Ceiling(d.X + d.R); i++)
                {
                    float u = Math.Clamp((i + 0.5f - x0) * scale - 0.5f, 0, cell - 1), v = Math.Clamp((j + 0.5f - y0) * scale - 0.5f, 0, cell - 1);
                    int u0 = (int)u, v0 = (int)v, u1 = Math.Min(u0 + 1, cell - 1), v1 = Math.Min(v0 + 1, cell - 1), left = (int)d.Glyph * cell;
                    float fu = u - u0, fv = v - v0;
                    float At(int c) => (_glyphs[(v0 * _glyphsW + left + u0) * 4 + c] * (1 - fu) + _glyphs[(v0 * _glyphsW + left + u1) * 4 + c] * fu) * (1 - fv)
                        + (_glyphs[(v1 * _glyphsW + left + u0) * 4 + c] * (1 - fu) + _glyphs[(v1 * _glyphsW + left + u1) * 4 + c] * fu) * fv;
                    float a = At(3) / 255f;
                    if (a <= 0) continue;
                    float white = At(0) / 255f;   // the symbol is white with a dark rim: one channel says all three
                    Blend(i, j, new Rgb(white, white, white), a * d.GlyphAlpha);
                }
        }

        static readonly List<TouchControls.OverlayDisc> EdDiscs = new();

        // NOT ORIGINAL (author 2026-12-30): the picture behind the controls is an illustration of the set, not a preview: a
        // 16:9 frame of the game (launcher/shots/editor, RECIPES.md) cut to the screen's shape around its centre.
        const float PictureBrightness = 0.45f;   // as the start screen's pages
        static byte[] _under; static (int Game, ControlSet Set, int W, int H) _underFor;   // the picture as drawn: scaled, dimmed
        static string PictureOf(ControlSet set) => $"editor.hp{_sel + 1}_{SetId(set)}";

        // Scaled once for a set and a screen size; a frame only copies it (a drag composes one at every move).
        static void EditorBackground()
        {
            var key = (_sel, _set, _w, _h);   // no allocation here: the name is built only when the picture changes
            if (_under == null || _underFor != key)
            {
                var im = Picture(PictureOf(_set));
                if (_under?.Length != _px.Length) _under = new byte[_px.Length];
                _underFor = key;
                float scale = MathF.Max((float)_w / im.W, (float)_h / im.H), ox = (_w - im.W * scale) / 2, oy = (_h - im.H * scale) / 2;
                byte[] to = _under;
                Parallel.For(0, _h, j =>
                {
                    float sy = Math.Clamp((j + 0.5f - oy) / scale - 0.5f, 0, im.H - 1);
                    int y0 = (int)sy, r0 = y0 * im.W, r1 = Math.Min(y0 + 1, im.H - 1) * im.W;
                    for (int i = 0, o = j * _w * 4; i < _w; i++, o += 4)
                    {
                        float sx = Math.Clamp((i + 0.5f - ox) / scale - 0.5f, 0, im.W - 1);
                        int x0 = (int)sx, x1 = Math.Min(x0 + 1, im.W - 1);
                        float fx = sx - x0, fy = sy - y0;
                        for (int c = 0; c < 3; c++)
                        {
                            float u = im.Rgba[(r0 + x0) * 4 + c] + (im.Rgba[(r0 + x1) * 4 + c] - im.Rgba[(r0 + x0) * 4 + c]) * fx;
                            float v = im.Rgba[(r1 + x0) * 4 + c] + (im.Rgba[(r1 + x1) * 4 + c] - im.Rgba[(r1 + x0) * 4 + c]) * fx;
                            to[o + c] = (byte)((u + (v - u) * fy) * PictureBrightness + 0.5f);
                        }
                    }
                });
            }
            Buffer.BlockCopy(_under, 0, _px, 0, _px.Length);
        }

        static void ComposeEditor()
        {
            var at = Arrange();
            float k = _k = at.K;
            var pal = Palettes[_sel];
            Items.Clear(); Rows.Clear();
            EditorBackground();

            TouchControls.CollectLayout(EdDiscs, _w, _h, _set == ControlSet.Broom, _set == ControlSet.Duel, _set == ControlSet.Flight, _set == ControlSet.Lesson);
            foreach (var d in EdDiscs)
            {
                Round(d.X - d.R, d.Y - d.R, 2 * d.R, 2 * d.R, d.R, new Rgb(d.Red, d.Green, d.Blue), d.Alpha);
                if (d.Glyph != TouchControls.Glyph.None) Symbol(d);
            }
            var shown = Shown();
            var parts = shown.Select(s => s.Part).ToArray();
            var crowded = new List<string>();
            foreach (var (id, part) in shown)
            {
                var c = Controls.Circle(part, _w, _h);
                // the duel's buttons show the game's pictures, which the app does not carry: their number here
                if (part is TouchPart.Attack or TouchPart.Second or TouchPart.Shield)
                {
                    string n = (part - TouchPart.Attack + 1).ToString(CultureInfo.InvariantCulture);
                    int px = (int)MathF.Round(c.R);
                    Text(n, c.X - Measure(n, px, false) / 2, c.Y - LineHeight(px) / 2f, px, false, White, MathF.Min(1f, 0.9f * Controls.OpacityOf(part) / .7f));
                }
                Item_(id, c.X - c.R, c.Y - c.R, 2 * c.R, 2 * c.R, c.R);
                if (Controls.Crowded(part, _w, _h, parts)) { crowded.Add(id); CircleRing(c, 2 * k, 3 * k, Warning, 1f); Fired.Add("editor crowded"); }
                if (_part == part) CircleRing(c, 7 * k, 2.5f * k, pal.Title, 1f);
                if (_padMode && _part is null && !_sheet && _cursor == id) { CircleRing(c, 10 * k, 3 * k, White, 0.25f); CircleRing(c, 7 * k, 3 * k, White, 1f); }
                if (_moving && _part == part) CircleRing(c, 12 * k, 3 * k, White, 1f);
            }
            // the editor's own items give way to the controls while one is moved
            if (!(_press is { Dragged: true }) && !_moving)
            {
                var row = BottomRow(pal, draw: true);
                if (_part is { } open) Card(open, pal, row);
                else if (_sheet) Sheet(pal);
            }
            Fired.Add("editor drawn " + (at.Tablet ? "tablet" : "phone"));
            Console.WriteLine($"[Editor] set {_set}, open {(_sheet ? "settings" : _part is { } o ? IdOf(o) : "-")}, moving {_moving}, cursor {(_padMode ? _cursor : "-")}, "
                + string.Create(CultureInfo.InvariantCulture, $"{(Controls.LeftHanded ? "left" : "right")}-handed, stick {(Controls.Floating ? "under the finger" : "in place")}, camera {Controls.Sensitivity:0.00}, pointer {(Trackpad ? "trackpad" : "under the finger")}, ")
                + $"crowded {(crowded.Count == 0 ? "-" : string.Join("+", crowded))}; controls "
                + string.Join(" ", shown.Select(s => { var c = Controls.Circle(s.Part, _w, _h); return string.Create(CultureInfo.InvariantCulture, $"{s.Id}({c.X:0.#},{c.Y:0.#},{c.R:0.#},{Controls.Scale(s.Part):0.00},{Controls.OpacityOf(s.Part):0.00})"); })));
        }
    }
}
