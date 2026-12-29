// NOT ORIGINAL (author 2026-12-29, DECISIONS "Phones: start screen additions"): the mods of HP1 / HP2 on a phone, as
// the desktop launchers' Mods page: the folders in <game folder>/Mods (ModInstall.ModsDir, the one place that names
// it), <HP1Data|HP2Data>/HPEngineData/Mods.ini, the same warnings (Mods.cs) and the same add rule (ModInstall). The
// engine reads Mods.ini itself and rebuilds its working copy (ModOverlay): nothing is passed to it.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using HPEngine.Launcher;

namespace HPEngine.Packaging
{
    // Refusal: HP2's "made for a newer HP2 engine" line, else null.
    // Scripts: it is a Lua mod (NOT ORIGINAL (Lua)).
    public sealed record ModRow(string Name, bool Enabled, bool Present, string Refusal, bool Scripts = false);

    public sealed class PhoneMods
    {
        readonly string _documents;
        public int Game { get; }          // 1 or 2
        public string Root { get; }       // the game folder (MobileShell.Game.Root)
        public string Folder => ModInstall.ModsDir(Root);
        public string DataDir => PhoneFolders.DataDir(_documents, Game);
        static int _adding;

        public PhoneMods(string documents, int game, string root)
        {
            if (game is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(game), "HP3 has no mods");
            _documents = documents; Game = game; Root = root;
            // what an add the system stopped left behind (the app was closed during it): it is no mod
            if (_adding == 0 && Directory.Exists(Folder))
                foreach (string d in Directory.GetDirectories(Folder, ".adding-*")) Attempt(() => Directory.Delete(d, true));
        }

        List<ModEntry> Load() => ModsIni.Load(Root, DataDir);

        // Enabled mods first, in apply order (a later one wins), then the others by name.
        public List<ModRow> Rows() => Load().Select(m => new ModRow(m.Name, m.Enabled, m.Present, Game == 2 ? ModsIni.NewerEngine(Root, m) : null, ModsIni.RunsScripts(Root, m))).ToList();

        // Each change returns its error text, null: done.
        public string SetEnabled(string name, bool on) => Change(name, (mods, i) =>
        {
            if (mods[i].Enabled != on) ModsIni.Toggle(mods, i, on);
        });

        // by: -1 earlier, +1 later (wins); only within the enabled mods.
        public string Move(string name, int by) => Change(name, (mods, i) =>
        {
            int j = i + by;
            if (mods[i].Enabled && j >= 0 && j < mods.Count && mods[j].Enabled) ModsIni.Swap(mods, i, j);
        });

        public string Remove(string name) => Attempt(() => ModsIni.Remove(Root, DataDir, Load(), name));

        string Change(string name, Action<List<ModEntry>, int> change) => Attempt(() =>
        {
            var mods = Load();
            int i = mods.FindIndex(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (i < 0) return;
            change(mods, i);
            ModsIni.Save(Root, mods, DataDir);
        });

        static string Attempt(Action a)
        {
            try { a(); return null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "Could not change the mods: " + e.Message; }
        }

        // Why Play must not start the engine (it would stop with exit code 5 and the app would end); null: it may.
        public string PlayBlocker()
        {
            var mods = Load();
            return ModsIni.Missing(mods) ?? (Game == 2 ? ModsIni.NewerEngine(Root, mods) : null);
        }

        // The lines under the list, in the desktop's order: HP1's slots saved with other mods, misplaced files, conflicts.
        public List<string> Warnings()
        {
            var mods = Load();
            var lines = Game == 1 ? ModsNotice.Lines(Root, mods, PhoneFolders.Hp1SaveDir(_documents)) : new List<string>();
            lines.AddRange(ModsIni.Misplaced(Root, mods));
            lines.AddRange(ModsIni.Conflicts(Root, DataDir));
            return lines;
        }

        // The list's own lines of each mod that has any: its misplaced files, and what it takes over from an earlier mod
        // (the desktop's warnings, by the mod they are about: ModsIni.Conflicts names the later mod first).
        public Dictionary<string, List<string>> RowNotes()
        {
            var mods = Load();
            var conflicts = ModsIni.Conflicts(Root, DataDir);
            var notes = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in mods)
            {
                var lines = ModsIni.Misplaced(Root, new[] { m });
                if (ModsIni.OtherGame(Root, Game, m) is string other) lines.Insert(0, other);   // NOT ORIGINAL (Lua)
                lines.AddRange(conflicts.Where(l => l.StartsWith(m.Name + " and ", StringComparison.OrdinalIgnoreCase)));
                if (lines.Count > 0) notes[m.Name] = lines;
            }
            return notes;
        }

        // HP1: the slots saved with another set of mods than the enabled one.
        public List<string> SlotNotices() => Game == 1 ? ModsNotice.Lines(Root, Load(), PhoneFolders.Hp1SaveDir(_documents)) : new();

        // HP1: the maps the enabled mods add ("Start map" next to Play: StartMap.PlayArgs' --map); none: no choice shown.
        public List<(string Mod, string Map)> StartMaps() => Game == 1 ? StartMap.Added(Root, DataDir) : new();

        // ── adding ────────────────────────────────────────────────────────────────────────────────────────────────
        // A folder, a .zip or one game file, copied on a worker thread. The job's Total is the size to show, Done what is
        // written; Cancel stops it with nothing added; Error is the sentence for the player; Result the new mod's name,
        // added switched off. .7z / .rar: refused (ModInstall.UnpackFirst).
        public ImportJob Add(string source) => Start(job => AddNow(source, job));

        // A picked file the system gives only as a stream (Android): kept in cacheDir while it is unpacked.
        public ImportJob Add(Stream file, string fileName, string cacheDir) => Add(() => file, fileName, cacheDir);

        // ...opened by the job itself, so a provider that fails to open it is a refusal like any other.
        public ImportJob Add(Func<Stream> open, string fileName, string cacheDir) => Start(job =>
        {
            using var picked = open();
            string name = Path.GetFileName(fileName), temp = Path.Combine(cacheDir, "mod-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(temp);
                if (Path.GetExtension(name).ToLowerInvariant() is ".7z" or ".rar") throw new InvalidDataException(ModInstall.UnpackFirst);
                using (var to = File.Create(Path.Combine(temp, name)))
                    Copy(picked, to, job);
                AddNow(Path.Combine(temp, name), job);
            }
            finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
        });

        // A picked folder the system gives only as a tree (Android): staged in cacheDir under the mod's name.
        public ImportJob Add(IGameTree folder, string name, string cacheDir) => Start(job =>
        {
            string temp = Path.Combine(cacheDir, "mod-" + Guid.NewGuid().ToString("N"));
            try
            {
                string staged = Path.Combine(temp, Path.GetFileName(name));
                Directory.CreateDirectory(staged);
                foreach (var (path, _) in folder.Files())
                {
                    string[] parts = path.Split('/');
                    if (parts.Any(p => p.Length == 0 || p is "." or ".." || p.IndexOfAny(new[] { '\\', '\0' }) >= 0))
                        throw new InvalidDataException("The folder has a file with a name that cannot be copied: " + path);
                    string to = Path.Combine(staged, Path.Combine(parts));
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    using var src = folder.Open(path);
                    using var dst = File.Create(to);
                    Copy(src, dst, job);
                }
                AddNow(staged, job);
            }
            finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
        });

        // Into the cache, before the add proper (not counted in Done); Cancel stops it too.
        static void Copy(Stream from, Stream to, ImportJob job)
        {
            byte[] buffer = new byte[1 << 16];
            for (int n; (n = from.Read(buffer, 0, buffer.Length)) > 0;)
            {
                if (job.Cancel) throw new OperationCanceledException();
                to.Write(buffer, 0, n);
            }
        }

        void AddNow(string source, ImportJob job)
        {
            job.Result = ModInstall.Add(Root, source, systemTar: false, new ModInstall.Watch(
                Total: n => { job.SetTotal(n); job.Checked = true; }, Added: job.Add, Cancelled: () => job.Cancel, Free: () => FreeSpace(Root)));
        }

        static long? FreeSpace(string path)
        {
            try { return new DriveInfo(Path.GetFullPath(path)).AvailableFreeSpace; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        }

        static ImportJob Start(Action<ImportJob> add)
        {
            var job = new ImportJob();
            Interlocked.Increment(ref _adding);
            new Thread(() =>
            {
                Exception failed = null;
                try { add(job); }
                catch (Exception e) { failed = e; }
                Interlocked.Decrement(ref _adding);
                if (failed is null) job.Finished = true;
                else if (failed is OperationCanceledException) job.Dismiss();
                else
                {
                    Console.WriteLine($"[Mods] not added: {failed.GetType().Name}: {failed.Message}");
                    job.Refuse(failed is InvalidDataException ? failed.Message : "Could not add the mod: " + failed.Message);
                }
            })
            { IsBackground = true }.Start();
            return job;
        }
    }
}
