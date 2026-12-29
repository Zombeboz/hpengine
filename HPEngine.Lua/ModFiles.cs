using System;
using System.IO;
using System.Linq;
using System.Text;

namespace HPEngine.Lua
{
    /// <summary>The one way to the files of a mod folder: main.lua, what require names, and mod.ini.</summary>
    static class ModFiles
    {
        public const string Main = "main.lua", Manifest = "mod.ini";

        /// <summary>The name, as it is on disk, of the file directly in the folder that has this name in any case, or null.</summary>
        public static string Find(string dir, string name) => !Directory.Exists(dir) ? null
            : Directory.EnumerateFiles(dir).Select(Path.GetFileName).FirstOrDefault(file => file.Equals(name, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Reads a file of the mod, named with / between folders. Throws an IOException if the name leads anywhere else, also through a link, and
        /// if the file has more than maxBytes. dir: a full path without a separator at its end.
        /// </summary>
        public static string Read(string dir, string name, int maxBytes)
        {
            string path = dir;
            foreach (string part in name.Split('/'))
            {
                // Windows drops dots and spaces at the end of a name, so ".. " would be "..".
                bool valid = part.Length > 0 && !part.EndsWith('.') && !part.EndsWith(' ') && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
                if (!valid || part.Contains('\\') || part.Contains(':'))
                    throw new IOException($"'{name}' is not a file name inside the mod");
                path = Path.Combine(path, part);
                if (new FileInfo(path).LinkTarget != null) throw new IOException($"'{name}' goes through a link");
            }
            // Device names (nul, con) have another full path on some Windows versions.
            if (Path.GetFullPath(path) != path || !File.Exists(path)) throw new FileNotFoundException($"no file '{name}' in this mod");
            // Not opened: on Unix a pipe or a device looks like this too, and opening one can wait without end.
            if (new FileInfo(path).Length == 0) return "";
            // Shared, because the player's editor may still hold the file open.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new MemoryStream();
            var buffer = new byte[16 * 1024];
            // It may grow while it is read, so its length says nothing.
            while (file.Read(buffer, 0, (int)Math.Min(buffer.Length, maxBytes + 1 - bytes.Length)) is > 0 and var count)
            {
                bytes.Write(buffer, 0, count);
                if (bytes.Length > maxBytes) throw new IOException($"'{name}' is larger than {maxBytes >> 10} KB");
            }
            bytes.Position = 0;
            using var reader = new StreamReader(bytes, Encoding.UTF8);
            return reader.ReadToEnd();
        }
    }
}
