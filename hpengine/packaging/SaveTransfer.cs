// NOT ORIGINAL (DECISIONS 2026-12-30 "Phones: saved games out and back as a .zip"): a game's saved games into one .zip and
// back, for a phone whose app files nothing else can read (Android). The entries are the save folder's own layout (HP1 and
// HP3: the files; HP2: Slot<n>/ and the files), so the .zip unpacks straight into the folder of a desktop's HPEngine.
// Only the port's own save files go in either direction:
//   HP1  save<n>.hp1sav, game<n>.hp1sav (UEGameEngine SaveGame), GameSaveInfo<n> (the slot pages)
//   HP2  Slot1..Slot6: the same, Save0.bmp (the slot's picture) and <Map>_pa.<ext> (the slot's persistent actors); not the
//        session's cache/ folder, which a load rebuilds
//   HP3  Save<n>.hp1sav, Game<n>.hp1sav, GameSaveInfo<n>
// A *.hp1sav must begin with its game's magic (HP1 and HP3 share file names). Other entries are left alone; an entry whose
// path could leave the folder refuses the whole .zip (the rule of ModInstall.Unzip).
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;

namespace HPEngine.Packaging
{
    public static class SaveTransfer
    {
        // Bounds for a hostile or wrong archive: the port's saves are a few megabytes each.
        public const long MaxFile = 64L << 20, MaxTotal = 512L << 20;
        public const int MaxEntries = 4096;

        public static string SaveDir(string documents, int game) => game switch
        {
            1 => PhoneFolders.Hp1SaveDir(documents),
            2 => Path.Combine(PhoneFolders.Data(documents, 2), "Save"),
            3 => Path.Combine(PhoneFolders.DataDir(documents, 3), "Save"),
            _ => throw new ArgumentOutOfRangeException(nameof(game)),
        };

        // The name the port itself would write for `relative` ('/'-separated, below the save folder); null: not a save file.
        // The device's file system tells cases apart, so the port's casing is restored.
        public static string Canonical(int game, string relative)
        {
            string slot = "";
            if (game == 2)
            {
                var m = Regex.Match(relative, @"^slot([1-6])/([^/]+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (!m.Success) return null;
                slot = "Slot" + m.Groups[1].Value + "/";
                relative = m.Groups[2].Value;
                if (relative.Equals("Save0.bmp", StringComparison.OrdinalIgnoreCase)) return slot + "Save0.bmp";
                if (Regex.IsMatch(relative, @"^[^\\:*?""<>|]+_pa\.[A-Za-z]{1,8}$")) return slot + relative;
            }
            var f = Regex.Match(relative, @"^(?:(save|game)([0-9]{1,4})\.hp1sav|gamesaveinfo([0-9]{1,4}))$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!f.Success) return null;
            if (f.Groups[3].Success) return slot + "GameSaveInfo" + f.Groups[3].Value;
            string stem = f.Groups[1].Value.ToLowerInvariant();
            if (game == 3) stem = char.ToUpperInvariant(stem[0]) + stem[1..];
            return slot + stem + f.Groups[2].Value + ".hp1sav";
        }

        // The save files on the device, as their entry names.
        public static List<string> Files(string documents, int game)
        {
            string dir = SaveDir(documents, game);
            if (!Directory.Exists(dir)) return new();
            return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(dir, p).Replace('\\', '/'))
                .Where(r => Canonical(game, r) != null)
                .OrderBy(r => r, StringComparer.Ordinal).ToList();
        }

        // Writes the .zip; the number of files in it.
        public static int Export(string documents, int game, Stream to)
        {
            string dir = SaveDir(documents, game);
            var files = Files(documents, game);
            var buffer = new MemoryStream();   // the picker's stream need not seek
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
                foreach (string name in files)
                {
                    var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                    entry.LastWriteTime = File.GetLastWriteTime(Path.Combine(dir, name));
                    using var into = entry.Open();
                    using var from = File.OpenRead(Path.Combine(dir, name));
                    from.CopyTo(into);
                }
            buffer.Position = 0;
            buffer.CopyTo(to);
            return files.Count;
        }

        // What a .zip would do to the device, read whole before anything is written. Refused: null when it may be applied.
        public sealed class Plan
        {
            public int Game;
            public readonly Dictionary<string, (byte[] Bytes, DateTime Time)> Files = new(StringComparer.Ordinal);
            public int Ignored;
            public string Refused;   // why the whole .zip is refused (for the journal)
            public bool Replaces;    // saved games on the device would be overwritten or removed: ask first
        }

        public static Plan Read(string documents, int game, Stream from)
        {
            var plan = new Plan { Game = game };
            Plan Refuse(string why) { plan.Refused = why; plan.Files.Clear(); return plan; }
            try
            {
                var whole = new MemoryStream();   // ZipArchive needs a seekable stream; a document's need not be
                if (!CopyBounded(from, whole, MaxTotal)) return Refuse("the file is too large");
                whole.Position = 0;
                using var zip = new ZipArchive(whole, ZipArchiveMode.Read);
                if (zip.Entries.Count > MaxEntries) return Refuse("it has too many entries");
                long total = 0;
                foreach (var entry in zip.Entries)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    if (name.StartsWith('/') || name.Contains(':') || name.Split('/').Contains(".."))
                        return Refuse($"it has an entry that would be written outside the save folder ({entry.FullName})");
                    if (name.EndsWith('/')) continue;
                    // a .zip made of the folder itself has it as the first part
                    if (name.StartsWith("Save/", StringComparison.OrdinalIgnoreCase)) name = name[5..];
                    string canonical = Canonical(game, name);
                    if (canonical == null) { plan.Ignored++; continue; }
                    var bytes = new MemoryStream();
                    using (var s = entry.Open())
                        if (!CopyBounded(s, bytes, MaxFile) || (total += bytes.Length) > MaxTotal) return Refuse($"an entry is too large ({entry.FullName})");
                    byte[] b = bytes.ToArray();
                    if (canonical.EndsWith(".hp1sav", StringComparison.Ordinal) && !HasMagic(b, game)) { plan.Ignored++; continue; }
                    if (!plan.Files.TryAdd(canonical, (b, entry.LastWriteTime.DateTime))) return Refuse($"it names a file twice ({entry.FullName})");
                }
            }
            catch (InvalidDataException e) { return Refuse(e.Message); }
            // HP1 / HP3 share names: a .zip of the other game keeps nothing but its GameSaveInfo records, which are no saves
            if (!plan.Files.Keys.Any(k => k.EndsWith(".hp1sav", StringComparison.Ordinal))) { plan.Ignored += plan.Files.Count; plan.Files.Clear(); }
            var there = Files(documents, game);
            string dir = SaveDir(documents, game);
            plan.Replaces = plan.Files.Any(f => File.Exists(Path.Combine(dir, f.Key)) && !File.ReadAllBytes(Path.Combine(dir, f.Key)).AsSpan().SequenceEqual(f.Value.Bytes))
                || Stale(plan, there).Any();
            return plan;
        }

        // HP2's slot is one saved game (its bodies and its persistent actors belong together): a slot the .zip brings
        // loses the save files the .zip does not have.
        static IEnumerable<string> Stale(Plan plan, List<string> there)
        {
            if (plan.Game != 2) return Array.Empty<string>();
            var slots = plan.Files.Keys.Select(k => k[..k.IndexOf('/')]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return there.Where(r => slots.Contains(r[..r.IndexOf('/')]) && !plan.Files.ContainsKey(r));
        }

        // Writes the plan; the number of files written. Every file is written beside its place first, so a full disk
        // leaves the saved games as they were.
        public static int Apply(string documents, Plan plan)
        {
            if (plan.Refused != null) throw new InvalidOperationException("a refused plan");
            string dir = SaveDir(documents, plan.Game);
            var stale = Stale(plan, Files(documents, plan.Game)).ToList();
            var written = new List<string>();
            try
            {
                foreach (var f in plan.Files)
                {
                    string path = Path.Combine(dir, f.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    written.Add(path);
                    File.WriteAllBytes(path + ".import", f.Value.Bytes);
                    File.SetLastWriteTime(path + ".import", f.Value.Time);
                }
                foreach (string path in written) File.Move(path + ".import", path, overwrite: true);
            }
            finally
            {
                foreach (string path in written) File.Delete(path + ".import");
            }
            foreach (string r in stale) File.Delete(Path.Combine(dir, r));
            return written.Count;
        }

        // A BinaryWriter string: the length byte and the characters (UELevelRuntime.SaveGame.cs, UEHp3Save.cs).
        static bool HasMagic(byte[] b, int game) => b.AsSpan().StartsWith(game == 3 ? "\u0006HP3SAV"u8 : "\u0006HP1SAV"u8);

        static bool CopyBounded(Stream from, MemoryStream to, long max)
        {
            var chunk = new byte[1 << 16];
            for (int n; (n = from.Read(chunk, 0, chunk.Length)) > 0;)
            {
                if (to.Length + n > max) return false;
                to.Write(chunk, 0, n);
            }
            return true;
        }
    }
}
