// NOT ORIGINAL: what the phones' start screen asks of the system, behind one interface: open a web page, share a file,
// keep the app's settings. iOS: ios/IosActions.cs; Android: android/AndroidActions.cs; a desktop only writes down what
// was asked (the hidden checks). Call from the start screen's thread.
using System;
using System.IO;

namespace HPEngine.Packaging
{
    // The item the share sheet opens at, as fractions (0..1) of the window: an iPad shows the sheet as a popover there.
    public readonly record struct ShareAnchor(float X, float Y, float Width, float Height);

    // A mod the player picked: Start adds it (PhoneMods.Add); Release ends the app's access to the picked file or
    // folder, once the add ended.
    public sealed record PickedMod(string Name, Func<PhoneMods, ImportJob> Start, Action Release = null);

    public abstract class PlatformActions
    {
        public static PlatformActions Current { get; set; } =
#if IOS
            new IosActions();
#elif ANDROID
            new AndroidActions();
#else
            new DesktopActions();
#endif

        // false: not opened (not a web address, or the system refused; the journal says which).
        public bool OpenUrl(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)
                ? Open(u.AbsoluteUri) : Refused("not a web address: " + url);

        // The system's share sheet with the file; false: there is no such file, or the system refused.
        public bool ShareFile(string path, ShareAnchor anchor)
        {
            if (path == null || !File.Exists(path)) return Refused("no file to share: " + path);
            try { return Share(path, anchor); }
            catch (Exception e) { return Refused("share failed: " + e.Message); }
        }

        // The system's document picker for a mod: an archive, or a folder. picked: on any thread, null when nothing was
        // chosen.
        public abstract void PickMod(bool folder, Action<PickedMod> picked);

        public virtual IAppSettings Settings(string documents) => new FileAppSettings(Path.Combine(documents, "app-settings.txt"));

        protected abstract bool Open(string url);
        protected abstract bool Share(string path, ShareAnchor anchor);
        protected static bool Refused(string why) { Console.WriteLine("[Platform] " + why); return false; }
    }

    public sealed class DesktopActions : PlatformActions
    {
        protected override bool Open(string url) { Console.WriteLine("[Platform] open url: " + url); return true; }
        protected override bool Share(string path, ShareAnchor anchor) { Console.WriteLine("[Platform] share: " + path); return true; }

        // The check's answer to the next pick (event pick=<path>); null: the picker closed. "slow:<folder>": a folder whose
        // files take a second each to open, as a picker's provider may, so the progress and Cancel can be seen.
        public static string NextPick;
        public override void PickMod(bool folder, Action<PickedMod> picked)
        {
            string path = NextPick; NextPick = null;
            Console.WriteLine($"[Platform] pick a mod {(folder ? "folder" : "archive")}: {path ?? "nothing chosen"}");
            if (path == null) picked(null);
            else if (path.StartsWith("slow:", StringComparison.Ordinal))
            {
                string dir = path[5..];
                picked(new(Path.GetFileName(dir), m => m.Add(new SlowTree(dir), Path.GetFileName(dir), Path.Combine(Path.GetTempPath(), "hpengine-pick"))));
            }
            else picked(new(Path.GetFileName(path), m => m.Add(path)));
        }

        sealed class SlowTree(string dir) : IGameTree
        {
            readonly DirectoryTree _files = new(dir);
            public System.Collections.Generic.IEnumerable<(string Path, long Size)> Files() => _files.Files();
            public Stream Open(string path) { System.Threading.Thread.Sleep(1000); return _files.Open(path); }
        }
    }
}
