#if IOS
// iOS half of PhoneFrameRate.cs. The display's rate on a ProMotion iPhone is what the app's display links ask for. SDL
// 3.4.16 keeps one of its own asking 80..120 Hz (SDL_uikitviewcontroller initWithSDLWindow, on screens over 60 Hz), so
// the display could not go down while it lives: SDL_SetiOSAnimationCallback with no callback invalidates it (public
// API; setAnimationCallback -> stopAnimation), and a link of ours asks for the player's rate. The same link gives the
// refresh's phase (its timestamp). Never run on a device when written.
using CoreAnimation;
using Foundation;
using SDL;
using static SDL.SDL3;

namespace HPEngine
{
    static unsafe partial class PhoneDisplay
    {
        static CADisplayLink _link;
        static double _refreshAt = double.NaN, _period;   // main thread only (the link's callback runs in SDL's event pump)

        static partial void Modes(ref double[] modes) => modes = new[] { (double)UIKit.UIScreen.MainScreen.MaximumFramesPerSecond };

        static partial void Thermal(ref string state) => state = NSProcessInfo.ProcessInfo.ThermalState.ToString().ToLowerInvariant();

        static partial void Apply(SDL_Window* window, int cap, double maxHz)
        {
            if (window == null) return;
            SDL_SetiOSAnimationCallback(window, 1, null, IntPtr.Zero);
            _link?.Invalidate();
            _link = CADisplayLink.Create(() =>
            {
                _refreshAt = _link.Timestamp;
                _period = _link.TargetTimestamp - _link.Timestamp;
            });
            // at the display's maximum: SDL's own range (two thirds of it up to it); below: exactly the chosen rate
            _link.PreferredFrameRateRange = CAFrameRateRange.Create(cap >= maxHz ? cap * 2 / 3 : cap, cap, cap);
            _link.AddToRunLoop(NSRunLoop.Main, NSRunLoopMode.Common);
        }

        static partial void SinceRefresh(ref double seconds, ref double period)
        {
            if (double.IsNaN(_refreshAt)) return;
            seconds = CAAnimation.CurrentMediaTime() - _refreshAt;
            period = _period;
        }
    }
}
#endif
