// NOT ORIGINAL: community mods as the launchers present them - the list and Mods.ini, the warnings, "Start map", the
// HP1 slot notice. One body for the desktop launcher (launcher/Desktop links this file) and the phones' start screen
// (PhoneMods.cs); launcher/Launcher.swift keeps its mirrors. Placement and adding: ModOverlay.cs, ModInstall.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace HPEngine.Launcher;

public sealed record ModEntry(string Name, bool Enabled, bool Present);

// <game>/HPEngineData/Mods.ini: "[Mods]" with one "Enabled=<name>" per enabled mod, in order (a later mod wins); ";"
// starts a comment. Everything else (comments, other keys, other sections, line endings) is written back unchanged.
public static class ModsIni
{
    // Under the list while a mod is on; the numbers are the apply order (Launcher.swift orderHint).
    public const string OrderHint = "Enabled mods apply in number order: a higher number wins";
    // The empty Mods page (Launcher.swift noModsText).
    public const string NoMods = "No mods yet. Drop a mod's folder or archive (.zip, .7z, .rar) here, or use Add Mod; it shows up here to switch on and off.";

    static bool IsEnabledLine(string l, bool inMods, out string name)
    {
        name = null;
        var t = l.Trim();
        if (!inMods || !t.StartsWith("Enabled", StringComparison.OrdinalIgnoreCase)) return false;
        var rest = t[7..].TrimStart();
        if (!rest.StartsWith('=')) return false;
        name = rest[1..].Trim();
        return name.Length > 0;
    }

    internal static bool Section(string l, out string name)
    {
        var t = l.Trim(); name = null;
        if (t.Length < 2 || t[0] != '[' || t[^1] != ']') return false;
        name = t[1..^1].Trim(); return true;
    }

    public static List<string> ReadEnabled(string text)
    {
        var r = new List<string>(); var inMods = false;
        foreach (var l in text.Split('\n'))
        {
            if (Section(l, out var s)) { inMods = s.Equals("Mods", StringComparison.OrdinalIgnoreCase); continue; }
            if (IsEnabledLine(l, inMods, out var n) && !r.Contains(n)) r.Add(n);
        }
        return r;
    }

    // The new text: the old Enabled lines of [Mods] removed, the new ones put where the first old one was (else at the end
    // of [Mods]; else a new [Mods] section at the end of the file).
    public static string WriteEnabled(string text, IReadOnlyList<string> enabled)
    {
        var nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Length == 0 ? new List<string>() : text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);   // the final newline
        var outp = new List<string>(); bool inMods = false, placed = false, sawMods = false;
        void Place() { if (placed) return; placed = true; outp.AddRange(enabled.Select(n => "Enabled=" + n)); }
        foreach (var l in lines)
        {
            if (Section(l, out var s))
            {
                if (inMods) Place();   // leaving [Mods] without an Enabled line: the new ones close the section
                inMods = s.Equals("Mods", StringComparison.OrdinalIgnoreCase); sawMods |= inMods;
                outp.Add(l); continue;
            }
            if (IsEnabledLine(l, inMods, out _)) { Place(); continue; }
            outp.Add(l);
        }
        if (inMods) Place();
        if (!sawMods) { if (outp.Count > 0) outp.Add(""); outp.Add("[Mods]"); Place(); }
        return string.Join(nl, outp) + nl;
    }

    // dataDir: the folder HPEngine runs the game with (GameScope.DataDir): HP1 <game>/HPEngineData (the default), HP2
    // <HP2Data>/HPEngineData beside its game folder. The mods themselves are in <game>/Mods for both (ModOverlay).
    public static string IniPath(string gameDir, string dataDir = null) => Path.Combine(dataDir ?? Path.Combine(gameDir, "HPEngineData"), "Mods.ini");

    // Enabled mods in file order (also those whose folder is gone: Present=false, kept), then the other folders by name.
    public static List<ModEntry> Load(string gameDir, string dataDir = null)
    {
        var ini = IniPath(gameDir, dataDir);
        var enabled = File.Exists(ini) ? ReadEnabled(File.ReadAllText(ini)) : new List<string>();
        var modsDir = HPEngine.Packaging.ModInstall.ModsDir(gameDir);
        var found = Directory.Exists(modsDir)
            ? Directory.GetDirectories(modsDir).Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList()
            : new List<string>();
        // Folder names without case, as the engine finds them (ModOverlay.FindDir).
        var r = enabled.Select(n => new ModEntry(n, true, found.Contains(n, StringComparer.OrdinalIgnoreCase))).ToList();
        r.AddRange(found.Where(n => !enabled.Contains(n, StringComparer.OrdinalIgnoreCase)).Select(n => new ModEntry(n, false, true)));
        return r;
    }

    // Why Play cannot start: enabled mods whose folder is gone (the engine would stop with exit code 5); null: none.
    public static string Missing(IEnumerable<ModEntry> mods)
    {
        var gone = mods.Where(m => m.Enabled && !m.Present).Select(m => m.Name).ToList();
        if (gone.Count == 0) return null;
        // in the UI's language (Tr; the checks' modes answer in English), as Launcher.swift missingText
        return gone.Count == 1
            ? Tr.F("The mod %@ is on, but its folder is gone. Turn off %@ or put its folder back into Mods.", gone[0], gone[0])
            : Tr.F("The mods %@ are on, but their folders are gone. Turn off %@ or put their folders back into Mods.", And(gone), And(gone));
    }

    // HP2 only: the line of a mod made for a newer HP2 engine (a package newer than HP2's retail format,
    // ModOverlay.NewerPackage; the engine refuses it, exit code 5); null: none or no folder. Under the mod on the Mods page.
    public static string NewerEngine(string gameDir, ModEntry m)
    {
        var dir = HPEngine.Packaging.ModOverlay.FindDir(HPEngine.Packaging.ModInstall.ModsDir(gameDir), m.Name);
        return dir != null && HPEngine.Packaging.ModOverlay.NewerPackage(dir, HPEngine.Packaging.ModOverlay.Hp2PackageVersion) != null
            ? HPEngine.Packaging.ModOverlay.NewerHp2Engine(m.Name) : null;
    }

    // NOT ORIGINAL (Lua): whether the mod runs scripts of its own (a main.lua), for the mark on its row.
    public static bool RunsScripts(string gameDir, ModEntry m) =>
        HPEngine.Packaging.ModOverlay.FindDir(HPEngine.Packaging.ModInstall.ModsDir(gameDir), m.Name) is string dir && HPEngine.Packaging.ModOverlay.IsLuaMod(dir);

    // NOT ORIGINAL (Lua): the line of a mod made for another game: its mod.ini names games ("Game=HP1, HP2") and not this one
    // (1 or 2), or it is a Lua mod that names none, which is for HP2 (HPEngine.Lua/ModManifest.cs). null: it is for this game,
    // or nothing says which.
    public const string OtherGameText = "%@ is made for %@, not for this game";
    public static string OtherGame(string gameDir, int game, ModEntry m) =>
        Games(gameDir, m) is { Length: > 0 } games && !games.Contains("HP" + game) ? Tr.F(OtherGameText, m.Name, string.Join(", ", games)) : null;

    static string[] Games(string gameDir, ModEntry m)
    {
        if (HPEngine.Packaging.ModOverlay.FindDir(HPEngine.Packaging.ModInstall.ModsDir(gameDir), m.Name) is not string dir) return null;
        string[] games = HPEngine.Packaging.ModOverlay.IsLuaMod(dir) ? new[] { "HP2" } : null;
        try
        {
            if (HPEngine.Packaging.ModOverlay.FindFile(dir, "mod.ini") is not string ini || new FileInfo(ini).Length > 64 << 10) return games;
            bool inMod = false;
            foreach (var line in File.ReadLines(ini))
            {
                if (Section(line, out var section)) { inMod = section.Equals("Mod", StringComparison.OrdinalIgnoreCase); continue; }
                int eq = line.IndexOf('=');
                if (inMod && eq > 0 && line[..eq].Trim().Equals("Game", StringComparison.OrdinalIgnoreCase))
                    games = line[(eq + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(g => g.ToUpperInvariant()).ToArray();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return games?.All(g => g is "HP1" or "HP2" or "HP3") == true ? games : null;   // anything else: not our kind of mod.ini
    }

    // Why HP2's Play cannot start: the first enabled such mod (as Missing); null: none.
    public static string NewerEngine(string gameDir, IEnumerable<ModEntry> mods) =>
        mods.Where(m => m.Enabled && m.Present).Select(m => NewerEngine(gameDir, m)).FirstOrDefault(t => t != null) is string t
            ? t + ". Turn it off in Mods." : null;

    public static string And(IReadOnlyList<string> n) => n.Count == 1 ? n[0] : string.Join(", ", n.Take(n.Count - 1)) + Tr.T(" and ") + n[^1];

    // One line per enabled mod with files the game never opens: files in a subfolder of the mod that is not a game
    // directory of the install (a mod unpacked one level too deep). Same rule as ModOverlay.Result.Misplaced.
    public static List<string> Misplaced(string gameDir, IEnumerable<ModEntry> mods)
    {
        var lines = new List<string>();
        if (!Directory.Exists(gameDir)) return lines;
        var notGame = new[] { "Mods", "HPEngineData", "HPEngine" };
        var gameDirs = Directory.GetDirectories(gameDir).Select(Path.GetFileName)
            .Where(d => !notGame.Contains(d, StringComparer.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var modsDir = HPEngine.Packaging.ModInstall.ModsDir(gameDir);
        var modDirs = Directory.Exists(modsDir) ? Directory.GetDirectories(modsDir) : Array.Empty<string>();
        foreach (var m in mods.Where(m => m.Enabled))
        {
            var dir = modDirs.FirstOrDefault(d => Path.GetFileName(d).Equals(m.Name, StringComparison.OrdinalIgnoreCase));
            if (dir == null) continue;
            bool lua = HPEngine.Packaging.ModOverlay.IsLuaMod(dir);   // NOT ORIGINAL (Lua): its .lua files are not for the game
            int n = Directory.GetDirectories(dir).Where(d => !gameDirs.Contains(Path.GetFileName(d)))
                .Sum(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Count(f => !Path.GetFileName(f).StartsWith('.') && !(lua && HPEngine.Packaging.ModOverlay.IsLua(f))));
            if (n > 0)
                lines.Add((n == 1 ? $"1 file of {m.Name} is" : $"{n} files of {m.Name} are")
                    + $" not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/{m.Name}");
        }
        return lines;
    }

    // One line per pair of enabled mods that both carry a file at the same game path (the engine's placement,
    // ModOverlay.Conflicts): the later mod's file is used. None while the mods cannot be placed (Play reports that).
    // Same texts in Launcher.swift conflictLines.
    public static List<string> Conflicts(string gameDir, string dataDir = null)
    {
        List<(string Earlier, string Later, List<string> Files)> pairs;
        try { pairs = HPEngine.Packaging.ModOverlay.Conflicts(gameDir, dataDir ?? Path.Combine(gameDir, "HPEngineData")); }
        catch (Exception e) when (e is HPEngine.Packaging.ModOverlayException or IOException or UnauthorizedAccessException) { return new(); }
        return pairs.Select(p => $"{p.Later} and {p.Earlier} both have " + (p.Files.Count == 1 ? p.Files[0] : $"{p.Files[0]} and {p.Files.Count - 1} more file" + (p.Files.Count == 2 ? "" : "s"))
            + $": the game uses {p.Later}'s (later in the order)").ToList();
    }

    // The Mods page's switch and arrows, on the list Load gave (enabled first, in apply order). Switched on: last of the
    // enabled (wins); off: first of the disabled. An arrow swaps with the neighbour. The caller saves.
    public static void Toggle(List<ModEntry> mods, int index, bool on)
    {
        var m = mods[index];
        mods.RemoveAt(index);
        mods.Insert(mods.Count(x => x.Enabled), m with { Enabled = on });
    }

    public static void Swap(List<ModEntry> mods, int index, int other) => (mods[index], mods[other]) = (mods[other], mods[index]);

    public static void Save(string gameDir, IEnumerable<ModEntry> mods, string dataDir = null)
    {
        var ini = IniPath(gameDir, dataDir);
        Directory.CreateDirectory(Path.GetDirectoryName(ini));
        var old = File.Exists(ini) ? File.ReadAllText(ini) : "";
        string tmp = ini + ".tmp";   // same directory: the move is atomic, a crash leaves the old Mods.ini whole
        File.WriteAllText(tmp, WriteEnabled(old, mods.Where(m => m.Enabled).Select(m => m.Name).ToList()), new UTF8Encoding(false));
        File.Move(tmp, ini, true);
    }

    // The Mods page's "Add": a mod folder or archive into <game>/Mods (hpengine/packaging/ModInstall.cs, the rule both
    // Launchers use). It is added switched off. Returns the error text for the page; null: added.
    public static string Add(string gameDir, string source)
    {
        try { HPEngine.Packaging.ModInstall.Add(gameDir, source); return null; }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { return "Could not add the mod: " + e.Message; }
    }

    // The Mods page's "Remove": the mod is switched off in Mods.ini first, then its folder goes (dispose: the Recycle Bin on
    // Windows; null: deleted, ModInstall.Remove). Same order in Launcher.swift removeMod.
    public static void Remove(string gameDir, string dataDir, IEnumerable<ModEntry> mods, string name, Action<string> dispose = null)
    {
        Save(gameDir, mods.Where(m => !m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)), dataDir);
        var dir = HPEngine.Packaging.ModOverlay.FindDir(HPEngine.Packaging.ModInstall.ModsDir(gameDir), name);
        if (dir == null) return;
        if (dispose != null) dispose(dir); else HPEngine.Packaging.ModInstall.Remove(gameDir, name);
    }
}

// "Start map" next to Play: the maps the enabled mods add to the game (community map mods; the original starts them
// with `HP.exe <map>`). Which files those are is the engine's rule, not a second one here: ModOverlay.AddedMaps.
// Not saved between Launcher runs; with no such map the choice is not shown. Same in Launcher.swift.
public static partial class StartMap
{
    public const string Title = "Start map", Game = "Game (normal start)";

    // By map name; none also while the mods cannot be placed (a missing or empty mod folder: Play reports that).
    public static List<(string Mod, string Map)> Added(string gameDir, string dataDir = null)
    {
        try { return HPEngine.Packaging.ModOverlay.AddedMaps(gameDir, dataDir ?? Path.Combine(gameDir, "HPEngineData")); }
        catch (Exception e) when (e is HPEngine.Packaging.ModOverlayException or IOException or UnauthorizedAccessException) { return new(); }
    }

    // The entries after "Game": the map name, with its mod when the maps come from several mods.
    public static List<string> Labels(IReadOnlyList<(string Mod, string Map)> maps)
    {
        bool several = maps.Select(m => m.Mod).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
        return maps.Select(m => several ? $"{m.Map}  ({m.Mod})" : m.Map).ToList();
    }
}

// The Mods notice: which of the player's slots were saved with another mod set than the enabled one. A slot is
// <game>/Save/save<N>.hp1sav, N = 0..5, shown in the game as Slot N+1 (FESlotPage: SetText(I + 1)); the level-start autosave
// save99 is not a slot. The mod names are read from the save itself, without the engine (HP1.Core UELevelRuntime.SaveGame.cs,
// format 5): string "HP1SAV" (BinaryWriter: 7-bit length + UTF-8), int32 version, int32 count, count strings, in order.
// Versions 1..4 carry none: saved without mods, and the game refuses such a save while mods are on (it has no level-entry
// progress to restart with). A file that does not read (damaged, newer version) is unknown: no line. A level can restart only
// when script packages differ (whether it does is Core's comparison of both, D-95, not known here: "may"), so of both mod lists only the mods that can change them are compared (in order;
// ModOverlay.ChangesScripts, of the mod folder as it is now); an older save is refused with any mod on. Same rules in
// Launcher.swift.
public static class ModsNotice
{
    public sealed record SlotMods(IReadOnlyList<string> Mods, bool Legacy);

    // The mod record at the start of a save body; null: unknown (not a save this reader understands).
    public static SlotMods ReadSlot(byte[] b)
    {
        int p = 0;
        bool Int7(out int v)
        {
            v = 0;
            for (int shift = 0; shift < 35; shift += 7)
            {
                if (p >= b.Length) return false;
                byte c = b[p++]; v |= (c & 0x7f) << shift;
                if ((c & 0x80) == 0) return v >= 0;
            }
            return false;
        }
        bool Str(out string s)
        {
            s = null;
            if (!Int7(out int n) || n > b.Length - p) return false;
            try { s = new UTF8Encoding(false, true).GetString(b, p, n); } catch (ArgumentException) { return false; }
            p += n; return true;
        }
        bool I32(out int v) { v = 0; if (b.Length - p < 4) return false; v = BitConverter.ToInt32(b, p); p += 4; return true; }
        if (b == null || !Str(out var magic) || magic != "HP1SAV" || !I32(out int ver) || ver < 1 || ver > 7) return null;
        if (ver < 5) return new SlotMods(Array.Empty<string>(), true);
        if (!I32(out int count) || count < 0 || count > 256) return null;
        var mods = new List<string>(count);
        for (int i = 0; i < count; i++) { if (!Str(out var m)) return null; mods.Add(m); }
        return new SlotMods(mods, false);
    }

    // The notice lines for these slots (Slot number as shown in the game) and the enabled mods; none: nothing to say.
    // changesScripts: ModOverlay.ChangesScripts by mod name; null: every mod can.
    public static List<string> Lines(IReadOnlyList<string> enabled, IEnumerable<(int Slot, SlotMods Mods)> slots,
        Func<string, bool> changesScripts = null)
    {
        List<string> Scripts(IEnumerable<string> names) => names.Where(n => changesScripts == null || changesScripts(n)).ToList();
        var on = Scripts(enabled);
        var restart = new List<int>(); var legacy = new List<int>();
        foreach (var (slot, m) in slots.OrderBy(s => s.Slot))
        {
            if (m == null) continue;
            bool same = m.Legacy ? enabled.Count == 0 : Scripts(m.Mods).SequenceEqual(on, StringComparer.OrdinalIgnoreCase);
            if (same) continue;
            (m.Legacy ? legacy : restart).Add(slot);
        }
        var lines = new List<string>();
        if (restart.Count > 0)
            lines.Add(restart.Count == 1
                ? $"Slot {restart[0]} was saved with other mods: loading it may restart its level with the progress you had when you entered it."
                : $"Slots {Numbers(restart)} were saved with other mods: loading them may restart their level with the progress you had when you entered it.");
        if (legacy.Count > 0)
            lines.Add(legacy.Count == 1
                ? $"Slot {legacy[0]} was saved by an older version: it does not load while mods are on."
                : $"Slots {Numbers(legacy)} were saved by an older version: they do not load while mods are on.");
        return lines;
    }

    static string Numbers(List<int> n) => n.Count == 1 ? n[0].ToString() : string.Join(", ", n.Take(n.Count - 1)) + " and " + n[^1];

    // saveDir: HP1's save folder where it is not <game>/Save (phones: <HP1Data>/Save, the engine's --hp1-data).
    public static List<string> Lines(string game, IEnumerable<ModEntry> mods, string saveDir = null)
    {
        var slots = new List<(int, SlotMods)>();
        for (int n = 0; n <= 5; n++)
        {
            var f = Path.Combine(saveDir ?? HP1.UEScript.UEInstallPath.OnDisk(Path.Combine(game, "Save")), $"save{n}.hp1sav");
            if (!File.Exists(f)) continue;
            byte[] head;
            try { using var s = File.OpenRead(f); head = new byte[Math.Min(s.Length, 65536)]; s.ReadExactly(head); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            slots.Add((n + 1, ReadSlot(head)));
        }
        var scripts = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        return Lines(mods.Where(m => m.Enabled && !OnlyLua(m.Name)).Select(m => m.Name).ToList(), slots, n => scripts.TryGetValue(n, out bool v) ? v
            : scripts[n] = HPEngine.Packaging.ModOverlay.ChangesScripts(game, Path.Combine(game, "HPEngineData"), n));

        // NOT ORIGINAL (Lua): saves do not record a mod that is only Lua (ModOverlay.Prepare).
        bool OnlyLua(string name)
        {
            try { return HPEngine.Packaging.ModOverlay.IsOnlyLua(game, name); }
            catch (Exception e) when (e is HPEngine.Packaging.ModOverlayException or IOException or UnauthorizedAccessException) { return false; }
        }
    }
}
