// NOT ORIGINAL (the start screen; author 2026-12-30: "a tapped Settings stays looking pressed", "not enough tactility"):
// the finger and the mouse on the start screen's items — one pointer at a time — what a pressed item looks like, the tick
// a finger feels, and the pad's button hints in the footer. The editor of the on-screen controls has its own pointer.
//
// Pressed is never state of a page: it is asked every loop from the pointer that is down (StepPress), so an item cannot
// stay pressed without a finger on it. The look is the prototype's: the item shrinks to 0.97 in 40 ms and comes back in
// 120 ms, seen for 70 ms at least; lighter by a white veil, so that a row of dark glass answers as plainly as the filled button.
// It is drawn by the GPU over the composed frame (the page under the item, the item, the veil): nothing is composed again.
using HP1.UEScript;
using HPEngine.Launcher;
using HPEngine.Packaging;
using SDL;
using static SDL.SDL3;

namespace HPEngine
{
    static unsafe partial class MobileShell
    {
        sealed class Touch
        {
            public ulong Id; public string By;
            public float X, Y, NowX, NowY;     // where it went down, where it is
            public string Item;                // what it went down on
            public bool Drag; public float Origin, From;   // the stage follows it (MobileShell.Motion.cs)
        }
        const ulong MouseId = ulong.MaxValue;
        static Touch _finger;

        // The pointer is no longer the screen's: the system took it back, or another window or page takes the screen.
        static void LetGo()
        {
            if (Dragging) Settle(_motionBy);
            _finger = null;
        }

        static double Stamp(in SDL_Event e) => double.IsNaN(_checkTime) ? e.common.timestamp / 1e9 : _checkTime;

        // The finger's and the mouse's events; true: this was one.
        static bool PointerEvent(in SDL_Event e)
        {
            switch ((SDL_EventType)e.type)
            {
                // SDL gives a touch in window fractions. The newest finger is the gesture's: a phone held in both hands has a
                // thumb resting on the screen, and the finger that swipes comes after it. A finger the stage follows keeps it.
                case SDL_EventType.SDL_EVENT_FINGER_DOWN: PointerOn((ulong)e.tfinger.fingerID, e.tfinger.x * _w, e.tfinger.y * _h, "touch"); return true;
                case SDL_EventType.SDL_EVENT_FINGER_MOTION: PointerAt((ulong)e.tfinger.fingerID, e.tfinger.x * _w, e.tfinger.y * _h, Stamp(e)); return true;
                case SDL_EventType.SDL_EVENT_FINGER_UP: PointerOff((ulong)e.tfinger.fingerID, e.tfinger.x * _w, e.tfinger.y * _h, Stamp(e)); return true;
                case SDL_EventType.SDL_EVENT_FINGER_CANCELED:
                    if (_finger is { } gone && gone.Id == (ulong)e.tfinger.fingerID) { Fired.Add("touch canceled"); LetGo(); }
                    return true;
                case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN:
                case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_UP:
                case SDL_EventType.SDL_EVENT_MOUSE_MOTION:
                    {
                        bool motion = (SDL_EventType)e.type == SDL_EventType.SDL_EVENT_MOUSE_MOTION;
                        // SDL_TOUCH_MOUSEID: the finger's own event is handled above
                        if ((motion ? (uint)e.motion.which : (uint)e.button.which) == uint.MaxValue || !motion && e.button.button != 1) return true;
                        int ww, wh; SDL_GetWindowSize(_window, &ww, &wh);
                        float x = (motion ? e.motion.x : e.button.x) * _w / Math.Max(1, ww), y = (motion ? e.motion.y : e.button.y) * _h / Math.Max(1, wh);
                        if (motion) PointerAt(MouseId, x, y, Stamp(e));
                        else if (e.button.down) PointerOn(MouseId, x, y, "mouse");
                        else PointerOff(MouseId, x, y, Stamp(e));
                        return true;
                    }
                // the app is leaving the front: no lift will come
                case SDL_EventType.SDL_EVENT_WINDOW_FOCUS_LOST:
                case SDL_EventType.SDL_EVENT_WILL_ENTER_BACKGROUND:
                case SDL_EventType.SDL_EVENT_DID_ENTER_BACKGROUND: LetGo(); return false;
                default: return false;
            }
        }

        static void PointerOn(ulong id, float x, float y, string by)
        {
            if (Dragging) return;
            _finger = new Touch { Id = id, By = by, X = x, Y = y, NowX = x, NowY = y, Item = Pressable(x, y) };
        }

        static void PointerAt(ulong id, float x, float y, double at)
        {
            if (_finger is not { } f || f.Id != id) return;
            f.NowX = x; f.NowY = y;
            if (!f.Drag)
            {
                // the stage follows a pointer that left 10 mockup pixels sideways, more than up or down
                float dx = MathF.Abs(x - f.X), dy = MathF.Abs(y - f.Y);
                if (_page != Page.Main || Copying || dx < DragSlop * _k || dx <= dy) return;
                DragBegin(f, x);
            }
            DragTo(f, x, at);
        }

        static void PointerOff(ulong id, float x, float y, double at)
        {
            if (_finger is not { } f || f.Id != id) return;
            PointerAt(id, x, y, at);
            if (f.Drag) { DragEnd(at); return; }
            _finger = null;
            // beside a sheet only a tap closes it: a finger that went somewhere wanted something else
            bool went = MathF.Max(MathF.Abs(x - f.X), MathF.Abs(y - f.Y)) >= DragSlop * _k;
            if (f.Item != null && !(f.Item == "outside" && went) && Pressable(x, y) == f.Item) Release(x, y, f.By);
        }

        // ── the pressed item ──────────────────────────────────────────────────────────────────────────────────────
        const double PressIn = 0.040, PressOut = 0.120, PressLeast = 0.070;
        const float PressScale = 0.03f, PressVeil = 0.16f;

        sealed class PressState
        {
            public string Id; public Page Page; public bool Down = true;
            public double Begun, Since; public float From;   // when it was pressed; the running change's start
            public int X, Y, W, H; public float CentreX, CentreY;
            public SDL_GPUTexture* Under, Item, Veil;

            public float Value(double now)
            {
                float t = Math.Clamp((float)((now - Since) / (Down ? PressIn : PressOut)), 0f, 1f), u = 1 - t, to = Down ? 1 : 0;
                return From + (to - From) * (1 - u * u);
            }
        }
        static PressState _pressed;
        static bool _pressBusy;                // its look is changing: frames are due

        // The item under the pointer that is down, when it is the one it went down on.
        static string Held() => _finger is { Drag: false, Item: { } id } f && id != "outside" && !Moving && _page != Page.Editor && At(f.NowX, f.NowY)?.Id == id ? id : null;

        static bool StepPress()
        {
            double now = Now;
            string held = Held();
            bool draw = false;
            if (held != null && !(_pressed is { Down: true } p && p.Id == held))
            {
                if (_pressed?.Id == held && _pressed.Page == _page) { _pressed.From = _pressed.Value(now); _pressed.Since = now; _pressed.Down = true; }
                else
                {
                    DropPress();
                    _pressed = new PressState { Id = held, Page = _page, Begun = now, Since = now };
                    if (!_dirty) BuildPress(Arrange(), Palettes[_sel]);
                }
                Say("pressed by " + _finger.By, "pressed: " + held);
                draw = true;
            }
            else if (_pressed is { Down: true } q && held != q.Id && (now - q.Begun >= PressLeast || Moving || _page != q.Page))
            {
                q.From = q.Value(now); q.Since = now; q.Down = false;
                Say("released", "released: " + q.Id);
            }
            if (_pressed == null) { _pressBusy = false; return draw; }
            float v = _pressed.Value(now);
            bool rests = _pressed.Down && held == _pressed.Id && v >= 1;
            if (!_pressed.Down && v <= 0) { DropPress(); _pressBusy = false; return true; }
            draw |= !rests || _pressBusy;   // the frame that reaches the end included
            _pressBusy = !rests;
            return draw;
        }

        static void DropPress()
        {
            if (_pressed is not { } p) return;
            if (p.Down) Say("released", "released: " + p.Id);
            if (p.Under != null) SDL_ReleaseGPUTexture(_dev, p.Under);
            if (p.Item != null) SDL_ReleaseGPUTexture(_dev, p.Item);
            if (p.Veil != null) SDL_ReleaseGPUTexture(_dev, p.Veil);
            _pressed = null; _redraw = true;
        }

        // A page was composed: the pressed item as it looks there; gone when it is not there.
        static void PressComposed(Arrangement at, Palette pal)
        {
            if (_pressed == null) return;
            if (_pressed.Page == _page && Items.Exists(i => i.Id == _pressed.Id)) BuildPress(at, pal); else DropPress();
        }

        // The three pictures of the pressed item, from the composed page: the page under it, it alone, its veil.
        static void BuildPress(Arrangement at, Palette pal)
        {
            var p = _pressed;
            if (Items.Find(i => i.Id == p.Id) is not { } it) { DropPress(); return; }
            int x = Math.Max(0, (int)it.X - 2), y = Math.Max(0, (int)it.Y - 2);
            int w = Math.Min(_w, (int)MathF.Ceiling(it.X + it.W) + 2) - x, h = Math.Min(_h, (int)MathF.Ceiling(it.Y + it.H) + 2) - y;
            if (w <= 0 || h <= 0) { DropPress(); return; }
            bool same = (w, h) == (p.W, p.H);
            (p.X, p.Y, p.W, p.H) = (x, y, w, h);
            var keep = new byte[w * h * 4];
            for (int j = 0; j < h; j++) _px.AsSpan(((y + j) * _w + x) * 4, w * 4).CopyTo(keep.AsSpan(j * w * 4));
            void Clear() { for (int j = 0; j < h; j++) _px.AsSpan(((y + j) * _w + x) * 4, w * 4).Clear(); }

            Texture(ref p.Under, w, h, same);
            Upload(p.Under, _bare, _w, x, y, w, h);
            Clear();
            DrawItem(at, pal, it);
            Texture(ref p.Item, w, h, same);
            Upload(p.Item, _px, _w, x, y, w, h);
            Clear();
            var face = it.Face ?? (it.X, it.Y, it.W, it.H);
            (p.CentreX, p.CentreY) = (face.X + face.W / 2, face.Y + face.H / 2);
            float r = it.R > 0 ? it.R : it.Draw != null ? 10 * at.K : it.Kind == Kind.Small ? it.H / 2 : 12 * at.K;
            Round(face.X, face.Y, face.W, face.H, r, White, PressVeil);
            Texture(ref p.Veil, w, h, same);
            Upload(p.Veil, _px, _w, x, y, w, h);

            for (int j = 0; j < h; j++) keep.AsSpan(j * w * 4, w * 4).CopyTo(_px.AsSpan(((y + j) * _w + x) * 4));
        }

        static void PressQuads()
        {
            if (_pressed is not { } p || p.Under == null) return;
            float v = p.Value(Now);
            if (v <= 0) return;
            float s = PlatformActions.Current.ReduceMotion ? 1 : 1 - PressScale * v;
            Quads.Add(new(Pipe.Over, (nint)p.Under, p.X, p.Y, p.W, p.H, 0, 0, 1, 1, 1, 1));
            float x = p.CentreX + (p.X - p.CentreX) * s, y = p.CentreY + (p.Y - p.CentreY) * s;
            Quads.Add(new(Pipe.Over, (nint)p.Item, x, y, p.W * s, p.H * s, 0, 0, 1, 1, 1, 1));
            Quads.Add(new(Pipe.Over, (nint)p.Veil, x, y, p.W * s, p.H * s, 0, 0, 1, 1, v, v));
        }

        // ── the tick ──────────────────────────────────────────────────────────────────────────────────────────────
        // One a gesture, and only a finger's: a pad, a mouse and keys have their own feel. The last thing the gesture did
        // says which (a refused Play is a press too).
        static Tick _feel;
        static bool _fingerInput, _felt;

        static void NewGesture(in SDL_Event e)
        {
            switch ((SDL_EventType)e.type)
            {
                case SDL_EventType.SDL_EVENT_FINGER_DOWN: _fingerInput = true; _felt = false; break;
                case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN when (uint)e.button.which != uint.MaxValue:
                case SDL_EventType.SDL_EVENT_KEY_DOWN:
                case SDL_EventType.SDL_EVENT_GAMEPAD_BUTTON_DOWN:
                case SDL_EventType.SDL_EVENT_GAMEPAD_AXIS_MOTION: _fingerInput = false; break;
            }
        }

        static void Feel(Tick tick) { if (_fingerInput) _feel = tick; }

        static void TickNow()
        {
            if (_feel == Tick.None) return;
            if (!_felt) { _felt = true; Fired.Add("tick " + _feel); PlatformActions.Current.Haptic(_feel); }
            _feel = Tick.None;
        }

        // ── the pad's buttons in the footer (the desktop launcher's hints), while the pad is what the player uses ───
        static string _hints;                  // the buttons' names: south, east, left and right shoulder; null: not shown

        static void Hints(in SDL_Event e)
        {
            string now = _hints;
            switch ((SDL_EventType)e.type)
            {
                case SDL_EventType.SDL_EVENT_GAMEPAD_BUTTON_DOWN: now = ButtonNames((SDL_JoystickID)e.gbutton.which); break;
                case SDL_EventType.SDL_EVENT_GAMEPAD_AXIS_MOTION when _ring && _stick != 0: now = ButtonNames((SDL_JoystickID)e.gaxis.which); break;
                case SDL_EventType.SDL_EVENT_KEY_DOWN:
                case SDL_EventType.SDL_EVENT_FINGER_DOWN: now = null; break;
                case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN when (uint)e.button.which != uint.MaxValue: now = null; break;
            }
            if (now != _hints) { _hints = now; _dirty = true; }
        }

        // As the pad in the player's hands has them printed.
        static string ButtonNames(SDL_JoystickID which)
        {
            var pad = SDL_GetGamepadFromID(which);
            if (pad == null) return "A B LB RB";
            string Face(SDL_GamepadButton b, string other) => SDL_GetGamepadButtonLabel(pad, b) switch
            {
                SDL_GamepadButtonLabel.SDL_GAMEPAD_BUTTON_LABEL_A => "A",
                SDL_GamepadButtonLabel.SDL_GAMEPAD_BUTTON_LABEL_B => "B",
                SDL_GamepadButtonLabel.SDL_GAMEPAD_BUTTON_LABEL_CROSS => "cross",
                SDL_GamepadButtonLabel.SDL_GAMEPAD_BUTTON_LABEL_CIRCLE => "circle",
                _ => other,
            };
            string south = Face(SDL_GamepadButton.SDL_GAMEPAD_BUTTON_SOUTH, "A"), east = Face(SDL_GamepadButton.SDL_GAMEPAD_BUTTON_EAST, "B");
            return south + " " + east + (south == "cross" ? " L1 R1" : " LB RB");
        }

        // Right-aligned at `right`: the buttons that do something on this page. Without room for the words the buttons alone.
        static void PadHints(Arrangement at, Palette pal, float cy, float left, float right)
        {
            if (_hints == null || _layoutOnly) return;
            float k = at.K, h = 20 * k, between = 14 * k;
            var b = _hints.Split(' ');
            var shown = _page == Page.Main ? new[] { (new[] { b[0] }, Tr.T("Select")), (new[] { b[2], b[3] }, Tr.T("Game")) } : [([b[0]], Tr.T("Select")), ([b[1]], Tr.T("Back"))];
            int px = Px(at, 11), wordPx = Px(at, at.Tablet ? 14 : 13);
            float Cap(string s) => s is "cross" or "circle" ? h : MathF.Max(h, Measure(s, px, false) + 10 * k);
            float Width(bool words) => shown.Sum(s => s.Item1.Sum(Cap) + 3 * k * (s.Item1.Length - 1) + (words ? 5 * k + Measure(s.Item2, wordPx, false) : 0)) + between * (shown.Length - 1);
            bool words = Width(true) <= right - left;
            if (!words && Width(false) > right - left) { Fired.Add("hints no room"); return; }
            float x = right - Width(words);
            foreach (var (keys, word) in shown)
            {
                for (int i = 0; i < keys.Length; i++)
                {
                    float w = Cap(keys[i]), cx = x + w / 2;
                    Round(x, cy - h / 2, w, h, h / 2, White, 0.10f);
                    Round(x, cy - h / 2, w, h, h / 2, pal.Accent, 0.55f, MathF.Max(1, k));
                    if (keys[i] == "circle") Circle(cx, cy, 4.5f * k, 1.6f * k, pal.Text, 1f);
                    else if (keys[i] == "cross") { Line(cx - 3.5f * k, cy - 3.5f * k, cx + 3.5f * k, cy + 3.5f * k, 1.6f * k, pal.Text, 1f); Line(cx - 3.5f * k, cy + 3.5f * k, cx + 3.5f * k, cy - 3.5f * k, 1.6f * k, pal.Text, 1f); }
                    else Text(keys[i], cx - Measure(keys[i], px, false) / 2, Mid(cy, px), px, false, pal.Text);
                    x += w + (i + 1 < keys.Length ? 3 * k : 0);
                }
                if (words) x += 5 * k + Text(word, x + 5 * k, Mid(cy, wordPx), wordPx, false, pal.Dim);
                x += between;
            }
            Fired.Add(words ? "hints" : "hints without words");
        }
    }
}
