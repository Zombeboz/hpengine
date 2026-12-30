// NOT ORIGINAL: which release is newer (the same rules as Launcher.older/pick in launcher/Launcher.swift). One body for
// the desktop launcher (launcher/Desktop links this file) and the phones' update line (PhoneUpdates.cs).
using System;
using System.Linq;
using System.Text.Json;

namespace HPEngine.Launcher;

// Archive/Sig: download URLs of this platform's release archive and its signature (null: the release has none, the page opens).
public sealed record Release(string Version, string Page, string Archive = null, string Sig = null);

public static class Updates
{
    // a < b by semver precedence (semver.org item 11), as Launcher.older.
    public static bool Older(string a, string b)
    {
        static (int[] nums, string[] pre) Parts(string v)
        {
            var plus = v.IndexOf('+'); if (plus >= 0) v = v[..plus];
            var dash = v.IndexOf('-');
            var pre = dash < 0 ? Array.Empty<string>() : v[(dash + 1)..].Split('.');
            var core = dash < 0 ? v : v[..dash];
            return (core.Split('.', StringSplitOptions.RemoveEmptyEntries).Select(s => int.TryParse(s, out var n) ? n : 0).ToArray(), pre);
        }
        var (x, xp) = Parts(a); var (y, yp) = Parts(b);
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            int p = i < x.Length ? x[i] : 0, q = i < y.Length ? y[i] : 0;
            if (p != q) return p < q;
        }
        if (xp.Length == 0 || yp.Length == 0) return xp.Length != 0 && yp.Length == 0;
        for (int i = 0; i < Math.Min(xp.Length, yp.Length); i++)
        {
            if (xp[i] == yp[i]) continue;
            bool pn = int.TryParse(xp[i], out var m), qn = int.TryParse(yp[i], out var n);
            if (pn && qn) return m < n;
            if (pn) return true;
            if (qn) return false;
            return string.CompareOrdinal(xp[i], yp[i]) < 0;
        }
        return xp.Length < yp.Length;
    }

    // The newest release in the feed (GitHub lists newest first) this build may take, if newer than `current`: drafts
    // never; pre-releases only for a pre-release build or with preReleases (phones). Only a release that carries a file
    // for this system counts (needs: a phone's file ending; else the desktop's archiveName), any other is passed over for
    // the next older one. An archive without its .sig still counts (no Sig: the page opens). archiveName and needs both
    // null (no package for this processor): every release counts. Throws JsonException/InvalidOperationException on a
    // bad feed.
    public static Release Pick(string json, string current, string archiveName = null, Func<string, bool> needs = null, bool preReleases = false)
    {
        if (needs == null && archiveName != null) needs = n => n == archiveName;
        using var doc = JsonDocument.Parse(json);
        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            bool Flag(string n) => rel.TryGetProperty(n, out var f) && f.ValueKind == JsonValueKind.True;
            if (Flag("draft") || (Flag("prerelease") && !preReleases && !current.Contains('-'))) continue;
            if (!rel.TryGetProperty("tag_name", out var tag) || !rel.TryGetProperty("html_url", out var page)) continue;
            if (needs != null && !(rel.TryGetProperty("assets", out var files) && files.ValueKind == JsonValueKind.Array
                && files.EnumerateArray().Any(a => a.TryGetProperty("name", out var an) && needs(an.GetString() ?? "")))) continue;
            var v = tag.GetString().TrimStart('v');
            if (!Older(current, v)) return null;
            string Asset(string n) => n != null && rel.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array
                ? assets.EnumerateArray().Where(a => a.TryGetProperty("name", out var an) && an.GetString() == n)
                    .Select(a => a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null).FirstOrDefault() : null;   // no url: absent
            return new Release(v, page.GetString(), Asset(archiveName), Asset(archiveName == null ? null : archiveName + ".sig"));
        }
        return null;
    }
}
