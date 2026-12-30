// NOT ORIGINAL (DECISIONS 2026-12-29 "Android: start screen, game import, touch, lifecycle"): a phone's game import. The
// player names a folder of an installed PC game (Android: the system folder picker, android/AndroidImport.cs) and the
// app copies it into its own files as hp1 / hp2 / hp3, where the start screen (MobileShell.cs) finds it.
//
// The copy goes to a staging folder beside the target (.import-<name>) and becomes the game folder by one rename, so a
// stopped copy never looks like a game. The game's System folder is copied first and the staging folder is then asked the
// start screen's own question (MobileShell.WhyNot: the launcher's rules, InstallRoot / Hp3Scope), so a wrong folder is
// refused after the first megabytes and not after the whole copy.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace HPEngine.Packaging
{
    // A folder tree to import: every file below it, '/'-separated relative paths in the tree's own spelling.
    public interface IGameTree
    {
        IEnumerable<(string Path, long Size)> Files();
        Stream Open(string path);
    }

    public sealed class DirectoryTree : IGameTree
    {
        readonly string _root;
        public DirectoryTree(string root) => _root = Path.GetFullPath(root);
        public IEnumerable<(string Path, long Size)> Files() =>
            Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
                .Select(f => (Path.GetRelativePath(_root, f).Replace(Path.DirectorySeparatorChar, '/'), new FileInfo(f).Length));
        public Stream Open(string path) => File.OpenRead(Path.Combine(_root, path));
    }

    // One import, written by its worker thread and read by the start screen's frame.
    public sealed class ImportJob
    {
        long _done, _total;
        public long Done => Interlocked.Read(ref _done);
        public long Total => Interlocked.Read(ref _total);
        internal void Add(long n) => Interlocked.Add(ref _done, n);
        internal void SetTotal(long n) => Interlocked.Exchange(ref _total, n);
        public volatile bool Checked;     // the folder was recognised as the game; the rest is being copied
        public volatile bool Finished;    // the worker ended: Error null and Cancelled false means the game is in place
        public volatile bool Cancel;      // asked by the player
        public volatile bool Cancelled;   // nothing was imported and nothing is wrong (the picker was closed, Cancel)
        public volatile string Error;     // an English sentence for the player
        public volatile string Result;    // a mod's add (PhoneMods): the name it was added under
        public void Refuse(string error) { Error = error; Finished = true; }
        public void Dismiss() { Cancelled = true; Finished = true; }
    }

    public static class GameImport
    {
        public const string StagingPrefix = ".import-";
        public static string Staging(string target) =>
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target)), StagingPrefix + Path.GetFileName(target));

        // What a stopped import left in `documents` (the app was closed during a copy): removed when the start screen opens.
        public static void RemoveStale(string documents)
        {
            if (!Directory.Exists(documents)) return;
            foreach (string d in Directory.EnumerateDirectories(documents, StagingPrefix + "*"))
            {
                Console.WriteLine($"[Import] removing an unfinished copy: {d}");
                Directory.Delete(d, true);
            }
        }

        // A path of the tree as a path below `root`, or null for a name that would leave it.
        static string Below(string root, string path)
        {
            string[] parts = path.Split('/');
            if (parts.Any(p => p.Length == 0 || p is "." or ".." || p.IndexOfAny(new[] { '\\', '\0' }) >= 0)) return null;
            return Path.Combine(root, Path.Combine(parts));
        }

        static bool InSystem(string path) => path.StartsWith("system/", StringComparison.OrdinalIgnoreCase);
        public static string Megabytes(long bytes) => $"{(bytes + 524288) / 1048576} MB";

        // Copies `tree` to `target` (which must not exist). whyNot: null when the folder it is given is the wanted game,
        // else what it lacks. free: the bytes free where `target` goes (null: not known, not checked).
        // Runs on the caller's thread until the job is Finished; never throws.
        public static void Run(IGameTree tree, string target, Func<string, string> whyNot, ImportJob job, Func<long?> free = null)
        {
            string staging = Staging(target);
            try
            {
                if (Directory.Exists(target)) { job.Refuse($"The folder {Path.GetFileName(target)} is already there."); return; }
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
                var files = tree.Files().OrderBy(f => InSystem(f.Path) ? 0 : 1).ToList();   // System first; the rest in the tree's order
                long total = files.Sum(f => f.Size);
                job.SetTotal(total);
                Console.WriteLine($"[Import] {Path.GetFileName(target)}: {files.Count} files, {Megabytes(total)}");
                Directory.CreateDirectory(staging);
                byte[] buffer = new byte[1 << 20];
                bool recognised = false;
                void Recognise()
                {
                    recognised = true;
                    string why = whyNot(staging);
                    if (why is not null) throw new NotThisGame(why.Length == 0 ? "it is empty" : why);
                    job.Checked = true;
                    Console.WriteLine($"[Import] recognised after {Megabytes(job.Done)}; copying the rest");
                    // twice the margin a save and the settings need is not known; the copy itself must fit
                    if (free?.Invoke() is long room && room < total - job.Done)
                        throw new IOException($"Not enough free space: {Megabytes(total - job.Done)} needed, {Megabytes(room)} free.");
                }
                foreach (var (path, _) in files)
                {
                    if (job.Cancel) { Directory.Delete(staging, true); Console.WriteLine("[Import] cancelled"); job.Dismiss(); return; }
                    if (!recognised && !InSystem(path))
                    {
                        // the game's other top folders must be there for the question (InstallRoot.Missing: System and Maps)
                        foreach (var (other, _) in files)
                            if (other.IndexOf('/') is int cut and > 0 && Below(staging, other[..cut]) is string top) Directory.CreateDirectory(top);
                        Recognise();
                    }
                    string to = Below(staging, path) ?? throw new IOException($"The folder has a file with a name that cannot be copied: {path}");
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    using var src = tree.Open(path);
                    using var dst = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
                    for (int n; (n = src.Read(buffer, 0, buffer.Length)) > 0;)
                    {
                        dst.Write(buffer, 0, n);
                        job.Add(n);
                        if (job.Cancel) break;
                    }
                }
                if (job.Cancel) { Directory.Delete(staging, true); Console.WriteLine("[Import] cancelled"); job.Dismiss(); return; }
                if (!recognised) Recognise();   // a folder with nothing but System (or nothing at all)
                Directory.Move(staging, target);
                Console.WriteLine($"[Import] done: {target}, {Megabytes(job.Done)}");
                job.Finished = true;
            }
            catch (Exception e)
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                Console.WriteLine($"[Import] refused: {e.GetType().Name}: {e.Message}");
                job.Refuse(e is NotThisGame ? $"The chosen folder is not this game ({e.Message})." : e is IOException ? e.Message : $"The copy failed ({e.GetType().Name}: {e.Message}).");
            }
        }

        sealed class NotThisGame : Exception { public NotThisGame(string why) : base(why) { } }
    }
}
