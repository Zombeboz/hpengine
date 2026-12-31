using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;

namespace HPEngine.Lua
{
    /// <summary>Names of hosts in the one form that is stored, compared and connected to.</summary>
    static class NetworkHost
    {
        const int MaxName = 253;

        public static bool IsThisPc(string host) => host is "localhost" or "127.0.0.1" or "[::1]";

        /// <summary>
        /// Lower case, other alphabets as xn--, no dot at the end, IPv4 addresses with four decimal numbers however they were written, IPv6 ones
        /// in brackets. Null for what is no host, or could be read in two ways.
        /// </summary>
        public static string Normal(string host)
        {
            // Each step can uncover another: wide digits turn into plain ones, and those into an address.
            for (int step = 0; step < 5; step++)
            {
                if (host.Contains('%') || !Uri.TryCreate("http://" + host + "/", UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || !uri.IsDefaultPort || uri.PathAndQuery != "/" || uri.Fragment.Length > 0) return null;
                string next;
                try { next = uri.IdnHost.ToLowerInvariant(); }
                catch (UriFormatException) { return null; }
                if (uri.HostNameType == UriHostNameType.IPv6) return IPAddress.TryParse(next, out var address) ? $"[{address}]" : null;
                if (next.EndsWith('.')) next = next.Substring(0, next.Length - 1);
                if (next != host)
                {
                    host = next;
                    continue;
                }
                bool letters = next.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
                // A name that ends in a number is an address to some systems and a name to others.
                return letters && next.Length <= MaxName && (uri.HostNameType == UriHostNameType.IPv4 || !char.IsAsciiDigit(next[next.LastIndexOf('.') + 1])) ? next : null;
            }
            return null;
        }

        /// <summary>The normal form of name or name:port, or null.</summary>
        public static string Entry(string value)
        {
            int colon = value.IndexOf(':', Math.Max(0, value.IndexOf(']')));
            return Normal(colon < 0 ? value : value.Substring(0, colon)) is not string host ? null
                : colon < 0 ? host : ushort.TryParse(value.AsSpan(colon + 1), System.Globalization.NumberStyles.None, null, out ushort port) && port > 0 ? $"{host}:{port}" : null;
        }

        /// <summary>An entry without a port means the usual one of http or https.</summary>
        public static bool IsListed(IReadOnlyList<string> hosts, string host, int port, bool usual) => hosts.Contains($"{host}:{port}") || usual && hosts.Contains(host);
    }

    /// <summary>
    /// Which mods the player has allowed to use the network, each with the hosts that were on its list then. Kept in a file of HPEngine's data folder,
    /// which no script and no mod can name. What cannot be read there is not allowed. Whether it is really the player who allows is checked before (LuaDriver).
    /// </summary>
    public sealed class NetworkPermissions
    {
        const int MaxBytes = 1 << 20;

        readonly string _path;
        readonly Action<string> _log;
        Dictionary<string, string[]> _allowed;

        public NetworkPermissions(string storePath, Action<string> log) => (_path, _log) = (storePath, log);

        /// <summary>Read when it is first needed.</summary>
        Dictionary<string, string[]> Allowed => _allowed ??= Read();

        public bool IsApproved(string mod, IReadOnlyList<string> hosts) => hosts.Count > 0 && Allowed.TryGetValue(mod, out var allowed) && allowed.ToHashSet().SetEquals(hosts);

        /// <summary>False if that could not be stored: it holds until the game ends.</summary>
        public bool Allow(string mod, IReadOnlyList<string> hosts)
        {
            Allowed[mod] = hosts.ToArray();
            return Write();
        }

        /// <summary>False if that could not be stored: the mod is allowed again when the game starts the next time.</summary>
        public bool Deny(string mod) => !Allowed.Remove(mod) || Write();

        /// <summary>To call when a mod is loaded. If it was allowed and its list is another one now, it is not any more, also not when the old list comes back. stored:
        /// as Deny returns it.</summary>
        public bool WithdrawIfChanged(string mod, IReadOnlyList<string> hosts, out bool stored)
        {
            stored = true;
            if (!Allowed.ContainsKey(mod) || IsApproved(mod, hosts)) return false;
            stored = Deny(mod);
            return true;
        }

        Dictionary<string, string[]> Read()
        {
            var allowed = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(_path)) return allowed;
                using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (file.Length > MaxBytes) throw new InvalidDataException("it is too large");
                foreach (var (mod, hosts) in JsonSerializer.Deserialize<Dictionary<string, string[]>>(file))
                    allowed.Add(mod, hosts ?? throw new InvalidDataException("a list is missing"));
                return allowed;
            }
            catch (Exception e)   // whatever it is, nothing is allowed then
            {
                _log("[lua] the list of mods that may use the network cannot be read, so none may: " + ModManifest.Clean(ModManifest.Cut(e.Message)));
                return new(StringComparer.OrdinalIgnoreCase);
            }
        }

        bool Write()
        {
            string temporary = _path + ".tmp";
            try
            {
                using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write))
                {
                    JsonSerializer.Serialize(file, _allowed, new JsonSerializerOptions { WriteIndented = true });
                    file.Flush(flushToDisk: true);
                }
                File.Move(temporary, _path, overwrite: true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log("[lua] the list of mods that may use the network cannot be written: " + e.Message);
                return false;
            }
        }
    }
}
