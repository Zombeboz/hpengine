// "Reset Settings…" (NOT ORIGINAL): one body for the desktop launcher (launcher/Desktop) and a phone's start screen
// (MobileShell); launcher/Launcher.swift has the same action in Swift.
using System;
using System.IO;

namespace HPEngine.Packaging
{
    public static class SettingsReset
    {
        // `dataRoot`: the game's data root (its HPEngineData holds the overlay HPEngine writes). The overlay's two ini files
        // are moved to HPEngineData/settings-backup; the game's own ini files and the saved games are never touched.
        public static void Reset(string dataRoot)
        {
            var data = Path.Combine(dataRoot, "HPEngineData");
            foreach (var n in new[] { "Default.ini", "DefUser.ini" })
            {
                var f = Path.Combine(data, n);
                if (!File.Exists(f)) continue;
                var bak = Path.Combine(data, "settings-backup"); Directory.CreateDirectory(bak);
                File.Move(f, Path.Combine(bak, $"{n}.{DateTime.Now:yyyyMMdd-HHmmss}"), true);
            }
        }
    }
}
