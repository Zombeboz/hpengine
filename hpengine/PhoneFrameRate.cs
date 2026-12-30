// PHONES: "FRAME RATE" (NOT ORIGINAL; DECISIONS 2026-12-29 "Phones: Frame rate"). Core owns the player's choice
// (UEFrameRate.Published); here the frontend carries it out, for HP1 / HP2's window loop and HP3's alike: the rate the
// pacer asks for, the OS told to lower the display to it (ios/PhoneDisplay.cs, android/PhoneDisplay.cs), the display's
// phase for the frame grid (VsyncPhase), and the journal's lines - the chosen rate with the display's, and the phone's
// thermal state on every change (journal only, nothing acts on it). Nothing is written to Core.
using HP1.UEScript;
using SDL;
using static SDL.SDL3;

namespace HPEngine
{
    static unsafe partial class PhoneDisplay
    {
        // The display's refresh rates (UEFrameRate.DisplayRates), set before the game boots (its menu pages fill their
        // rows when they are created). A desktop build (the checks' phone, HPENGINE_TEST_HANDHELD=1): the modelled
        // display's rate, else desktopHz (0: the primary display's, if SDL is up).
        public static void Start(double desktopHz = 0)
        {
            if (!(desktopHz > 0) && SDL_GetCurrentDisplayMode(SDL_GetPrimaryDisplay()) is var mode && mode != null) desktopHz = mode->refresh_rate;
            double[] modes = null;
            Modes(ref modes);
            UEFrameRate.DisplayRates = modes ?? (VsyncModel.TestHz > 0 ? new[] { VsyncModel.TestHz } : desktopHz > 0 ? new[] { desktopHz } : Array.Empty<double>());
        }

        static int _applied;
        static string _thermal;
        static double _polledAt = double.NegativeInfinity, _liveHz;

        // Once per window loop turn. The rate to pace at for a display running at displayHz: displayHz itself without a
        // cap. changed: the cap is not the previous turn's (the measured present rate belongs to the old one).
        public static double Pace(SDL_Window* window, double displayHz, double now, out bool changed)
        {
            int cap = UEFrameRate.Published;
            changed = cap != _applied;
            if (changed || now - _polledAt >= 1)
            {
                _polledAt = now;
                double live = 0;
                LiveHz(ref live);
                _liveHz = live;
                string thermal = null;
                Thermal(ref thermal);
                if (thermal is not null && thermal != _thermal) Console.WriteLine($"[Thermal] {_thermal = thermal}");
                if (!changed && cap > 0) Refresh(window, cap);
            }
            if (changed)
            {
                _applied = cap;
                if (cap > 0)
                {
                    var modes = UEFrameRate.DisplayRates;
                    Console.WriteLine(FormattableString.Invariant($"[Display] frame rate {cap} Hz chosen; display now {(_liveHz > 0 ? _liveHz : displayHz > 0 ? displayHz : modes.Max()):F2} Hz, modes {string.Join(" / ", modes.Select(m => m.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)))} Hz"));
                    Apply(window, cap, modes.Max());
                }
            }
            if (cap <= 0) return displayHz;
            double shown = _liveHz > 0 ? _liveHz : VsyncModel.TestHz > 0 ? VsyncModel.TestHz : displayHz;
            return shown > 0 ? Math.Min(cap, shown) : cap;
        }

        // The phase the frame grid locks to: only for a rate below the display's (at the display's own rate the
        // swapchain paces, as without a cap). model, modelNow: a hidden check run's modelled display and the time on its clock.
        public static VsyncPhase Phase(double paceHz, double now, VsyncModel model, double modelNow)
        {
            if (_applied <= 0 || paceHz <= 0) return default;
            var modes = UEFrameRate.DisplayRates;
            if (modes.Length == 0 || paceHz >= modes.Max() * 0.99) return default;
            double since = double.NaN, period = 0;
            SinceRefresh(ref since, ref period);
            if (model is not null) { since = model.SinceRefresh(modelNow); period = 1 / VsyncModel.TestHz; }
            return double.IsNaN(since) || since > VsyncPhase.Stale || !(period > 0) ? default : new VsyncPhase(now - since, period);
        }

        static partial void Modes(ref double[] modes);
        static partial void LiveHz(ref double hz);
        static partial void Thermal(ref string state);
        static partial void Apply(SDL_Window* window, int cap, double maxHz);
        static partial void Refresh(SDL_Window* window, int cap);
        static partial void SinceRefresh(ref double seconds, ref double period);
    }
}
