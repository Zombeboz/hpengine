using System;
using System.Collections.Generic;
using System.Text;

namespace HPEngine.Lua
{
    /// <summary>Bounds what mods can make the log grow by, whoever writes the lines for them: the log is a file on the player's disk. From the game-logic thread only.</summary>
    public sealed class LogLimit
    {
        /// <summary>Characters of one text, and what one source may write within a second.</summary>
        public const int MaxText = 4000, MaxLines = 200, MaxBytes = 64 << 10;
        const string Cutoff = " ... (cut)";

        sealed class Second
        {
            public long Start;
            public int Lines, Bytes;
            public bool Told;
        }

        readonly Func<long> _clock;
        readonly Dictionary<string, Second> _sources = new(StringComparer.OrdinalIgnoreCase);

        /// <param name="clock">Real time in milliseconds.</param>
        public LogLimit(Func<long> clock = null) => _clock = clock ?? (() => Environment.TickCount64);

        public static string Cut(string text)
        {
            if (text.Length <= MaxText) return text;
            int end = MaxText - Cutoff.Length;
            return text.Substring(0, char.IsHighSurrogate(text[end - 1]) ? end - 1 : end) + Cutoff;
        }

        /// <summary>Hands the line on, or once in a second that something is left out. source: what its lines begin with, also that one. Empty: lines of the engine for any mod.</summary>
        public void Write(string source, string text, Action<string> log)
        {
            if (!_sources.TryGetValue(source, out var second)) _sources[source] = second = new Second();
            long now = _clock();
            if (now - second.Start >= 1000) (second.Start, second.Lines, second.Bytes, second.Told) = (now, 0, 0, false);
            text = Cut(text);
            int bytes = Encoding.UTF8.GetByteCount(text);
            if (second.Lines < MaxLines && second.Bytes + bytes <= MaxBytes)
            {
                second.Lines++;
                second.Bytes += bytes;
                log(source + text);
            }
            else if (!second.Told)
            {
                second.Told = true;
                log($"{(source.Length == 0 ? "[lua] " : source)}too much output: the rest of this second is not logged (at most {MaxLines} lines and {MaxBytes >> 10} KB)");
            }
        }
    }
}
