// ONE OWNER OF A PACKAGE FILE'S BYTES IN MEMORY (NOT ORIGINAL, memory only; DECISIONS 2026-12-29 "One copy of a package
// file"). Every reader that keeps a whole package file (UEPackageReader and the catalogues, mesh bounds and linker built on
// it, the collision loader's map, the HP3 linker walk and class defaults) used to read its own copy: the System packages
// were in memory 4 times in HP1 and 5 times in HP2.
//
// READ ONLY BY CONTRACT: the array is shared, so no holder may write into it. Every one of them copies out of it (RawReader,
// UETaggedProperties.Archive, Buffer.BlockCopy, AsSpan().ToArray()); VerifyUnwritten is the judge (SelfTest
// package_file_bytes_have_one_owner).
//
// Held weakly: a file lives as long as its users, as each private copy did, and is read again when the last one is gone
// (exactly when it was read before). Keyed by the physical file (UEClassRegistry.PhysicalPath: the mod working copy links the
// install's files) with its length and write time: a file written since is read again.
using System;
using System.Collections.Generic;
using System.IO;

namespace HP1.UEScript
{
    public static class UEPackageBytes
    {
        sealed class Entry { public WeakReference<byte[]> Bytes; public long Length; public DateTime Written; }
        static readonly Dictionary<string, Entry> s_files = new(StringComparer.Ordinal);

        public static byte[] Read(string path)
        {
            string key = HP1.Core.UEClassRegistry.PhysicalPath(path);
            var info = new FileInfo(key);
            if (!info.Exists) return File.ReadAllBytes(path);   // throws the reader's usual exception
            long length = info.Length; DateTime written = info.LastWriteTimeUtc;   // taken before the read: a write after it is seen next time
            if (Held(key, length, written) is { } have) return have;
            // Outside the lock: a reader of another file never waits for this one. Two first readers of one file both read
            // it, and the second takes the first's copy.
            byte[] read = File.ReadAllBytes(key);
            lock (s_files)
            {
                if (Held(key, length, written) is { } first) return first;
                s_files[key] = new Entry { Bytes = new WeakReference<byte[]>(read), Length = length, Written = written };
                return read;
            }
        }

        static byte[] Held(string key, long length, DateTime written)
        {
            lock (s_files)
                return s_files.TryGetValue(key, out Entry e) && e.Length == length && e.Written == written && e.Bytes.TryGetTarget(out byte[] b) ? b : null;
        }

        // The judge of the read-only contract: every shared array still in memory against its file. Returns how many were
        // compared; throws on the first difference.
        public static int VerifyUnwritten()
        {
            var live = new List<(string Path, Entry E, byte[] B)>();
            lock (s_files) foreach (var kv in s_files) if (kv.Value.Bytes.TryGetTarget(out byte[] b)) live.Add((kv.Key, kv.Value, b));
            int n = 0;
            foreach (var (path, e, b) in live)
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length != e.Length || info.LastWriteTimeUtc != e.Written) continue;   // the file changed, not the array
                if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(b)) throw new InvalidOperationException("a shared package file was written in memory: " + path);
                n++;
            }
            return n;
        }
    }
}
