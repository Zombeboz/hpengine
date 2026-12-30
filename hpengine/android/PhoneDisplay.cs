#if ANDROID
// Android half of PhoneFrameRate.cs: ANativeWindow_setFrameRate asks the system for a display mode that fits the player's
// rate (API 30; a new surface forgets it, so it is asked again every second), Choreographer on its own thread gives the
// refresh's phase, PowerManager the thermal status (API 29). Never run on a device or emulator when written.
using System.Runtime.InteropServices;
using Android.Content;
using Android.Hardware.Display;
using Android.OS;
using Android.Views;
using SDL;
using static SDL.SDL3;

namespace HPEngine
{
    static unsafe partial class PhoneDisplay
    {
        [DllImport("android")] static extern int ANativeWindow_setFrameRate(IntPtr window, float frameRate, sbyte compatibility);
        [DllImport("android")] static extern int ANativeWindow_setFrameRateWithChangeStrategy(IntPtr window, float frameRate, sbyte compatibility, sbyte changeStrategy);

        static Display Screen => ((DisplayManager)Android.App.Application.Context.GetSystemService(Context.DisplayService)).GetDisplay(Display.DefaultDisplay);

        static partial void Modes(ref double[] modes)
        {
            Display screen = Screen;
            Display.Mode now = screen.GetMode();
            modes = screen.GetSupportedModes().Where(m => m.PhysicalWidth == now.PhysicalWidth && m.PhysicalHeight == now.PhysicalHeight)
                .Select(m => Math.Round((double)m.RefreshRate, 2)).Distinct().OrderBy(m => m).ToArray();
        }

        static partial void LiveHz(ref double hz) => hz = Screen.RefreshRate;

        static partial void Thermal(ref string state)
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(29)) return;
            var power = (PowerManager)Android.App.Application.Context.GetSystemService(Context.PowerService);
            state = power.CurrentThermalStatus.ToString().ToLowerInvariant();
        }

        static partial void Apply(SDL_Window* window, int cap, double maxHz)
        {
            Refresh(window, cap);
            StartRefreshClock();
        }

        static partial void Refresh(SDL_Window* window, int cap)
        {
            if (window == null || !OperatingSystem.IsAndroidVersionAtLeast(30)) return;
            IntPtr surface = SDL_GetPointerProperty(SDL_GetWindowProperties(window), SDL_PROP_WINDOW_ANDROID_WINDOW_POINTER, IntPtr.Zero);
            if (surface == IntPtr.Zero) return;
            // compatibility 0 = default; change strategy 1 = also a switch that is not seamless (API 31)
            int rc = OperatingSystem.IsAndroidVersionAtLeast(31) ? ANativeWindow_setFrameRateWithChangeStrategy(surface, cap, 0, 1) : ANativeWindow_setFrameRate(surface, cap, 0);
            if (rc != 0 && !_refused) { _refused = true; Console.WriteLine($"[Display] ANativeWindow_setFrameRate({cap}) refused: {rc}"); }
        }
        static bool _refused;

        static long _refreshNanos;
        static HandlerThread _clock;
        sealed class Refreshes : Java.Lang.Object, Choreographer.IFrameCallback
        {
            public void DoFrame(long frameTimeNanos)
            {
                Volatile.Write(ref _refreshNanos, frameTimeNanos);
                Choreographer.Instance.PostFrameCallback(this);
            }
        }
        static void StartRefreshClock()
        {
            if (_clock is not null) return;
            _clock = new HandlerThread("hpengine-refresh");
            _clock.Start();
            new Handler(_clock.Looper).Post(() => Choreographer.Instance.PostFrameCallback(new Refreshes()));
        }

        static partial void SinceRefresh(ref double seconds, ref double period)
        {
            long at = Volatile.Read(ref _refreshNanos);
            if (at == 0 || !(_liveHz > 0)) return;
            seconds = (Java.Lang.JavaSystem.NanoTime() - at) / 1e9;
            period = 1 / _liveHz;
        }
    }
}
#endif
