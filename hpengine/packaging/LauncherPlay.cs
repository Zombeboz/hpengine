// The launcher's logic that the phone's start screen needs too (hpengine/MobileShell.cs; DECISIONS 2026-12-28 "Phones: an
// in-engine start screen"): each game's Play arguments, HP2's front end, HP3's folders, the gamepad table, the HP1 titles. One body for the
// launcher (launcher/Desktop links this file; its Logic.cs keeps the rest of these partial classes) and the engine.
using System.Globalization;

namespace HPEngine.Launcher;

// The launcher's gamepad (proposal §6), the ONE answer of both launchers: launcher/Launcher.swift PadMap mirrors it and
// launcher/test_update.sh compares the two tables (--pad-map). Buttons in SDL_GamepadButton numbers (Sdl.cs reads them;
// the macOS Launcher maps GameController's buttons onto the same numbers). popup: a menu, a drop-down list or a dialog is
// open and takes the pad; hp2: the HP2 tab is selected.
public enum PadAction { None, Activate, Escape, Back, Hp1, Hp2, Menu, Play, KeyUp, KeyDown, Previous, Next }
public static class PadMap
{
    public const int A = 0, B = 1, Y = 3, Start = 6, LB = 9, RB = 10, Up = 11, Down = 12, Left = 13, Right = 14;

    public static PadAction For(int button, bool popup, bool hp2) => button switch
    {
        A => PadAction.Activate,
        B => popup ? PadAction.Escape : PadAction.Back,
        LB => popup || !hp2 ? PadAction.None : PadAction.Hp1,
        RB => popup || hp2 ? PadAction.None : PadAction.Hp2,
        Start => popup ? PadAction.None : PadAction.Menu,
        Y => popup || hp2 ? PadAction.None : PadAction.Play,
        Up or Left => popup ? PadAction.KeyUp : PadAction.Previous,
        Down or Right => popup ? PadAction.KeyDown : PadAction.Next,
        _ => PadAction.None,
    };

    // The left stick past half way (16000 of SDL's 32767) as d-pad bits; x right, y down, each -1..1.
    public static uint Stick(double x, double y)
    {
        const double half = 16000 / 32767.0;
        uint bits = 0;
        if (y < -half) bits |= 1u << Up; if (y > half) bits |= 1u << Down;
        if (x < -half) bits |= 1u << Left; if (x > half) bits |= 1u << Right;
        return bits;
    }

    // The buttons pressed since the last poll, in button order (one action per press).
    public static IEnumerable<int> Pressed(uint now, uint last)
    {
        for (int b = 0; b <= Right; b++) if ((now & ~last & (1u << b)) != 0) yield return b;
    }
}

// The game's title by installed edition (HP1Setup's EDITION text "<name>: <tier>", kept in the marker; names: HP1Setup Program.cs
// Editions and its unlisted-set names), by the DLL set the name stands for (UEEdition.Sets): US 1.53 and the two re-releases on
// its DLLs (City, Modded) are "Sorcerer's Stone", UK 1.1 "Philosopher's Stone"; the Russian EA release keeps the title the Launcher
// always showed (Philosopher's), and so do EA's EN-FR-NL / JA / KO discs of that build ("EA"). A game not identified (nothing installed, a game folder without the Launcher's marker, a
// "Modified release" or "Unknown release", whose text does not say which DLL set it has): the neutral "Harry Potter".
// Same in Launcher.swift gameTitle.
public static class GameTitle
{
    public const string Neutral = "Harry Potter", Philosopher = "Harry Potter and the Philosopher's Stone", Sorcerer = "Harry Potter and the Sorcerer's Stone";
    public static string For(string edition) => edition == null ? Neutral : edition.Split(": ")[0] switch
    {
        "US 1.53" or "City re-release" or "Modded re-release" => Sorcerer,
        "UK 1.1" or "RU EA" or "EA" => Philosopher,
        _ => Neutral,
    };
}

public static partial class StartMap
{
    // The engine's arguments for Play; map null: the normal start (no --map).
    // --launched-by-launcher: the engine shows no error dialog of its own, the Launcher does (hpengine/packaging/FatalDialog.cs).
    public static List<string> PlayArgs(string gameDir, string map)
    {
        var a = new List<string> { "--root", gameDir, "--launched-by-launcher" };
        if (map != null) { a.Add("--map"); a.Add(map); }
        return a;
    }
}

// The engine's run journals (HPEngineProgram.StartRunLog: <data>/HPEngineData/logs/run_<yyyyMMdd_HHmmss>.log): their
// names, so the newest is the last in name order. The launcher's "Open log" and the phones' "Share log".
public static class RunJournal
{
    public static bool Is(string name) => name.StartsWith("run_", StringComparison.Ordinal) && name.EndsWith(".log", StringComparison.Ordinal);
    public static string[] Names(string logsDir) =>
        Directory.Exists(logsDir) ? Directory.GetFiles(logsDir).Select(Path.GetFileName).Where(Is).ToArray() : Array.Empty<string>();
    public static string Newest(IEnumerable<string> names) => names.Where(Is).OrderBy(n => n, StringComparer.Ordinal).LastOrDefault();
}

public static class Hp3Scope
{
    public const string Title = "Harry Potter and the Prisoner of Azkaban";
    static string Beside(string hp1Game) => Path.GetDirectoryName(Path.GetFullPath(hp1Game)) ?? hp1Game;
    public static string RootFile(string hp1Game) => Path.Combine(Beside(hp1Game), "hp3-root.txt");
    public static string Data(string hp1Game) => Path.Combine(Beside(hp1Game), "HP3Data");
    public static string DataDir(string hp1Game) => Path.Combine(Data(hp1Game), "HPEngineData");
    public static string LogsDir(string hp1Game) => Path.Combine(DataDir(hp1Game), "logs");
    public static string SaveDir(string hp1Game) => Path.Combine(DataDir(hp1Game), "Save");   // the engine's HP3 saves (beside its User.ini)
    public static string ConsoleLog(string hp1Log) => hp1Log[..^4] + "-HP3.log";
    // null: an installed HP3 the engine starts (the engine's own check, InstallRoot: System/ and Maps/, here in any case); else why not.
    public static string Why(string r) =>
        string.IsNullOrEmpty(r) ? "no folder" : HPEngine.Packaging.InstallRoot.Missing(r) is string why ? why
        : HPEngine.Packaging.InstallRoot.IsHp3(r) ? null : $"no System/{HPEngine.Packaging.InstallRoot.Hp3Marker}";
    // The chosen folder while it is still an HP3 install; else null (the tab shows "Choose game folder…").
    public static string Root(string hp1Game)
    {
        try { var f = RootFile(hp1Game); var r = File.Exists(f) ? File.ReadAllText(f).Trim() : null; return Why(r) == null ? r : null; }
        catch (IOException) { return null; }
    }
    // The banner on the HP3 tab: the launcher's own error, else HP3's; the × clears the one shown.
    public static string Error(string hp3, string launcher) => launcher ?? hp3;
    public static (string Hp3, string Launcher) Dismiss(string hp3, string launcher) => launcher != null ? (hp3, null) : (null, null);
    public static List<string> PlayArgs(string root, string hp1Game) => new() { "--root", root, "--launched-by-launcher", "--hp3-data", Data(hp1Game) };
}

// HP2's front end: the native dialog HP2's Game.exe shows before the engine boots (pages Main Menu / New Game / Load Game
// / Options; Window.dll WFrontEndDialog). Its page flow is ported here; the launcher's HP2 tab draws it in the launcher's
// own look ("not original", DECISIONS "HP2 main menu in the launcher"). Judge: tools/hp2/frontend_judge.py runs the
// Game.exe bodies under unicorn against this class (Desktop.Tests --hp2-frontend). Paths are the original's strings
// (Core's FString operator*, '\' separators); Files maps them onto the install.
public static class Hp2FrontEnd
{
    public const string Title = "Harry Potter and the Chamber of Secrets";
    public const int Slots = 6;                     // OnInitDialog's loop: slots 1..6 [HP2 Game.exe 0x109117f1, cmp 7]

    // The file system the dialog touches (GFileManager): FileSize (-1 missing), Delete, MakeDirectory, FindFiles (files only).
    public interface IFiles
    {
        long FileSize(string path);
        void Delete(string path);
        void MakeDirectory(string path);
        List<string> FindFiles(string pattern);
        void DeleteCache(string dir);   // not original: the port's <slot>/cache folder (Clear)
    }

    // The slot's save file. The original's is Save0.usa (the judge's cases); the port's is save0.hp1sav (the saves line's
    // format, decided 2026-11-16: slot n holds save0.hp1sav, Save0.bmp, <Map>_pa.usa, cache/), "used" iff >= 1 byte as
    // the original's test. Not original: the name only; the rule is the original's.
    public const string OriginalSave = "Save0.usa", PortSave = "save0.hp1sav";

    // FString::operator*(const TCHAR*) of HP2 Core: a '\' between the parts unless the left part is empty or ends with '\'
    // ('/' gets one too; frontend_judge scan cases "../Save/", "..\Save\", "").
    public static string Join(string a, string b) => a.Length == 0 || a[^1] == '\\' ? a + b : a + "\\" + b;

    // Slot n's directory: GSys->SavePath * "Slot" + appSprintf("%d", n) [HP2 Game.exe 0x109117ff..0x1091184f].
    public static string SlotDir(string savePath, int n) => Join(savePath, "Slot") + n.ToString(CultureInfo.InvariantCulture);

    public sealed record Slot(int N, string Dir, bool Used, string Thumb);

    // Original: not exported: FUN_10911320 (WFrontEndDialog::OnInitDialog of HP2's Game.exe) [HP2 Game.exe 0x10911320],
    // its slot loop 0x109117f1..0x10911b5e: MakeDirectory(dir); used = FileSize(dir * "Save0.usa") >= 1; a used slot's
    // button shows dir * "Save0.bmp", an unused one is cleared (Clear).
    public static List<Slot> Scan(string savePath, IFiles fs, string saveFile = OriginalSave)
    {
        var slots = new List<Slot>();
        for (int n = 1; n <= Slots; n++)
        {
            string dir = SlotDir(savePath, n);
            fs.MakeDirectory(dir);
            bool used = fs.FileSize(Join(dir, saveFile)) >= 1;
            if (!used) Clear(dir, fs);
            slots.Add(new Slot(n, dir, used, used ? Join(dir, "Save0.bmp") : null));
        }
        return slots;
    }

    // Original: not exported: FUN_109124f0 (clear a slot) [HP2 Game.exe 0x109124f0]: a non-empty directory's files
    // (FindFiles(dir * "*.*", files, no directories)) are deleted, but a zero-length one (`FileSize != 0`), then the slot is
    // unused. Not original: then the port's cache folder of the slot goes too (the original has none; saves line
    // 2026-11-16: clearing slot n deletes its save0.hp1sav, Save0.bmp, <Map>_pa.usa and cache/).
    public static void Clear(string dir, IFiles fs)
    {
        if (dir.Length == 0) return;
        foreach (var f in fs.FindFiles(Join(dir, "*.*")))
            if (fs.FileSize(Join(dir, f)) != 0) fs.Delete(Join(dir, f));
        fs.DeleteCache(dir);
    }

    public enum Launch { NewGame = 1, LoadGame = 2 }   // [FrontEnd] LaunchCode "1" / "2"

    // Original: not exported: the six New Game slot buttons [HP2 Game.exe 0x10913c10, 0x10913d70, 0x10913ed0, 0x10914030,
    // 0x10914190, 0x109142f0] (WFrontEndPageNewGame's delegates): a used slot asks MessageBoxW(MB_YESNO,
    // Select_Game_0001, Select_Game_0002) and IDNO does nothing; otherwise the slot is cleared and the dialog ends with
    // LaunchCode 1, UseSaveSlot n. Returns false when nothing happens.
    public static bool AsksToReplace(Slot slot) => slot.Used;
    public static bool NewGame(Slot slot, Func<bool> confirmReplace, IFiles fs)
    {
        if (AsksToReplace(slot) && !confirmReplace()) return false;
        Clear(slot.Dir, fs);
        return true;
    }

    // Original: not exported: the six Load Game slot buttons [HP2 Game.exe 0x10915370, 0x10915450, 0x10915530, 0x10915610,
    // 0x109156f0, 0x109157d0]: an unused slot does nothing; a used one ends the dialog with LaunchCode 2, UseSaveSlot n.
    public static bool LoadGame(Slot slot) => slot.Used;

    // What WinMain runs after the dialog for LaunchCode 1 / 2 (disasm 0x1090de16..0x1090df71) with UseSaveSlot (the slot as
    // "%d"): a new Game.exe process with these parameters; cmdline is the menu process's own appCmdLine().
    // Original: not exported: FUN_10902ba0 (New Game) [HP2 Game.exe 0x10902ba0]: "PrivetDr.unr " + " -SAVESLOT=%s" + cmdline.
    // Original: not exported: FUN_10903290 (Load Game) [HP2 Game.exe 0x10903290]: cmdline + " -LOADGAME=0 " + " -SAVESLOT=%s".
    public static string CommandLine(Launch what, int slot, string cmdline)
    {
        string s = " -SAVESLOT=" + slot.ToString(CultureInfo.InvariantCulture);
        return what == Launch.NewGame ? "PrivetDr.unr " + s + cmdline : cmdline + " -LOADGAME=0 " + s;
    }

    // A slot button's text: appSprintf("%d - %s", n, Localize(<page>, IDC_SlotEmpty | IDC_SlotUsed, "Startup"))
    // [HP2 Game.exe 0x109136b0 New Game, 0x10914ce0 Load Game].
    public static string Label(Slot slot, string empty, string used) => $"{slot.N} - {(slot.Used ? used : empty)}";

    // The port's HP2 save directory (D-01: the port keeps its own saves; the install's Save folder holds the player's real
    // HP2 saves and is never read or changed): beside the HP1 data directory, a parameter until the saves line fixes it.
    // The menu's SavePath maps onto it: slot n is <save dir>/Slot<n> (Scan with SavePath "").
    public static string SaveDir(string hp1DataDir) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(hp1DataDir)) ?? hp1DataDir, "HP2Data", "Save");

    // The menu's files under one directory: an original path ('\' or '/') is relative to it; a path that resolves outside
    // it is refused (nothing outside the port's save directory is read, made or deleted).
    public sealed class Files : IFiles
    {
        readonly string root;
        public Files(string dir) { root = Path.GetFullPath(dir); }
        public string Host(string p)
        {
            var h = Path.GetFullPath(Path.Combine(root, p.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar)));
            return h == root || h.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? h : throw new UnauthorizedAccessException("outside the HP2 save directory: " + p);
        }
        public long FileSize(string p) { try { var f = new FileInfo(Host(p)); return f.Exists ? f.Length : -1; } catch (UnauthorizedAccessException) { return -1; } }
        public void Delete(string p) { try { File.Delete(Host(p)); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        public void DeleteCache(string dir) { try { var c = Host(Join(dir, "cache")); if (Directory.Exists(c)) Directory.Delete(c, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        public void MakeDirectory(string p) { try { Directory.CreateDirectory(Host(p)); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        public List<string> FindFiles(string pattern)
        {
            try { string dir = Path.GetDirectoryName(Host(pattern)); return Directory.Exists(dir) ? Directory.GetFiles(dir).Select(Path.GetFileName).ToList() : new(); }
            catch (IOException) { return new(); }
            catch (UnauthorizedAccessException) { return new(); }
        }
    }

    // HP2's front-end pages in the game's own language (DECISIONS 2026-12-17, the launcher redesign; they were English
    // only since 2026-11-20): the install's System/<package>.<Language> ([Engine.Engine] Language of System/Default.ini,
    // files matched case-insensitively), then System/<package>.int, read as FConfigFile does (GameLanguage.Load / Read);
    // a key neither has falls back to the US edition's words below, then to the key. Same rule and table as the macOS
    // Launcher's Hp2FrontEnd.localize / words (launcher/test_update.sh compares --hp2-menu).
    static readonly Dictionary<string, string> Words = new()
    {
        ["Startup/IDDIALOG_FrontEndPageMainMenu/IDC_Title"] = "Main Menu",
        ["Startup/IDDIALOG_FrontEndPageMainMenu/IDC_Instructions"] = "To Play Harry Potter click on New Game or Load Game. Click on Options for Video, Sound and Joystick options.",
        ["Startup/IDDIALOG_FrontEndPageMainMenu/IDC_NewGame"] = "New Game",
        ["Startup/IDDIALOG_FrontEndPageMainMenu/IDC_LoadGame"] = "Load Game",
        ["Startup/IDDIALOG_FrontEndPageMainMenu/IDC_Options"] = "Options",
        ["Startup/IDDIALOG_FrontEndPageNewGame/IDC_Title"] = "New Game",
        ["Startup/IDDIALOG_FrontEndPageNewGame/IDC_Instructions"] = "Start a NEW game by clicking on the slot you wish to use.",
        ["Startup/IDDIALOG_FrontEndPageNewGame/IDC_SlotEmpty"] = "Empty",
        ["Startup/IDDIALOG_FrontEndPageNewGame/IDC_SlotUsed"] = "Used",
        ["Startup/IDDIALOG_FrontEndPageLoadGame/IDC_Title"] = "Loading Game",
        ["Startup/IDDIALOG_FrontEndPageLoadGame/IDC_Instructions"] = "Load a game by clicking on a previously used slot.",
        ["Startup/IDDIALOG_FrontEndPageLoadGame/IDC_SlotEmpty"] = "Empty",
        ["Startup/IDDIALOG_FrontEndPageLoadGame/IDC_SlotUsed"] = "Used",
        ["HPMenu/All/Select_Game_0001"] = "Are you sure you want to replace this game?",
        ["HPMenu/All/Select_Game_0002"] = "Replace Game",
    };
    // As the original's Localize on the data the engine runs (Launcher.swift Hp2FrontEnd.localize, the mirror): Language from
    // the settings overlay <saveDir>/../HPEngineData/Default.ini (the launcher's choice), else the install's System/Default.ini;
    // a chosen Languages/<code> folder (GameLanguage) puts its System/ first, as the engine's working copy does.
    public static string DataOverlay(string saveDir) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(saveDir)) ?? saveDir, HPEngine.Packaging.InstallRoot.DataDirName);
    // What the HP2 tab shows: its pages in the LAUNCHER's language (author 2026-12-20, like the two buttons and Play): the US
    // edition's words above through Tr.T; a key without a word stays the key. Localize (the game's own text) stays for --hp2-menu.
    public static string Ui(string package, string section, string key) => Tr.T(Words.TryGetValue(package + "/" + section + "/" + key, out var w) ? w : key);
    public static string Localize(string gameDir, string package, string section, string key, string saveDir = null)
    {
        string Text(string f) { try { return f == null ? null : HPEngine.Packaging.GameLanguage.Load(f); } catch (IOException) { return null; } catch (UnauthorizedAccessException) { return null; } }
        string data = saveDir == null ? null : DataOverlay(saveDir);
        var overlay = data == null ? null : Text(FindCi(data, "Default.ini"));
        string selected = data == null ? null : HPEngine.Packaging.GameLanguage.Selected(gameDir, data);
        var chosen = selected == null ? null : HPEngine.Packaging.GameLanguage.Available(gameDir).FirstOrDefault(c => c.Code == selected);
        var ini = Text(FindCi(gameDir, "System", "Default.ini"));
        string lang = (overlay == null ? null : HPEngine.Packaging.GameLanguage.Read(overlay, "Engine.Engine", "Language"))
            ?? (ini == null ? null : HPEngine.Packaging.GameLanguage.Read(ini, "Engine.Engine", "Language")) ?? "int";
        var roots = chosen?.Languages is string folder && HPEngine.Packaging.ModOverlay.FindDir(gameDir, HPEngine.Packaging.GameLanguage.LanguagesDirName) is string lr
            && HPEngine.Packaging.ModOverlay.FindDir(lr, folder) is string ld ? new[] { ld, gameDir } : new[] { gameDir };
        foreach (var ext in lang.Equals("int", StringComparison.OrdinalIgnoreCase) ? new[] { "int" } : new[] { lang, "int" })
            foreach (var r in roots)
                if (Text(FindCi(r, "System", package + "." + ext)) is { } t && HPEngine.Packaging.GameLanguage.Read(t, section, key) is { } v) return v;
        return Words.TryGetValue(package + "/" + section + "/" + key, out var w) ? w : key;
    }
    // A file under dir by path components matched case-insensitively (Launcher.swift Hp3Scope.find, dir: false); null: none.
    static string FindCi(string dir, params string[] parts)
    {
        string cur = dir;
        for (int i = 0; i < parts.Length; i++)
        {
            if (cur == null || !Directory.Exists(cur)) return null;
            bool last = i == parts.Length - 1;
            cur = (last ? Directory.EnumerateFiles(cur) : Directory.EnumerateDirectories(cur)).FirstOrDefault(e => Path.GetFileName(e).Equals(parts[i], StringComparison.OrdinalIgnoreCase));
        }
        return cur;
    }

    // HPEngine's arguments for the new process: the HP2 folder and the original's parameters, word for word
    // (--hp2-cmdline; the engine side belongs to the HP2 boot/saves lines).
    // --hp2-savedir: the port's HP2 save directory (SaveDir), where the slots are.
    public static List<string> PlayArgs(string gameDir, string saveDir, string cmdline) => new() { "--root", gameDir, "--launched-by-launcher", "--hp2-savedir", saveDir, "--hp2-cmdline", cmdline };
}
