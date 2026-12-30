// The start screen's check events beyond MobileShell.cs's own (tools/mobile/shell_check.py).
using System.Globalization;
using HPEngine.Packaging;
using SDL;

namespace HPEngine
{
    static unsafe partial class MobileShell
    {
        // f-down | f-move | f-up | f-cancel =<finger id>,<x>,<y> in pixels: one finger's events as a phone sends them, so
        // that a check can hold, move, cancel and overlap fingers. false: not one of these.
        static void DesktopPick(string path)
        {
#if !IOS && !ANDROID
            DesktopActions.NextPick = path.Length == 0 ? null : path;
#endif
        }

        static bool FingerEvent(string what, string arg)
        {
            SDL_EventType? type = what switch
            {
                "f-down" => SDL_EventType.SDL_EVENT_FINGER_DOWN,
                "f-move" => SDL_EventType.SDL_EVENT_FINGER_MOTION,
                "f-up" => SDL_EventType.SDL_EVENT_FINGER_UP,
                "f-cancel" => SDL_EventType.SDL_EVENT_FINGER_CANCELED,
                _ => null,
            };
            if (what is "background" or "foreground")
            {
                Push(what == "background" ? SDL_EventType.SDL_EVENT_DID_ENTER_BACKGROUND : SDL_EventType.SDL_EVENT_DID_ENTER_FOREGROUND);
                return true;
            }
            if (type is null) return false;
            var p = arg.Split(',');
            ulong id = ulong.Parse(p[0], CultureInfo.InvariantCulture);
            float x = float.Parse(p[1], CultureInfo.InvariantCulture), y = float.Parse(p[2], CultureInfo.InvariantCulture);
            Push(type.Value, ptr => { var e = (SDL_Event*)ptr; e->tfinger.fingerID = (SDL_FingerID)id; e->tfinger.x = x / _w; e->tfinger.y = y / _h; });
            return true;
        }
    }
}
