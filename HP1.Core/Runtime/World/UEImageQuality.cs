using System;

namespace HP1.UEScript
{
    // Phones and tablets (iOS, Android): one fullscreen window at the device's own size, so the games' Options have no
    // resolution to choose. HPENGINE_TEST_HANDHELD=1 turns the same Core branches on in a desktop build (a check switch,
    // tools/mobile/quality_check.py: the Options row and the scaled world pass; the window stays the desktop's).
    public static class UEHandheld
    {
        // The build really runs on a phone or tablet: what the frontend asks for the window, touch and file rules.
        public static readonly bool Device = OperatingSystem.IsIOS() || OperatingSystem.IsAndroid();
        public static readonly bool Is = Device || Environment.GetEnvironmentVariable("HPENGINE_TEST_HANDHELD") == "1";
    }

    // NOT ORIGINAL (author 2026-12-28, DECISIONS "Phones: Image Quality instead of Resolution"), handheld targets only
    // (UEHandheld.Is; on a desktop build nothing here is read and the world is drawn at the window's size, author
    // 2026-12-21: no render scale there). The three games' Options show "Image Quality: High / Medium / Low" in the place
    // of Resolution; it is saved as [HPEngine] ImageQuality (one key for the three games) and sets only the pixel size of
    // the frontend's 3D world pass: High = the drawable's size, Medium / Low = Ratios of it per axis, stretched to the
    // screen before the interface is drawn at the drawable's size. Core's viewport, canvas, world frame (occlusion spans),
    // HUD layout and everything script reads keep the drawable's size at every level.
    // Core owns the value: Publish (the Core thread, once per built frame) reads the key; the frontends only ask WorldSize.
    public static class UEImageQuality
    {
        public const string Key = "ImageQuality";
        public const int High = 0, Medium = 1, Low = 2;
        // The key's values, by level; also the English item texts (UEPortScriptOverrides translates them).
        public static readonly string[] Names = { "High", "Medium", "Low" };

        // PROVISIONAL, AWAITING MEASUREMENT (author 2026-12-28: the ratios and the default are to be fixed from frame-time
        // measurements on his devices, not by eye). The world pass's width and height as a share of the drawable's, by
        // level, and the level of a device with no saved key. These starting values exist only so the mechanism can be
        // checked; nothing else in the tree repeats them.
        public static readonly float[] Ratios = { 1f, 0.75f, 0.5f };
        public const int DefaultLevel = High;

        // The saved level; a missing key or any other value = DefaultLevel.
        public static int Level(UEConfig cfg)
        {
            string saved = cfg?.Get(UEConfig.ScopeSystem, UEConfig.HPEngineSection, Key);
            for (int i = 0; i < Names.Length; i++)
                if (string.Equals(Names[i], saved, StringComparison.OrdinalIgnoreCase)) return i;
            return DefaultLevel;
        }

        // A player's pick in a game's Options: saved at once, in effect from the next built frame.
        public static void Save(UEConfig cfg, int level)
            => cfg.Set(UEConfig.ScopeSystem, UEConfig.HPEngineSection, Key, Names[level]);

        // The level the frontend draws with: written by the Core thread only (the config is not read across threads), read
        // by the render thread. Off a handheld it stays High whatever the ini says.
        static volatile int _published = High;

        // The key is read again only after the config changed (UEConfig.Generation): a built frame allocates nothing here.
        static UEConfig _readFrom; static int _readAt;
        public static void Publish(UEConfig cfg)
        {
            if (!UEHandheld.Is || cfg is null || (ReferenceEquals(cfg, _readFrom) && cfg.Generation == _readAt)) return;
            _readFrom = cfg; _readAt = cfg.Generation;
            _published = Level(cfg);   // the frontends journal the size they then draw the world at
        }

        // The world pass's pixel size for a w x h drawable at the published level (never below 1 x 1).
        public static (int W, int H) WorldSize(int w, int h)
        {
            float k = Ratios[_published];
            return k == 1f ? (w, h) : (Math.Max(1, (int)MathF.Round(w * k)), Math.Max(1, (int)MathF.Round(h * k)));
        }
    }
}
