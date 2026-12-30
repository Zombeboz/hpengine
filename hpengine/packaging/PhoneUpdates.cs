// NOT ORIGINAL (author 2026-12-29, DECISIONS "Phones: start screen additions"): the phones' line "Version X is out".
// Automatic at most once a day, only the public releases list, no identifiers, a switch to turn it off and a "check now".
// A release counts only when it carries a file for this system (.ipa / .apk), a pre-release included: phone-only fixes
// are published as pre-releases, which the desktop launchers pass over. Every failure is silent (State Failed,
// which only a manual check tells the player about). No self-update: the line opens the release page.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HPEngine.Launcher;

namespace HPEngine.Packaging
{
    // The app's own small settings, kept where the system's apps keep them (iOS: NSUserDefaults; else a file).
    public interface IAppSettings
    {
        string Get(string key);             // null: never set
        void Set(string key, string value);
    }

    // "key=value" lines in one file. A file that cannot be read or written is no settings: never an exception.
    public sealed class FileAppSettings : IAppSettings
    {
        readonly string _path;
        public FileAppSettings(string path) => _path = path;
        static readonly object Gate = new();

        Dictionary<string, string> Read()
        {
            var all = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                if (File.Exists(_path))
                    foreach (string line in File.ReadAllLines(_path))
                        if (line.IndexOf('=') is int eq and > 0) all[line[..eq]] = line[(eq + 1)..];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return all;
        }

        public string Get(string key) { lock (Gate) return Read().GetValueOrDefault(key); }

        public void Set(string key, string value)
        {
            lock (Gate)
            {
                var all = Read();
                all[key] = value;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path)));
                    File.WriteAllLines(_path + ".tmp", all.Select(p => p.Key + "=" + p.Value));
                    File.Move(_path + ".tmp", _path, true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    // NotDue: an automatic check while switched off or within a day of the last one. Release: set for Available.
    public enum UpdateState { NotDue, UpToDate, Available, Failed }
    public sealed record UpdateResult(UpdateState State, Release Release = null);

    public sealed class PhoneUpdates
    {
        public const string Feed = "https://api.github.com/repos/artemnikonov/hpengine/releases?per_page=30";
        public const string AutomaticKey = "update.automatic", LastKey = "update.lastCheck", FoundKey = "update.found";
        static readonly TimeSpan Day = TimeSpan.FromDays(1);

        readonly IAppSettings _settings;
        readonly string _current, _asset;
        readonly Func<Task<string>> _fetch;
        readonly Func<DateTime> _now;

        // asset: the file name ending a release must carry for this system; null: none ever counts.
        public PhoneUpdates(IAppSettings settings, string current = null, string asset = null, Func<Task<string>> fetch = null, Func<DateTime> utcNow = null)
        {
            _settings = settings;
            _current = current ?? AppVersion.Current;
            _asset = asset ?? SystemAsset;
            _fetch = fetch ?? Download;
            _now = utcNow ?? (() => DateTime.UtcNow);
        }

        // A desktop (the hidden checks of the start screen) takes Android's rule.
        public static string SystemAsset => OperatingSystem.IsIOS() ? ".ipa" : ".apk";

        public bool Automatic
        {
            get => _settings.Get(AutomaticKey) != "0";
            set => _settings.Set(AutomaticKey, value ? "1" : "0");
        }

        // The newer release an earlier check found, for the starts between two checks; null: none (also once installed), and
        // none while the automatic check is switched off (the player asked not to be told).
        public Release Known
        {
            get
            {
                if (!Automatic) return null;
                var p = _settings.Get(FoundKey)?.Split('|', 2);
                return p is { Length: 2 } && Updates.Older(_current, p[0]) ? new Release(p[0], p[1]) : null;
            }
        }

        // The start screen's check: at most one request a day, none when switched off.
        public Task<UpdateResult> CheckAutomatically()
        {
            if (!Automatic) return Task.FromResult(new UpdateResult(UpdateState.NotDue));
            if (DateTime.TryParse(_settings.Get(LastKey), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last)
                && _now() - last is var since && since >= TimeSpan.Zero && since < Day)   // a clock set back does not stop the checks
                return Task.FromResult(new UpdateResult(UpdateState.NotDue));
            return CheckNow();
        }

        // "Check for updates": always asks.
        public Task<UpdateResult> CheckNow()
        {
            _settings.Set(LastKey, _now().ToString("O", CultureInfo.InvariantCulture));   // the attempt counts, answered or not
            return Task.Run(async () =>
            {
                try
                {
                    var found = Updates.Pick(await _fetch(), _current, needs: n => n.EndsWith(_asset, StringComparison.OrdinalIgnoreCase), preReleases: true);
                    _settings.Set(FoundKey, found == null ? "" : found.Version + "|" + found.Page);
                    return found == null ? new UpdateResult(UpdateState.UpToDate) : new UpdateResult(UpdateState.Available, found);
                }
                // offline, a time-out, a refusal, a feed that is not the list: nothing is shown
                catch (Exception e)
                {
                    Console.WriteLine($"[Update] could not check: {e.GetType().Name}: {e.Message}");
                    return new UpdateResult(UpdateState.Failed);
                }
            });
        }

        // HPENGINE_RELEASES_URL: a test feed (a file, or a local server). A desktop run of the start screen asks nobody
        // else: only a phone asks GitHub. What is sent: the request, User-Agent "HPEngine", no cookies, no locale.
        public static async Task<string> Download()
        {
            string url = Environment.GetEnvironmentVariable("HPENGINE_RELEASES_URL")
                ?? (OperatingSystem.IsIOS() || OperatingSystem.IsAndroid() ? Feed : throw new InvalidOperationException("no test feed (HPENGINE_RELEASES_URL)"));
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return await File.ReadAllTextAsync(url);
            using var handler = new HttpClientHandler { UseCookies = false };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("HPEngine");
            request.Headers.AcceptLanguage.ParseAdd("en");   // else the system adds the player's languages
            using var answer = await http.SendAsync(request);
            return await answer.EnsureSuccessStatusCode().Content.ReadAsStringAsync();
        }
    }
}
