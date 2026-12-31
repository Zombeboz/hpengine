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

    // What a finger feels: the game on the stage changed, something was pressed, an action was refused.
    public enum Tick { None, Change, Press, Refused }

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

        // The saved games' .zip (packaging/SaveTransfer.cs) through the system's document picker: a new document to write,
        // or one to read. picked: on any thread, null when nothing was chosen; it opens the stream when called, on the
        // caller's thread. iOS: none, its Files app shows the app's folder (ios/Info.plist: UIFileSharingEnabled).
        public virtual bool TransfersSaves => false;
        public virtual void CreateDocument(string name, Action<Func<Stream>> picked) => picked(null);
        public virtual void OpenDocument(Action<Func<Stream>> picked) => picked(null);

        // One short tick under the finger; the system's own switch turns it off. A desktop has none.
        public virtual void Haptic(Tick tick) { }
        // The system's "reduce motion" setting, read when a transition starts.
        public virtual bool ReduceMotion => false;

        public virtual IAppSettings Settings(string documents) => new FileAppSettings(Path.Combine(documents, "app-settings.txt"));

        protected abstract bool Open(string url);
        protected abstract bool Share(string path, ShareAnchor anchor);
        protected static bool Refused(string why) { Console.WriteLine("[Platform] " + why); return false; }
    }

    public sealed class DesktopActions : PlatformActions
    {
        protected override bool Open(string url) { Console.WriteLine("[Platform] open url: " + url); return true; }
        protected override bool Share(string path, ShareAnchor anchor) { Console.WriteLine("[Platform] share: " + path); return true; }

        public override void Haptic(Tick tick) => Console.WriteLine("[Platform] haptic: " + tick);
        public static bool LessMotion;   // --mobile-shell-reduce-motion
        public override bool ReduceMotion => LessMotion;

        // The check's answer to the next pick (event pick=<path>); null: the picker closed. "slow:<folder>": a folder whose
        // files take a second each to open, as a picker's provider may, so the progress and Cancel can be seen.
        public static string NextPick;
        public override bool TransfersSaves => true;
        public override void CreateDocument(string name, Action<Func<Stream>> picked) => Document("create " + name, p => File.Create(p), picked);
        public override void OpenDocument(Action<Func<Stream>> picked) => Document("open", p => File.OpenRead(p), picked);
        static void Document(string what, Func<string, Stream> open, Action<Func<Stream>> picked)
        {
            string path = NextPick; NextPick = null;
            Console.WriteLine($"[Platform] document {what}: {path ?? "nothing chosen"}");
            picked(path == null ? null : () => open(path));
        }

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
