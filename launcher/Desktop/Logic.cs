// Launcher logic without UI (checked by launcher/Desktop.Tests): HP1Setup's output protocol, Mods.ini, the data
// directory per OS, the GitHub release choice (the same rules as Launcher.older/pick in launcher/Launcher.swift).
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace HPEngine.Launcher;

// The installed edition's name (never its support tier: author 2026-11-20, every copy runs, the log has the tier) as the Game card shows them. A matching engine family does not identify a disc's
// region: the Nordic multilingual CD uses the same native/script hashes as the family called UK 1.1, and its language
// files differ from that reference manifest. The title stays GameTitle.For(edition) (by the DLL set). Mirrored by the
// macOS Launcher (Launcher.swift editionDisplay).
public static class EditionLabel
{
    public sealed record Display(string Name, string Detail);

    public static Display Describe(string edition, IReadOnlyList<HPEngine.Packaging.LanguageChoice> languages)
    {
        var parts = (edition ?? "").Split(": ");
        string name = parts.Length > 1 ? string.Join(": ", parts[..^1]) : edition;
        if (languages.Count < 2) return new(name, null);
        var codes = languages.Select(l => l.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool nordic = codes.SetEquals(new[] { "dan", "eng", "fin", "nor", "swe" });
        string detail = (string.IsNullOrEmpty(name) ? "" : "Engine family: " + name + ". ")
            + "Languages: " + string.Join(", ", languages.Select(l => l.Label)) + ".";
        return new(nordic ? "Nordic multilingual data" : "Multilingual game data", detail);
    }
}

public enum SetupKind { Step, Progress, Error, Warning, Edition, Report, Done, Language, Malformed }

// One line of HP1Setup's stdout (launcher/HP1Setup/Program.cs header). Key: ERROR/WARNING key, EDITION id, STEP key;
// Text: the player's text, DONE root; LANGUAGE: Key the code, Text the name. Malformed: Text holds the reason, Raw the line;
// the caller shows it, never drops it.
public sealed record SetupLine(SetupKind Kind, string Key, string Text, int Index, double Progress, string Raw);

public static class SetupProtocol
{
    public static readonly (string Key, string Text)[] Steps =
    {
        ("find", "Looking for the game"), ("unpack", "Unpacking"), ("check", "Checking the game files"), ("copy", "Copying game data"),
    };

    public static SetupLine Parse(string line)
    {
        SetupLine Bad(string why) => new(SetupKind.Malformed, "", why, -1, 0, line);
        var sp = line.IndexOf(' ');
        var cmd = sp < 0 ? line : line[..sp];
        var arg = sp < 0 ? "" : line[(sp + 1)..];
        switch (cmd)
        {
            case "STEP":
                var i = Array.FindIndex(Steps, s => s.Key == arg);
                return i < 0 ? Bad($"unknown step '{arg}'") : new(SetupKind.Step, arg, "", i, 0, line);
            case "PROGRESS":
                return double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) && p >= 0 && p <= 100
                    ? new(SetupKind.Progress, "", "", -1, p / 100, line) : Bad($"progress '{arg}' is not 0..100");
            case "ERROR": case "WARNING": case "EDITION":
                var k = arg.IndexOf(' ');   // "<key> <text>"
                if (k <= 0 || k == arg.Length - 1) return Bad($"{cmd} without '<key> <text>'");
                return new(cmd == "ERROR" ? SetupKind.Error : cmd == "WARNING" ? SetupKind.Warning : SetupKind.Edition,
                           arg[..k], arg[(k + 1)..], -1, 0, line);
            case "REPORT":   // a new-issue link for an unrecognised release (UEEdition.ReportUrl)
                return arg.StartsWith("https://", StringComparison.Ordinal) ? new(SetupKind.Report, "", arg, -1, 0, line) : Bad("REPORT without an https link");
            case "DONE":
                return arg.Length == 0 ? Bad("DONE without a root") : new(SetupKind.Done, "", arg, -1, 0, line);
            case "LANGUAGE":   // "<code> <name>": a language of a disc with several, before ERROR choose_language (DiscLanguage)
                var c = arg.IndexOf(' ');
                return c <= 0 || c == arg.Length - 1 ? Bad("LANGUAGE without '<code> <name>'") : new(SetupKind.Language, arg[..c], arg[(c + 1)..], -1, 0, line);
            default:
                return Bad("unknown line");
        }
    }
}

// A disc with the game in several languages (HP1Setup: LANGUAGE <code> <name> lines, then ERROR choose_language; the HP3
// EN-DA-NO and PL-CS discs): the launcher asks the player and runs the setup again with --language <code>, on every tab.
// The list's default: the system's language if the disc has it (nb/nn = no; zh-Hant, TW, HK, MO = zh-tw, other zh = zh-cn;
// two of one language: the system's region, GB = uk), else English, else the first. Mirrored by Launcher.swift
// (discLanguageDefault).
public static class DiscLanguage
{
    public const string ErrorKey = "choose_language";

    public static string Default(IReadOnlyList<(string Code, string Name)> langs, string system)
    {
        if (langs.Count == 0) return null;
        var p = (system ?? "").Split('.', '@')[0].Replace('_', '-').ToLowerInvariant().Split('-');
        string lang = p[0] is "nb" or "nn" ? "no" : p[0];
        string region = p.Skip(1).FirstOrDefault(x => x.Length == 2) ?? "";
        static string Lang(string code) => code.Split('-')[0].ToLowerInvariant();
        var same = langs.Where(l => Lang(l.Code) == lang).ToList();
        if (lang == "zh")
        {
            string want = p.Contains("hant") || region is "tw" or "hk" or "mo" ? "zh-tw" : "zh-cn";
            if (same.Any(l => l.Code.Equals(want, StringComparison.OrdinalIgnoreCase))) same = same.Where(l => l.Code.Equals(want, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        string r = region == "gb" ? "uk" : region;
        var pick = same.FirstOrDefault(l => r != "" && l.Code.EndsWith("-" + r, StringComparison.OrdinalIgnoreCase)).Code
            ?? same.FirstOrDefault().Code ?? langs.FirstOrDefault(l => Lang(l.Code) == "en").Code ?? langs[0].Code;
        return pick;
    }

    // The system's UI language: Windows' user UI language, else LC_ALL / LC_MESSAGES / LANG ("da_DK.UTF-8"). The Launcher runs
    // with invariant globalization, so CultureInfo does not know it.
    public static string SystemName()
    {
        if (OperatingSystem.IsWindows())
        {
            var b = new char[85];
            int n = LCIDToLocaleName(GetUserDefaultUILanguage(), b, b.Length, 0);
            return n > 1 ? new string(b, 0, n - 1) : "";
        }
        foreach (var v in new[] { "LC_ALL", "LC_MESSAGES", "LANG" })
            if (Environment.GetEnvironmentVariable(v) is { Length: > 0 } s && s is not ("C" or "POSIX")) return s;
        return "";
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern ushort GetUserDefaultUILanguage();
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int LCIDToLocaleName(uint lcid, char[] name, int size, uint flags);
}

// Steam Deck Game Mode (author 2026-12-12: after Play the game window did not get the focus). gamescope shows and focuses ONE
// window of the running app, picked among all its mapped windows (steamcompmgr pick_primary_focus_and_override: a window Steam
// pinned with GAMESCOPECTRL_BASELAYER_WINDOW first, then by is_focus_priority_greater); the Launcher's window stays mapped and
// stays a candidate for the whole run. While the game runs under gamescope the Launcher unmaps its window, so the game window
// is the app's only candidate; it maps again when the engine exits. Not on Windows/macOS or a Linux desktop: unchanged.
public static class GameModeWindow
{
    // gamescope sets GAMESCOPE_WAYLAND_DISPLAY for the processes it starts (the shortcut and its children).
    public static bool Under(bool linux, Func<string, string> env) => linux && !string.IsNullOrEmpty(env("GAMESCOPE_WAYLAND_DISPLAY"));
    public static Func<bool> Active = () => Under(OperatingSystem.IsLinux(), Environment.GetEnvironmentVariable);   // the headless check sets it
    // The engine's console line once its window is on screen (HPEngineProgram: "[Viewport] WxH ..." after SDL_ShowWindow and the
    // startup mode). Until then the Launcher stays mapped: no frame of the Steam library between Play and the engine's window.
    public static bool GameWindowShown(string line) => line != null && line.StartsWith("[Viewport] ", StringComparison.Ordinal);
}

// What the engine itself said when it stopped with an error: the last line of its console output that names the cause.
// Exit code 5 (mods): its "[Mods] ..." line; 6 (no such start map): its "[Map] ..." line; 4 (no game folder): the InstallRoot message; else the crash line (the run
// log's "[Crash] ...", or the runtime's own "Unhandled exception. ..."). Same rules in Launcher.swift.
public static class EngineError
{
    public static string Pick(IEnumerable<string> lines, int code)
    {
        Func<string, bool> Is(string prefix) => l => l.StartsWith(prefix, StringComparison.Ordinal);
        if (code == 5) return lines.LastOrDefault(Is("[Mods] "));
        if (code == 6) return lines.LastOrDefault(Is("[Map] "));
        // HP3 (Hp3/Hp3Game.cs): its refusals ("[HP3] the port's user ini: ...", code 4) and its stops ("[HP3] STOP ...")
        if (code == 4) return lines.LastOrDefault(l => l.Contains("not a game install") || l.StartsWith("game install not found", StringComparison.Ordinal) || l.StartsWith("[Edition] ", StringComparison.Ordinal) || l.StartsWith("[HP3] ", StringComparison.Ordinal));
        return lines.LastOrDefault(Is("[Crash] ")) ?? lines.LastOrDefault(Is("Unhandled exception. ")) ?? lines.LastOrDefault(Is("[HP3] STOP "));
    }

    // The banner (author 2026-11-17): what happened in plain words, then the engine's line on its own line when there is one.
    // No file path: "Open log" opens the right log (GameScope.LogToOpen).
    // Author 2026-11-20: the only thing the launcher warns about besides a missing file. The game logs "[Overrides] WARNING:
    // <Class.Function> is not in the loaded scripts: ..." when a port script fix finds no target in this copy's scripts.
    // Mirrored by Launcher.overrideWarning (launcher/Launcher.swift).
    public static string OverrideWarning(IEnumerable<string> lines)
    {
        const string prefix = "[Overrides] WARNING: ";
        var miss = lines.Where(l => l.StartsWith(prefix, StringComparison.Ordinal) && l.Contains(" is not in the loaded scripts"))
            .Select(l => l[prefix.Length..].Split(' ')[0]).ToList();
        return miss.Count == 0 ? null : $"{miss.Count} of the port's fixes do not apply to this copy of the game ({string.Join(", ", miss)}), so those parts may not work as intended. The log has the details.";
    }

    // DECISIONS 2026-12-15 "HP3 fonts": the game logs "[Font] WARNING: no <language> font on this computer: ..." when a CJK
    // language's text has no font of this computer to draw with (it draws as boxes). Mirrored by Launcher.fontWarning.
    public static string FontWarning(IEnumerable<string> lines)
    {
        var m = lines.Select(l => System.Text.RegularExpressions.Regex.Match(l, @"^\[Font\] WARNING: no (.+?) font on this computer"))
            .FirstOrDefault(x => x.Success);
        return m == null ? null : $"No {m.Groups[1].Value} font was found on this computer, so the game's {m.Groups[1].Value} text shows as boxes. "
            + "Install a font for it (for example Noto Sans CJK) and start the game again. The log has the details.";
    }

    // The warning banner after a run (every tab): the override miss and the missing font, each on its own line.
    public static string RunWarning(IEnumerable<string> lines)
    {
        var w = new[] { OverrideWarning(lines), FontWarning(lines) }.Where(x => x != null).ToList();
        return w.Count == 0 ? null : string.Join("\n", w);
    }

    public static string Banner(IEnumerable<string> lines, int code) =>
        Tr.F("The game stopped with an error (code %@).", code.ToString()) + (Pick(lines, code) is string l ? "\n" + l.Trim() : "");
}

// HP2 in the launcher, the release switch (author 2026-11-16, release 0.4.0): off = the HP2 tab shown but disabled (no click,
// Ctrl+2 or pad RB selects it; a tooltip) and its saved state (folder, errors) ignored; on =
// the HP2 tab works (a preview build). Build-time: make_launcher.sh passes -p:HPEngineHp2=true when HPENGINE_HP2=1 (assembly
// metadata HPEngineHp2); the release build has none. MIRROR: launcher/Launcher.swift Hp2Release (Info.plist HPEngineHp2),
// compared by launcher/test_update.sh (--game-scope).
public static class Hp2Release
{
    public static bool Available = typeof(Hp2Release).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Any(m => m.Key == "HPEngineHp2" && m.Value == "true");
    public const string SoonTip = "Harry Potter 2 is not in this build.";
    // The tab's tooltip (null: none).
    public static string Tip(bool available) => available ? null : SoonTip;
}

// HP3 in the launcher (author 2026-12-13), the release switch as Hp2Release: off (the release build, 1.2.2) = the HP3 tab as a
// teaser: its title and "Not in this build"; nothing to set up, play or remove, no Menu items of its own, a
// neutral status; on (1.3.0: make_launcher.sh -p:HPEngineHp3=true, assembly metadata HPEngineHp3) = the working HP3 tab (Hp3Scope, MainWindow.Hp3.cs).
// MIRROR: launcher/Launcher.swift Hp3Release (Info.plist HPEngineHp3).
public static class Hp3Release
{
    public static bool Available = typeof(Hp3Release).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Any(m => m.Key == "HPEngineHp3" && m.Value == "true");
    public const string Title = Hp3Scope.Title;
}

// The HP3 tab's game (MIRROR: launcher/Launcher.swift Hp3Scope; launcher/test_update.sh compares --hp3-scope). As HP2's: a copy
// HP1Setup --game hp3 installs (DataDir.Hp3: <HP3Data>/game or the chosen install location; the tab's setup view), else an
// installed HP3 folder the player chose (Menu "Change game folder…"), kept in hp3-root.txt beside the HP1 data directory (as
// HP2's hp2-root.txt) and never written. Its settings and logs: <HP3Data>/HPEngineData beside the HP1 data directory (the
// engine's --hp3-data: run_*.log in its logs/); the launcher's console capture HPEngine-HP3.log.
// Per game (author 2026-11-16): what one game's run writes and shows belongs to that game's tab. MIRROR: launcher/Launcher.swift
// GameScope; launcher/test_update.sh compares the answers (--game-scope).
public static class GameScope
{
    // The error banner of the selected tab: the launcher's own error (its update, its location) on both tabs, else that game's.
    public static string Error(bool hp2Tab, string hp1, string hp2, string launcher) => launcher ?? (hp2Tab ? hp2 : hp1);
    // The folder HPEngine writes for the game's run (settings overlay, logs/): HP1 <game>/HPEngineData; HP2 <HP2Data>/HPEngineData
    // beside the port's HP2 save dir <HP2Data>/Save (the engine's InstallRoot.Hp2DataDir of --hp2-savedir).
    public static string DataDir(string hp1Game, bool hp2) =>
        hp2 ? Path.Combine(Path.GetDirectoryName(Hp2FrontEnd.SaveDir(hp1Game)), "HPEngineData") : Path.Combine(hp1Game, "HPEngineData");
    public static string LogsDir(string hp1Game, bool hp2) => Path.Combine(DataDir(hp1Game, hp2), "logs");
    // The launcher's capture of a run's console output: HP1's file, HP2's beside it with "-HP2" (HPEngine.log, HPEngine-HP2.log).
    public static string ConsoleLog(string hp1Log, bool hp2) => hp2 ? hp1Log[..^4] + "-HP2.log" : hp1Log;
    // The banner's × (author 2026-11-17): clears the error it shows — the launcher's own when that is shown, else the selected
    // tab's game error; the other game's stays. A new error shows the banner again.
    public static (string Hp1, string Hp2, string Launcher) Dismiss(bool hp2Tab, string hp1, string hp2, string launcher) =>
        launcher != null ? (hp1, hp2, null) : hp2Tab ? (hp1, null, null) : (null, hp2, null);
    // "Open log" of a failed run (author 2026-11-17): the run journal that run wrote (HPEngineProgram: logs/run_<yyyyMMdd_HHmmss>.log;
    // holds the [Crash] trace) = the newest run_*.log that was not there when the run started (`before`: RunLogs just before the
    // start; no clock or file-time compare, so a run in the same second as the previous one's journal is not confused with it);
    // none (codes 4/5/6 stop before the journal starts) → the console capture; neither → the game's logs folder.
    public static string[] RunLogs(string logsDir) => RunJournal.Names(logsDir);
    public static string RunLog(IEnumerable<string> now, IEnumerable<string> before) =>
        RunJournal.Newest(now.Except(before ?? Array.Empty<string>(), StringComparer.Ordinal));
    public static string LogToOpen(string logsDir, string console, IEnumerable<string> before) =>
        RunLog(RunLogs(logsDir), before) is string run ? Path.Combine(logsDir, run) : File.Exists(console) ? console : logsDir;
}

// "Reset Gamepad Bindings". PAD RESET RULE (the same text in HP1.Core UEInput.Gamepad.cs and launcher/Launcher.swift
// padRebound; the launchers edit the files, the engine only reads them): the engine's saved overlay lives in
// <game>/HPEngineData — DefUser.ini for the User scope, Default.ini for the System scope. "Never rebound" = in DefUser.ini no
// line of [Engine.Input] whose key starts with "Joy" (any case), and in Default.ini no GamepadBindingsSaved line in
// [HPEngine]. Reset deletes exactly those lines and nothing else (bytes of every other line kept): the game's own
// DefUser.ini (every Joy* line empty) shows through again and the engine's default pad bindings apply.
public static class PadReset
{
    static readonly (string File, string Section, Func<string, bool> Key)[] Rules =
    {
        ("DefUser.ini", "Engine.Input", k => k.StartsWith("Joy", StringComparison.OrdinalIgnoreCase)),
        ("Default.ini", "HPEngine", k => k.Equals("GamepadBindingsSaved", StringComparison.OrdinalIgnoreCase)),
    };

    // The text without the section's lines whose key matches; removed = how many went.
    public static string Drop(string text, string section, Func<string, bool> key, out int removed)
    {
        var kept = new List<string>(); var inside = false; removed = 0;
        foreach (var l in text.Split('\n'))
        {
            if (ModsIni.Section(l, out var s)) inside = s.Equals(section, StringComparison.OrdinalIgnoreCase);
            else if (inside && l.IndexOf('=') is var eq && eq > 0 && key(l[..eq].Trim())) { removed++; continue; }
            kept.Add(l);
        }
        return string.Join('\n', kept);
    }

    // Lines a reset would remove (0 = nothing was rebound; the menu item stays enabled, author 2026-11-20). reset: also write the files back.
    public static int Rebound(string gameDir, bool reset = false)
    {
        var n = 0;
        foreach (var (file, section, key) in Rules)
        {
            var path = Path.Combine(gameDir, "HPEngineData", file);
            if (!File.Exists(path)) continue;
            var text = Drop(File.ReadAllText(path, Encoding.Latin1), section, key, out var removed);   // Latin1: every byte kept
            n += removed;
            if (reset && removed > 0) File.WriteAllText(path, text, Encoding.Latin1);
        }
        return n;
    }
}

public enum Os { Windows, Linux, MacOS }

public static class DataDir
{
    public static Os Current => OperatingSystem.IsWindows() ? Os.Windows : OperatingSystem.IsMacOS() ? Os.MacOS : Os.Linux;

    // The install root (game data, Save/, HPEngineData/): <data>/HPEngine/game. No admin rights needed anywhere.
    // Windows %LOCALAPPDATA%; Linux $XDG_DATA_HOME if set to an absolute path (XDG spec), else ~/.local/share;
    // macOS as Launcher.swift (the engine's own Mac launcher; here only so the tests can name all three).
    public static string Game(Os os, Func<string, string> env, string home)
    {
        string baseDir;
        switch (os)
        {
            case Os.Windows:
                var la = env("LOCALAPPDATA");
                baseDir = string.IsNullOrEmpty(la) ? Path.Combine(home, "AppData", "Local") : la; break;
            case Os.MacOS:
                baseDir = Path.Combine(home, "Library", "Application Support"); break;
            default:
                var x = env("XDG_DATA_HOME");
                baseDir = !string.IsNullOrEmpty(x) && Path.IsPathRooted(x) ? x : Path.Combine(home, ".local", "share"); break;
        }
        return Path.Combine(baseDir, "HPEngine", "game");
    }

    // Where HP1 is installed (issue #17, "Install location…"): the folder the player chose, kept in <data>/HPEngine/hp1-dir.txt
    // beside hp2-root.txt; none (or not an absolute path): the data directory's game/ above. HP2's data and the console log stay
    // under <data>/HPEngine. HP1Setup refuses a chosen folder that holds anything it did not install (dest_not_ours).
    // HP2's install root the same way: hp2-dir.txt, else <HP2Data>/game; HP2's saves and settings stay in <HP2Data> (the
    // engine finds them from --hp2-savedir, not from the root), so a chosen folder needs no migration.
    // MIRROR: launcher/Launcher.swift chosenGameURL, hp2GameURL.
    public static string Hp1File(string dataGame) => Beside(dataGame, "hp1-dir.txt");
    public static string Hp2File(string dataGame) => Beside(dataGame, "hp2-dir.txt");
    // HP3's install root the same way: hp3-dir.txt, else <HP3Data>/game beside HP3's saves and settings (Hp3Scope.DataDir).
    public static string Hp3File(string dataGame) => Beside(dataGame, "hp3-dir.txt");
    static string Beside(string dataGame, string name) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataGame)), name);
    public static string Hp1(string dataGame) => Chosen(Hp1File(dataGame), dataGame);
    public static string Hp2(string dataGame) => Chosen(Hp2File(dataGame), Path.Combine(Path.GetDirectoryName(Hp2FrontEnd.SaveDir(dataGame)), "game"));
    public static string Hp3(string dataGame) => Chosen(Hp3File(dataGame), Path.Combine(Hp3Scope.Data(dataGame), "game"));
    // A folder inside the data folder is kept as "./<relative>" (it moves with the data folder, and a portable folder names
    // nothing absolute): HPEngine.Packaging.DataLocation.ReadDir / DirText.
    static string Chosen(string file, string fallback) => HPEngine.Packaging.DataLocation.ReadDir(file, Path.GetDirectoryName(file), fallback);
    public static void SetHp1(string dataGame, string dir) => Save(Hp1File(dataGame), dir);
    public static void SetHp2(string dataGame, string dir) => Save(Hp2File(dataGame), dir);
    public static void SetHp3(string dataGame, string dir) => Save(Hp3File(dataGame), dir);
    static void Save(string file, string dir)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, HPEngine.Packaging.DataLocation.DirText(dir, Path.GetDirectoryName(file)));
    }

    // The release archive unpacked INTO the player's game folder: the Launcher sits next to System/ and Maps/, and that
    // game is the one to run (the engine beside it picks the same folder: InstallRoot.Resolve, the executable's parent).
    // A game by the engine's own rule (InstallRoot.Missing). Not when that folder is the Launcher's data directory
    // itself: that copy is the Launcher's, installed and removed by it.
    // ...and only an HP1 install (System/HPBase.u): an HP2 folder is HP2's own game (OwnHp2), never HP1's (issue #17, 2026-12-13:
    // the Launcher unpacked into an HP2 folder made the HP1 tab start HP2).
    public static bool OwnGame(string launcherDir, string dataGame) =>
        HPEngine.Packaging.InstallRoot.IsHp1(launcherDir)
        && !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(launcherDir)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataGame)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    // The Launcher was unpacked into the player's own HP2 folder (InstallRoot.IsHp2): the HP2 tab plays that copy in place.
    public static bool OwnHp2(string launcherDir) => HPEngine.Packaging.InstallRoot.IsHp2(launcherDir);
}

// Removing the installed game (<data>/game). keep: everything except Save/, HPEngineData/ and Mods/ goes; all: the whole root.
// The marker goes first (an interrupted removal reads as "not installed", never as a broken install). Links are deleted as
// links, never followed (HPEngineData/modroot holds links to the mods). `dispose` replaces the final delete (Windows: Recycle Bin).
public static class GameRemoval
{
    public static readonly string[] Kept = { "Save", "HPEngineData", "Mods" };

    static bool IsLink(string p) => (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0;

    static void DeleteLink(string p) { if (Directory.Exists(p)) Directory.Delete(p, false); else File.Delete(p); }

    // Deletes `path` without following links; linksOnly: only the links below it are deleted (before a Recycle Bin move).
    public static void Walk(string path, bool linksOnly)
    {
        if (IsLink(path)) { DeleteLink(path); return; }
        if (Directory.Exists(path))
        {
            foreach (var e in Directory.EnumerateFileSystemEntries(path).ToList()) Walk(e, linksOnly);
            if (!linksOnly) Directory.Delete(path, false);
        }
        else if (!linksOnly) { HPEngine.Packaging.InstallRoot.MakeWritable(path); File.Delete(path); }   // Windows refuses a read-only file (issue #19)
    }

    // afterMarker: a test hook called once the marker is gone (an exception there simulates a failed removal).
    public static void Remove(string root, bool all, Action<string> dispose = null, Action afterMarker = null)
    {
        if (!Directory.Exists(root)) return;
        foreach (var m in new[] { ".hp1-installed", ".hp1-installing" }) File.Delete(Path.Combine(root, m));
        afterMarker?.Invoke();
        void Dispose(string p)
        {
            if (dispose == null) { Walk(p, false); return; }
            Walk(p, true); dispose(p);
        }
        if (all) { Dispose(root); return; }
        foreach (var e in Directory.EnumerateFileSystemEntries(root).ToList().Where(e => !Kept.Contains(Path.GetFileName(e), StringComparer.OrdinalIgnoreCase)))
            Dispose(e);
    }
}

// The Options pages of HP2's front-end dialog (Config: Video / Sound / Joystick). The launcher has no Options page (author
// 2026-11-16: these settings live in the game's own menu). Kept only for their checks: ReadSound / WriteSound are judged
// against Game.exe by tools/hp2/frontend_judge.sh (soundinit / soundok) and, with ReadVideo / WriteVideo, pin the macOS
// mirror in launcher/test_update.sh (--hp2-frontend); delete them together with those cases.
public static class Hp2Options
{
    public const string Engine = "Engine.GameEngine", Audio = "ALAudio.ALAudioSubsystem";
    public sealed record Sound(bool NoSound, int SoundPos, int MusicPos);

    // Original: not exported: FUN_10919e40 (WFrontEndPageConfigSound::OnInitDialog) [HP2 Game.exe 0x10919e40]:
    // "Disable all sound" checked unless appStricmp(GConfig [Engine.GameEngine] UseSound, "True") == 0 (a missing key
    // reads ""); each slider (range 0..100) SetPos(ftol(appAtof(volume) * 100.0f)) — appAtof leaves atof's double on
    // the FPU, the product is truncated (disasm 0x1091a204..0x1091a213: "0.29" -> 28).
    public static Sound ReadSound(Func<string, string, string> get) => new(
        !string.Equals(get(Engine, "UseSound") ?? "", "True", StringComparison.OrdinalIgnoreCase),
        Pos(get(Audio, "SoundVolume")), Pos(get(Audio, "MusicVolume")));

    // msvcrt _ftol: truncation to 64 bits, the low 32 kept; out of range (or NaN) the integer indefinite (low half 0).
    static int Pos(string v)
    {
        double x = Atof(v ?? "") * 100.0;
        return double.IsNaN(x) || Math.Abs(x) >= 9.2233720368547758e18 ? 0 : unchecked((int)(long)Math.Truncate(x));
    }

    // atof: leading white space, then the longest decimal prefix (sign, digits, point, exponent); none -> 0.
    public static double Atof(string s)
    {
        var m = System.Text.RegularExpressions.Regex.Match(s, @"^[ \t\n\r\f\v]*([+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?)");
        return m.Success ? double.Parse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture) : 0.0;
    }

    // Original: not exported: FUN_1091a950 (WFrontEndPageConfigSound OK) [HP2 Game.exe 0x1091a950]: UseSound "False"
    // when BM_GETCHECK == 1 else "True", then each volume appSprintf("%f", GetPos / 100.0f), in this order; then
    // GConfig->Flush.
    public static List<(string Section, string Key, string Value)> WriteSound(int check, int soundPos, int musicPos) => new()
    {
        (Engine, "UseSound", check == 1 ? "False" : "True"),
        (Audio, "SoundVolume", (soundPos / 100.0).ToString("F6", CultureInfo.InvariantCulture)),
        (Audio, "MusicVolume", (musicPos / 100.0).ToString("F6", CultureInfo.InvariantCulture)),
    };

    // NOT ORIGINAL (DECISIONS 2026-11-16, Video page, coordinator): the original's Video page [HP2 Game.exe init 0x10916810,
    // OK 0x109187a0] chooses Direct3D / Software devices HPEngine does not have; this page shows HPEngine's own window
    // settings instead, the keys its window opens with (UEViewportStartup): [WinDrv.WindowsClient] StartupFullscreen and
    // WindowedViewportX/Y (fullscreen is always the desktop's size). Read as the engine does: "True" / "1" (any case,
    // trimmed) is on; a size is a positive integer, else 0 (shown as the field's minimum).
    public const string Client = "WinDrv.WindowsClient";
    public sealed record Video(bool Fullscreen, int Width, int Height);
    public static Video ReadVideo(Func<string, string, string> get) => new(
        (get(Client, "StartupFullscreen") ?? "").Trim() is var f && (f.Equals("True", StringComparison.OrdinalIgnoreCase) || f == "1"),
        Size(get(Client, "WindowedViewportX")), Size(get(Client, "WindowedViewportY")));
    static int Size(string v) => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > 0 ? n : 0;
    public static List<(string Section, string Key, string Value)> WriteVideo(bool fullscreen, int width, int height) => new()
    {
        (Client, "StartupFullscreen", fullscreen ? "True" : "False"),
        (Client, "WindowedViewportX", width.ToString(CultureInfo.InvariantCulture)),
        (Client, "WindowedViewportY", height.ToString(CultureInfo.InvariantCulture)),
    };
}

// The data folder and portable mode (issue #28; the owner of the rules: hpengine/packaging/DataLocation.cs): what the
// Launcher says about them. MIRROR: launcher/Launcher.swift DataTexts (launcher/test_update.sh compares --data-texts).
public static class DataTexts
{
    // "3.4 GB" from 1 GB up, else whole MB (at least 1): the same text on every system and in every language.
    public static string Size(long bytes) => bytes >= 1L << 30
        ? (bytes / (double)(1L << 30)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB"
        : Math.Max(1, bytes >> 20) + " MB";

    // The Settings row's value and the Location card's sentence above the path.
    public static string Mode(HPEngine.Packaging.DataMode m) => m == HPEngine.Packaging.DataMode.Portable ? "Portable" : m == HPEngine.Packaging.DataMode.Custom ? "Custom" : "Default";
    public static string Where(HPEngine.Packaging.DataMode m) => m == HPEngine.Packaging.DataMode.Portable ? "Games, saves and settings are kept next to the launcher:"
        : m == HPEngine.Packaging.DataMode.Custom ? "Games, saves and settings are kept in the folder you chose:" : "Games, saves and settings are kept in your user folder:";

    // launcher/test_update.sh --data-texts (launcher/Launcher.swift DataTexts.dump prints the same lines), in English.
    public static IEnumerable<string> Dump()
    {
        foreach (long b in new[] { 0, 1, 1048575, 1048576, 123456789, 1073741823, 1073741824, 3865470566, 1099511627776 }) yield return $"size {b}\t{Size(b)}";
        foreach (var m in new[] { HPEngine.Packaging.DataMode.Default, HPEngine.Packaging.DataMode.Custom, HPEngine.Packaging.DataMode.Portable })
            yield return $"mode {m.ToString().ToLowerInvariant()}\t{Mode(m)}\t{Where(m)}";
        foreach (var (code, detail) in new (string, string)[] { ("no_space", "4000000000\t1000000"), ("read_only", null), ("inside_original", null), ("inside_app", null), ("not_empty", null),
            ("nested", null), ("translocated", null), ("game_running", null), ("link", null), ("verify", null), ("copy", "disk unplugged"), ("copy", null) })
            yield return $"error {code}\t" + Error(code, "/Volumes/USB/Data", detail, "/Profile/Application Support/HPEngine");
        yield return "adopt\t" + Adopt("/Volumes/USB/Data", "/Profile/Application Support/HPEngine", null, null);
        yield return "adopt older\t" + Adopt("/Volumes/USB/Data", "/Profile/Application Support/HPEngine", "2026-12-20 18:05", "2026-12-24 21:40");
        yield return "interrupted\t" + Interrupted("/Volumes/USB/Data", 123456789, "/Profile/Application Support/HPEngine").Replace("\n", "\\n");
    }

    // At start, when a move into a chosen folder was killed and its unfinished copy is still there (DataLocation.Interrupted):
    // the question's text; its buttons are Move Again, Remove Copy and Cancel (asked again at the next start).
    public static string Interrupted(string to, long bytes, string from) =>
        Tr.F("The move of your data to %@ was interrupted, and an unfinished copy (%@) was left there. Nothing was lost: HPEngine still uses %@.\n\nMove Again removes the unfinished copy and moves your data from the start. Remove Copy only removes the unfinished copy.", to, Size(bytes), from);

    // The question before a folder that already holds HPEngine data is used as it is. toDate, fromDate: when that data and
    // the data in use were last changed (DataLocation.DateText), given only when the folder's data is the older one
    // (DataPlan.Older) — it may be the copy a killed move left, and using it shows older saves.
    public static string Adopt(string to, string from, string toDate, string fromDate) => toDate == null
        ? Tr.F("%@ already holds HPEngine data. HPEngine will use it as it is. Your current data stays in %@. The launcher restarts afterwards.", to, from)
        : Tr.F("%@ already holds HPEngine data, last changed %@. Your current data in %@ is newer (last changed %@). If you use this folder, you will see the older saves and settings; your current data stays where it is. The launcher restarts afterwards.", to, toDate, from, fromDate);

    // A refused or failed change (DataLocationException's code, path, detail) in the player's words; from: the folder in use.
    public static string Error(string code, string path, string detail, string from)
    {
        switch (code)
        {
            case "no_space":
                var n = (detail ?? "").Split('\t');
                return Tr.F("Not enough free space for %@: %@ needed, %@ free.", path, Size(n.Length > 0 && long.TryParse(n[0], out var need) ? need : 0), Size(n.Length > 1 && long.TryParse(n[1], out var free) ? free : 0));
            case "read_only": return Tr.F("HPEngine can't write to %@. Choose a folder you can change.", path);
            case "inside_original": return Tr.F("%@ is inside a game folder. HPEngine keeps its data out of game folders. Choose another folder.", path);
            case "inside_app": return Tr.F("%@ is inside HPEngine's own program files, which an update replaces. Choose another folder.", path);
            case "not_empty": return Tr.F("%@ already has other files in it. Choose an empty folder.", path);
            case "nested": return Tr.T("The new folder can't be inside the current data folder or contain it. Choose another folder.");
            case "translocated": return Tr.T("macOS is running HPEngine from a temporary place because it was opened straight from the download. In Finder, move HPEngine to another folder, open it from there, then turn on portable mode.");
            case "game_running": return Tr.F("A game is running from %@. Quit the game, then try again.", path);
            case "link": return Tr.F("%@ can't hold the links your Mods folder uses. Your data was not moved.", path);
            case "verify": return Tr.F("The move stopped: %@. Nothing was lost: your data is still in %@.", Tr.T("a copied file did not match its original"), from);
            default: return Tr.F("The move stopped: %@. Nothing was lost: your data is still in %@.", string.IsNullOrEmpty(detail) ? code : detail, from);
        }
    }
}
