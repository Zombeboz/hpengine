using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace HPEngine.Lua
{
    /// <summary>A mod.ini that cannot be used. The message is for the player.</summary>
    public sealed class ManifestException : Exception
    {
        public ManifestException(string message) : base(message) { }
    }

    /// <summary>What a mod says about itself in its mod.ini. Only what is wrong with the file itself is an error here: whether the mod runs is up to LuaHost.</summary>
    /// <param name="Name">For display only. The folder name is what identifies a mod.</param>
    /// <param name="Games">HP1, HP2, HP3.</param>
    /// <param name="Requires">Folder names of mods that must be loaded before this one.</param>
    /// <param name="Hosts">name or name:port, as NetworkHost.Entry writes them, each once: what the mod asks to reach over the network.</param>
    public sealed record ModManifest(string Name, string Version, string Author, string Description, IReadOnlyList<string> Games, int ApiVersion,
        IReadOnlyList<string> Requires, bool StopOnError, IReadOnlyList<string> Hosts)
    {
        /// <summary>The version of the commands for scripts.</summary>
        public const int CurrentApi = 1;
        const int MaxBytes = 64 * 1024, MaxField = 200;
        /// <summary>The player sees all of them when they allow the mod to use the network.</summary>
        const int MaxHosts = 10;
        static readonly string[] AllGames = { "HP1", "HP2", "HP3" };

        /// <summary>
        /// Reads mod.ini. Without one, or for what it does not say, the defaults hold. The rest of a file for a later ApiVersion may follow rules
        /// that are not known here: then only the texts are read.
        /// </summary>
        public static ModManifest Read(string modDir)
        {
            var manifest = new ModManifest(new DirectoryInfo(modDir).Name, "", "", "", new[] { "HP2" }, 1, Array.Empty<string>(), false, Array.Empty<string>());
            string[] lines;
            try
            {
                if (ModFiles.Find(modDir, ModFiles.Manifest) is not string file) return manifest;
                lines = ModFiles.Read(Path.TrimEndingDirectorySeparator(Path.GetFullPath(modDir)), file, MaxBytes).Split('\n');
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new ManifestException("mod.ini cannot be read: " + e.Message); }
            var values = Values(lines).ToList();
            foreach (var (line, name, key, value) in values.Where(v => v.Name == "[mod]apiversion"))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int api) || api < 1) throw Bad(line, key, "a whole number from 1", value);
                manifest = manifest with { ApiVersion = api };
            }
            bool known = manifest.ApiVersion <= CurrentApi;
            var hosts = new List<string>();
            foreach (var (line, name, key, value) in values)
            {
                switch (name)
                {
                    case "[mod]name": if (value.Length > 0) manifest = manifest with { Name = Cut(value) }; break;
                    case "[mod]version": manifest = manifest with { Version = Cut(value) }; break;
                    case "[mod]author": manifest = manifest with { Author = Cut(value) }; break;
                    case "[mod]description": manifest = manifest with { Description = Cut(value) }; break;
                    case "[mod]game" when known:
                        var games = List(value).Select(game => game.ToUpperInvariant()).Distinct().ToArray();
                        if (games.Length == 0 || games.Any(game => !AllGames.Contains(game)))
                            throw Bad(line, key, "HP1, HP2 or HP3", games.FirstOrDefault(game => !AllGames.Contains(game)) ?? value);
                        manifest = manifest with { Games = games };
                        break;
                    case "[mod]requires" when known: manifest = manifest with { Requires = List(value) }; break;
                    case "[mod]onerror" when known:
                        bool stop = value.Equals("stop", StringComparison.OrdinalIgnoreCase);
                        if (!stop && !value.Equals("continue", StringComparison.OrdinalIgnoreCase)) throw Bad(line, key, "continue or stop", value);
                        manifest = manifest with { StopOnError = stop };
                        break;
                    case "[network]host" when known:
                        if (!IsHost(value) || NetworkHost.Entry(value) is not string host) throw Bad(line, key, "a name or name:port", value);
                        if (!hosts.Contains(host)) hosts.Add(host);
                        if (hosts.Count > MaxHosts) throw new ManifestException($"mod.ini, line {line}: a mod can list at most {MaxHosts} hosts");
                        break;
                }
            }
            return manifest with { Hosts = hosts };
        }

        /// <summary>The number of the line, "[section]key" in lower case, the key as written, and the value.</summary>
        static IEnumerable<(int Line, string Name, string Key, string Value)> Values(string[] lines)
        {
            string section = "";
            for (int i = 0; i < lines.Length; i++)
            {
                string line = Clean(lines[i]);
                if (line.StartsWith('[') && line.EndsWith(']')) section = line.ToLowerInvariant();
                int equals = line.IndexOf('=');
                if (equals < 0 || line[0] is ';' or '#' or '[') continue;
                string key = line.Substring(0, equals).Trim();
                yield return (i + 1, section + key.ToLowerInvariant(), key, line.Substring(equals + 1).Trim());
            }
        }

        static ManifestException Bad(int line, string key, string allowed, string given) => new($"mod.ini, line {line}: {key} must be {allowed}, not '{Cut(given)}'");

        static string[] List(string value) => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        /// <summary>Without what could break a line of the log, do something to a terminal, or hide or turn round text.</summary>
        internal static string Clean(string line) => string.Concat(line.EnumerateRunes().Where(c => Rune.GetUnicodeCategory(c)
            is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))).Trim();

        internal static string Cut(string text)
            => text.Length <= MaxField ? text : text.Substring(0, char.IsHighSurrogate(text[MaxField - 1]) ? MaxField - 1 : MaxField);

        /// <summary>A name, an IPv4 address or an IPv6 address in brackets, with or without a port.</summary>
        static bool IsHost(string value)
        {
            int colon = value.IndexOf(':', Math.Max(0, value.IndexOf(']')));
            string name = colon < 0 ? value : value.Substring(0, colon);
            bool known = name.StartsWith('[') && name.EndsWith(']')
                ? Uri.CheckHostName(name.Substring(1, name.Length - 2)) == UriHostNameType.IPv6
                : Uri.CheckHostName(name) is UriHostNameType.Dns or UriHostNameType.IPv4;
            return known && (colon < 0 || int.TryParse(value.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is > 0 and < 65536);
        }
    }
}
