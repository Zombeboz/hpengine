#if IOS
using CoreGraphics;
using SDL;
using UIKit;

namespace HPEngine.Input
{
    // HP3 has its own renderer. Use non-interactive UIKit hints over the Metal
    // view, sharing the HP1/2 virtual pad geometry and SDL finger handling.
    public static partial class TouchControls
    {
        static UILabel[] hints;
        static bool usingTouch;
        static (CGRect Bounds, int Width, int Height, bool Visible, float X, float Y)? layout;

        internal static bool Hp3Event(in SDL_Event e)
        {
            switch ((SDL_EventType)e.type)
            {
                case SDL_EventType.SDL_EVENT_FINGER_DOWN: usingTouch = true; break;
                case SDL_EventType.SDL_EVENT_KEY_DOWN:
                case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN:
                case SDL_EventType.SDL_EVENT_GAMEPAD_BUTTON_DOWN: usingTouch = false; break;
            }
            return Feed(e);
        }

        internal static unsafe void Hp3Context(SDL_Window* window, int w, int h, bool play)
        {
            UpdateContext(w, h, false, play);
            var ptr = SDL3.SDL_GetPointerProperty(SDL3.SDL_GetWindowProperties(window), "SDL.window.uikit.window", IntPtr.Zero);
            if (ptr == IntPtr.Zero || ObjCRuntime.Runtime.GetNSObject<UIWindow>(ptr) is not { } host) return;
            var bounds = host.Bounds;
            bool visible = usingTouch && play;
            var stick = MoveRest;
            if (visible && Layout.Floating)
                foreach (var finger in _fingers.Values)
                    if (finger.Role == Role.Move) { stick = (finger.OX, finger.OY, stick.R); break; }
            if (layout == (bounds, w, h, visible, stick.X, stick.Y)) return;
            layout = (bounds, w, h, visible, stick.X, stick.Y);
            if (hints == null)
            {
                if (!visible) return;
                hints = new[] { "Move", "Jump", "Cast", "Ⅱ" }.Select(text =>
                {
                    var label = new UILabel { Text = text, TextAlignment = UITextAlignment.Center,
                        TextColor = UIColor.White, BackgroundColor = UIColor.Black.ColorWithAlpha(0.32f),
                        Alpha = Layout.Opacity, AdjustsFontSizeToFitWidth = true, UserInteractionEnabled = false, ClipsToBounds = true };
                    host.AddSubview(label);
                    return label;
                }).ToArray();
            }
            foreach (var hint in hints) hint.Hidden = !visible;
            if (!visible) return;
            var circles = new[] { stick, JumpButton, CastButton, MenuButton };
            for (int i = 0; i < hints.Length; ++i)
            {
                var (x, y, r) = circles[i];
                var sx = bounds.Width / w;
                var sy = bounds.Height / h;
                hints[i].Frame = new CGRect((x-r)*sx, (y-r)*sy, 2*r*sx, 2*r*sy);
                hints[i].Layer.CornerRadius = r*sy;
            }
        }
    }
}
#endif
