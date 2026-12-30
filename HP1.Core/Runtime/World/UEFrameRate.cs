using System;
using System.Collections.Generic;

namespace HP1.UEScript
{
    // NOT ORIGINAL (author 2026-12-29, DECISIONS "Phones: Frame rate"), handheld targets only (UEHandheld.Is):
    // the Options row "Frame rate": 30 / 60 / 120 Hz, the rate frames are PRESENTED at. It is the player's manual choice
    // only; nothing changes it by itself (no thermal or load rule). It decides nothing in the game: the logic rate, the
    // world frame and everything script reads are the same at every value. Saved as [HPEngine] FrameRate in the game's
    // own settings. HP1's row is the Display Mode item (which on a phone offers only
    // "Fullscreen"); with no rate to offer that item stays Display Mode.
    // Offered: a rate the display can show every frame of for the same whole number of refreshes - some display mode's
    // refresh is a multiple of it (60 Hz: 30, 60; 120 Hz: 30, 60, 120; 90 and 60 Hz modes: 30, 60). Without 60 among them
    // (a panel with 90 Hz alone, where only 30 would be even), or with [HPEngine] SmoothMotion=False (the frames are then the ticks'), there is no row and the pacing is untouched.
    // Core owns the value: Publish (the Core thread, once per built frame) reads the key; the frontends read Published.
    public static class UEFrameRate
    {
        public const string Key = "FrameRate";
        public static readonly int[] Rates = { 30, 60, 120 };
        public const int Hp1Default = 120;
        public const int Hp2Default = 120;
        public const int Hp3Default = 60;   // author to confirm (DECISIONS)

        // The display's refresh rates in Hz (every mode at the screen's size): set by the frontend before the first frame
        // that reads them; the next Publish takes them.
        public static double[] DisplayRates { get => _displayRates; set { _displayRates = value; _readFrom = null; } }
        static double[] _displayRates = Array.Empty<double>();

        // The rates of Rates that are a whole divisor of one of the display's modes; empty when 60 is not among them.
        public static int[] Offered(IReadOnlyList<double> modes)
        {
            var r = new List<int>(Rates.Length);
            foreach (int rate in Rates)
                foreach (double mode in modes ?? Array.Empty<double>())
                {
                    double n = mode / rate;   // 59.94 / 30 = 1.998, 119.88 / 60 = 1.998, 90 / 60 = 1.5
                    if (n >= 0.99 && Math.Abs(n - Math.Round(n)) <= 0.01) { r.Add(rate); break; }
                }
            return r.Contains(60) ? r.ToArray() : Array.Empty<int>();
        }

        // The row's values now: empty = no row, no cap.
        public static int[] OfferedNow(UEConfig cfg)
            => !UEHandheld.Is || cfg is null || !cfg.SmoothMotion ? Array.Empty<int>() : Offered(DisplayRates);

        // The saved rate when the row offers it, else the game's default, lowered to what the display offers.
        public static int Selected(UEConfig cfg, int[] offered, int def)
        {
            if (offered.Length == 0) return 0;
            if (int.TryParse(cfg?.Get(UEConfig.ScopeSystem, UEConfig.HPEngineSection, Key), out int saved) && Array.IndexOf(offered, saved) >= 0)
                return saved;
            int best = offered[0];
            foreach (int rate in offered) if (rate <= def) best = rate;
            return best;
        }

        public static int Default => UEGameProfile.Current.Game switch
        {
            UEEdition.Game.HP1 => Hp1Default,
            UEEdition.Game.HP2 => Hp2Default,
            _ => Hp3Default,
        };

        // A player's pick in the Options: saved at once, in effect from the next built frame.
        public static void Save(UEConfig cfg, int rate)
            => cfg.Set(UEConfig.ScopeSystem, UEConfig.HPEngineSection, Key, rate.ToString(System.Globalization.CultureInfo.InvariantCulture));

        // The rate frames are presented at; 0: no cap (desktop, no row). Written by the Core thread only.
        static volatile int _published;
        public static int Published => _published;

        static UEConfig _readFrom; static int _readAt;
        public static void Publish(UEConfig cfg)
        {
            if (!UEHandheld.Is || cfg is null || (ReferenceEquals(cfg, _readFrom) && cfg.Generation == _readAt)) return;
            _readFrom = cfg; _readAt = cfg.Generation;
            _published = Selected(cfg, OfferedNow(cfg), Default);
        }
    }
}
