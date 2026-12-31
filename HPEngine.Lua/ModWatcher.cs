using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace HPEngine.Lua
{
    /// <summary>
    /// Tells which mods have changed on disk: a .lua file anywhere in the folder, or its mod.ini. A notice of the system, which comes on another
    /// thread, only says that it is time to look. What counts is a comparison of the files' times and sizes, made in TakeChanged. A change is reported once the
    /// files have been quiet for a moment, because editors write them in parts, or write a new file and rename it. Nothing here throws.
    /// </summary>
    public sealed class ModWatcher : IDisposable
    {
        /// <summary>Milliseconds without a further change before one is reported; when a file is empty or gone, which may be half of a save; and at most, when one cannot be read.</summary>
        const int Quiet = 150, QuietIfEmpty = 250, QuietIfLocked = 2000;
        const int MaxRestarts = 3;

        sealed class Folder
        {
            public LuaModSource Mod;
            /// <summary>Of the folder, and of the one it is in: the first goes along with a folder that is moved away.</summary>
            public FileSystemWatcher Notices, ParentNotices;
            /// <summary>Set by the notices, taken by TakeChanged: something changed, notices were lost, there may be another folder of that name.</summary>
            public int Noticed, Failed, Replaced;
            /// <summary>How often the notices were switched on again without one coming since.</summary>
            public int Restarts;
            /// <summary>The files as last reported, and as they are while a change waits (else null), and since when they are so.</summary>
            public Dictionary<string, (DateTime Time, long Length)> Known, Waiting;
            public long Since;
        }

        readonly List<Folder> _folders = new();
        readonly Action<string> _log;
        const NotifyFilters Kinds = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size;

        public ModWatcher(IReadOnlyList<LuaModSource> mods, Action<string> log)
        {
            _log = log;
            foreach (var mod in mods)
            {
                var folder = new Folder { Mod = mod };
                _folders.Add(folder);
                WatchParent(folder);
                Watch(folder);
                folder.Known = Look(folder);   // after the notices are on: nothing falls between
            }
        }

        /// <summary>The names of the mods to load again. To call every tick: it looks at a few flags per mod until a notice comes.</summary>
        public IReadOnlyList<string> TakeChanged()
        {
            List<string> changed = null;
            foreach (var folder in _folders)
            {
                if (IsSet(ref folder.Replaced))
                {
                    folder.Restarts = 0;
                    if (Directory.Exists(folder.Mod.Dir)) Watch(folder);   // else another notice comes when it is back
                    Compare(folder);
                }
                else if (IsSet(ref folder.Failed))
                {
                    Restart(folder);
                    Compare(folder);
                }
                else if (IsSet(ref folder.Noticed))
                {
                    folder.Restarts = 0;
                    Compare(folder);
                }
                if (folder.Waiting == null || Environment.TickCount64 - folder.Since < Wait(folder)) continue;
                if (Compare(folder)) continue;   // the system may tell of the last part of a save late
                folder.Known = folder.Waiting;
                folder.Waiting = null;
                (changed ??= new()).Add(folder.Mod.Name);
            }
            return changed ?? (IReadOnlyList<string>)Array.Empty<string>();
        }

        public void Dispose()
        {
            foreach (var folder in _folders)
            {
                folder.Notices?.Dispose();
                folder.ParentNotices?.Dispose();
            }
        }

        static bool IsSet(ref int flag) => Volatile.Read(ref flag) != 0 && Interlocked.Exchange(ref flag, 0) != 0;

        /// <summary>Looks at the files. Whether they are not as they were the last time; if so, the wait begins again.</summary>
        bool Compare(Folder folder)
        {
            var files = Look(folder);
            if (Same(files, folder.Waiting ?? folder.Known)) return false;
            folder.Waiting = Same(files, folder.Known) ? null : files;   // null: a file came and went
            folder.Since = Environment.TickCount64;
            return true;
        }

        static bool Same(Dictionary<string, (DateTime, long)> a, Dictionary<string, (DateTime, long)> b)
            => a.Count == b.Count && a.All(file => b.TryGetValue(file.Key, out var other) && other == file.Value);

        static int Wait(Folder folder)
        {
            // An empty file is not opened, as in ModFiles.Read.
            var changed = folder.Waiting.Where(file => !folder.Known.TryGetValue(file.Key, out var known) || known != file.Value).ToArray();
            if (changed.Any(file => file.Value.Length > 0 && !CanRead(file.Key))) return QuietIfLocked;
            return changed.Any(file => file.Value.Length == 0) || folder.Known.Keys.Any(file => !folder.Waiting.ContainsKey(file)) ? QuietIfEmpty : Quiet;
        }

        static bool CanRead(string file)
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>Links are skipped, as require refuses them.</summary>
        static readonly EnumerationOptions Inside = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };

        static Dictionary<string, (DateTime, long)> Look(Folder folder)
        {
            var files = new Dictionary<string, (DateTime, long)>();
            string dir = folder.Mod.Dir;
            try
            {
                foreach (string file in Directory.EnumerateFiles(dir, "*", Inside))
                {
                    if (!Counts(Path.GetRelativePath(dir, file))) continue;
                    var info = new FileInfo(file);   // asked for anew: what comes with the listing can be old while the file is written
                    if (info.Exists) files[file] = (info.LastWriteTimeUtc, info.Length);
                }
            }
            catch (Exception) { }   // the folder is gone, or a file went while we looked: a notice follows
            return files;
        }

        static bool Counts(string name)
            => name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) || name.Equals(ModFiles.Manifest, StringComparison.OrdinalIgnoreCase);

        // ---- the system's notices ----

        void Watch(Folder folder)
        {
            folder.Notices?.Dispose();
            folder.Notices = null;
            try
            {
                var notices = folder.Notices = new FileSystemWatcher(folder.Mod.Dir)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = Kinds,
                };
                // A folder can come or go with files in it, so any name counts there.
                FileSystemEventHandler any = (_, _) => Volatile.Write(ref folder.Noticed, 1);
                notices.Created += any;
                notices.Deleted += any;
                notices.Renamed += (_, _) => Volatile.Write(ref folder.Noticed, 1);
                notices.Changed += (_, e) => { if (e.Name == null || Counts(e.Name)) Volatile.Write(ref folder.Noticed, 1); };
                // Only a flag: the system may refuse inside the line below, and switching on again here would never end.
                notices.Error += (_, _) => Volatile.Write(ref folder.Failed, 1);
                notices.EnableRaisingEvents = true;
            }
            catch (Exception e) { NotWatched(folder, e.Message); }
        }

        /// <summary>Tells when the mod's folder is moved away, and when there is another in its place. That is how a mod is updated by hand.</summary>
        void WatchParent(Folder folder)
        {
            string dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Mod.Dir)), name = Path.GetFileName(dir);
            if (Path.GetDirectoryName(dir) is not string parent) return;   // a whole drive
            try
            {
                var notices = folder.ParentNotices = new FileSystemWatcher(parent) { NotifyFilter = NotifyFilters.DirectoryName };
                void Seen(string changed)
                {
                    if (name.Equals(changed, StringComparison.OrdinalIgnoreCase)) Volatile.Write(ref folder.Replaced, 1);
                }
                notices.Created += (_, e) => Seen(e.Name);
                notices.Deleted += (_, e) => Seen(e.Name);
                notices.Renamed += (_, e) => { Seen(e.OldName); Seen(e.Name); };
                notices.Error += (_, _) => Volatile.Write(ref folder.Replaced, 1);
                notices.EnableRaisingEvents = true;
            }
            catch (Exception e) { _log($"[lua] [{folder.Mod.Name}] if its folder is replaced, type luareload in the console ({e.Message})"); }
        }

        /// <summary>Notices were lost, or there will be no more: tries to go on, a few times.</summary>
        void Restart(Folder folder)
        {
            if (folder.Notices == null) return;
            bool gone = folder.ParentNotices != null && !Directory.Exists(folder.Mod.Dir);   // the parent tells when it is back
            if (gone || folder.Restarts++ == MaxRestarts)
            {
                folder.Notices.Dispose();
                folder.Notices = null;
                if (!gone) NotWatched(folder, "the system refuses to tell of them");
                return;
            }
            try
            {
                folder.Notices.EnableRaisingEvents = false;
                folder.Notices.EnableRaisingEvents = true;
            }
            catch (Exception) { Volatile.Write(ref folder.Failed, 1); }
        }

        void NotWatched(Folder folder, string why)
            => _log($"[lua] [{folder.Mod.Name}] changes of its files are not noticed: type luareload in the console after a change ({why})");
    }
}
