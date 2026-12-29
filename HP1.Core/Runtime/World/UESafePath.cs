using System;
using System.IO;
using System.Text;

namespace HP1.UEScript
{
    // NOT ORIGINAL (Lua): the original gives a file name of a script to Windows as it is, so a script could reach every file of the
    // computer. With mods of strangers, a value they stored may become such a name later. Asked only while a Lua mod is loaded (UEModGuard.Loaded):
    // without one every name goes the way it always did.
    public static class UESafePath
    {
        /// <summary>Whether a script may name this file: without Lua mods any, with them one file name with its extension and without a folder, which Windows takes literally and a disk can hold.</summary>
        public static bool Allows(string name) => !UEModGuard.Loaded || IsPlain(name);

        /// <summary>The rule itself.</summary>
        public static bool IsPlain(string name)
            => !string.IsNullOrEmpty(name) && name is not ("." or "..") && name.IndexOfAny(Separators) < 0 && IsLiteral(name);

        /// <summary>
        /// The full path of the file `name`, relative to the folder `from`, if it is inside `folder` or a folder below it, else null. Both
        /// kinds of slash separate folders. In any letter case, as Windows compares them.
        /// </summary>
        public static string Inside(string folder, string from, string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > MaxLength || Array.IndexOf(Separators, name[0]) >= 0) return null;
            string[] parts = name.Split(Separators);
            foreach (string part in parts)
                if (part is not ("" or "." or "..") && !IsLiteral(part)) return null;
            if (parts[^1] is "" or "." or "..") return null;
            string full = Path.GetFullPath(Path.Combine(from, string.Join(Path.DirectorySeparatorChar, parts)));
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
        }

        /// <summary>The longest path of Windows.</summary>
        const int MaxLength = 32767;
        /// <summary>The longest file name, in UTF-8 bytes: Windows counts characters, other systems bytes.</summary>
        const int MaxNameLength = 255;
        static readonly char[] Separators = { '\\', '/' };

        // Not too long, no drive letter or stream (':'), no wildcard, no control character, no end that Windows drops, no device.
        static bool IsLiteral(string part)
        {
            if (Encoding.UTF8.GetByteCount(part) > MaxNameLength) return false;
            foreach (char c in part)
                if (c < ' ' || c is ':' or '*' or '?' or '"' or '<' or '>' or '|') return false;
            return part[^1] is not ('.' or ' ') && !IsDevice(part);
        }

        // Windows takes "nul", "NUL.txt" and "nul .txt" for the device.
        static bool IsDevice(string part)
        {
            int dot = part.IndexOf('.');
            string stem = (dot < 0 ? part : part.Substring(0, dot)).TrimEnd(' ').ToUpperInvariant();
            return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$"
                || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                    && stem[3] is (>= '0' and <= '9') or '\u00b9' or '\u00b2' or '\u00b3';
        }
    }
}
