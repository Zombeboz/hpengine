#if ANDROID
using System;
using Android.App;
using Android.Content;
using Android.Database;
using Android.OS;
using Android.Provider;

// The app's one use of the network: the daily look at the releases list (packaging/PhoneUpdates.cs).
[assembly: UsesPermission(Android.Manifest.Permission.Internet)]

namespace HPEngine.Packaging
{
    internal sealed class AndroidActions : PlatformActions
    {
        // The Storage Access Framework's pickers (no storage permission is asked): ACTION_OPEN_DOCUMENT for an archive
        // (any type, so a .7z / .rar can be picked and is refused with its reason), ACTION_OPEN_DOCUMENT_TREE for a folder.
        // NOT RUN ON A REAL DEVICE.
        public override void PickMod(bool folder, Action<PickedMod> picked)
        {
            var intent = folder ? new Intent(Intent.ActionOpenDocumentTree) : new Intent(Intent.ActionOpenDocument);
            if (!folder) { intent.AddCategory(Intent.CategoryOpenable); intent.SetType("*/*"); }
            AndroidImport.Pick(intent, folder ? AndroidImport.PickModFolder : AndroidImport.PickModArchive, uri =>
            {
                if (uri is null) { picked(null); return; }
                var resolver = AndroidImport.Activity.ContentResolver;
                string cache = AndroidImport.Activity.CacheDir.AbsolutePath;
                var document = folder ? DocumentsContract.BuildDocumentUriUsingTree(uri, DocumentsContract.GetTreeDocumentId(uri)) : uri;
                string name = null;
                try
                {
                    using var row = resolver.Query(document, new[] { IOpenableColumns.DisplayName }, null, null, null);
                    if (row != null && row.MoveToNext()) name = row.GetString(0);
                }
                catch (Java.Lang.Exception e) { Console.WriteLine("[Import] the picked mod has no name: " + e.Message); }
                name = System.IO.Path.GetFileName(name ?? "Mod");
                picked(new PickedMod(name, mods => folder
                    ? mods.Add(new AndroidImport.Tree(resolver, uri), name, cache)
                    : mods.Add(() => resolver.OpenInputStream(uri), name, cache)));
            });
        }

        public override bool TransfersSaves => true;

        // ACTION_CREATE_DOCUMENT / ACTION_OPEN_DOCUMENT: no storage permission; the player names the place.
        public override void CreateDocument(string name, Action<Func<System.IO.Stream>> picked)
        {
            var intent = new Intent(Intent.ActionCreateDocument);
            intent.AddCategory(Intent.CategoryOpenable);
            intent.SetType("application/zip");
            intent.PutExtra(Intent.ExtraTitle, name);
            AndroidImport.Pick(intent, AndroidImport.ExportSaves, uri => picked(uri is null ? null
                : () => AndroidImport.Activity.ContentResolver.OpenOutputStream(uri, "wt") ?? throw new System.IO.IOException("The file could not be opened.")));
        }

        public override void OpenDocument(Action<Func<System.IO.Stream>> picked)
        {
            var intent = new Intent(Intent.ActionOpenDocument);
            intent.AddCategory(Intent.CategoryOpenable);
            intent.SetType("*/*");   // a .zip's type differs between providers
            AndroidImport.Pick(intent, AndroidImport.ImportSaves, uri => picked(uri is null ? null
                : () => AndroidImport.Activity.ContentResolver.OpenInputStream(uri) ?? throw new System.IO.IOException("The file could not be opened.")));
        }

        protected override bool Open(string url) => SDL.SDL3.SDL_OpenURL(url) || Refused("open url: " + SDL.SDL3.SDL_GetError());

        // The view's own ticks need no permission and follow the system's touch feedback switch. REJECT is API 30.
        // NOT RUN ON A REAL DEVICE.
        public override void Haptic(Tick tick)
        {
            var activity = AndroidImport.Activity;
            activity?.RunOnUiThread(() => activity.Window?.DecorView?.PerformHapticFeedback(
                tick == Tick.Refused ? OperatingSystem.IsAndroidVersionAtLeast(30) ? Android.Views.FeedbackConstants.Reject : Android.Views.FeedbackConstants.LongPress
                : tick == Tick.Change ? Android.Views.FeedbackConstants.ClockTick : Android.Views.FeedbackConstants.VirtualKey));
        }
        // "Remove animations" (Accessibility) sets the animators' duration scale to 0.
        public override bool ReduceMotion =>
            Android.Provider.Settings.Global.GetFloat(AndroidImport.Activity?.ContentResolver, Android.Provider.Settings.Global.AnimatorDurationScale, 1f) == 0f;

        // ACTION_SEND with a content:// URI of ShareProvider, readable by the app the player picks. The sheet is the
        // system's own; the anchor is iOS's.
        protected override bool Share(string path, ShareAnchor anchor)
        {
            var context = Android.App.Application.Context;
            string relative = System.IO.Path.GetRelativePath(context.FilesDir.AbsolutePath, path);
            if (PhoneFolders.SharedLog(context.FilesDir.AbsolutePath, relative) == null) return Refused("share: not a run journal: " + path);
            var uri = new Android.Net.Uri.Builder().Scheme("content").Authority(ShareProvider.Authority);
            foreach (string part in relative.Split('/')) uri.AppendPath(part);
            var file = uri.Build();
            var send = new Intent(Intent.ActionSend);
            send.SetType("text/plain");
            send.PutExtra(Intent.ExtraStream, file);
            send.ClipData = ClipData.NewRawUri(System.IO.Path.GetFileName(path), file);
            send.AddFlags(ActivityFlags.GrantReadUriPermission);
            var chooser = Intent.CreateChooser(send, (string)null);
            chooser.AddFlags(ActivityFlags.NewTask | ActivityFlags.GrantReadUriPermission);
            context.StartActivity(chooser);
            return true;
        }
    }

    // Read-only, not exported: only an app given the URI by the share sheet reads it, and only a run journal.
    [ContentProvider(new[] { Authority }, Name = "org.hpengine.android.ShareProvider", Exported = false, GrantUriPermissions = true)]
    public sealed class ShareProvider : ContentProvider
    {
        public const string Authority = "org.hpengine.android.share";

        string File(Android.Net.Uri uri) =>
            PhoneFolders.SharedLog(Context.FilesDir.AbsolutePath, uri.Path.TrimStart('/')) ?? throw new Java.IO.FileNotFoundException(uri.ToString());

        public override bool OnCreate() => true;
        public override string GetType(Android.Net.Uri uri) => "text/plain";
        public override ParcelFileDescriptor OpenFile(Android.Net.Uri uri, string mode) =>
            mode == "r" ? ParcelFileDescriptor.Open(new Java.IO.File(File(uri)), ParcelFileMode.ReadOnly)
                : throw new Java.Lang.SecurityException("read only");

        // What a receiving app asks first: the file's name and size.
        public override ICursor Query(Android.Net.Uri uri, string[] projection, string selection, string[] selectionArgs, string sortOrder)
        {
            var file = new System.IO.FileInfo(File(uri));
            var columns = projection ?? new[] { IOpenableColumns.DisplayName, IOpenableColumns.Size };
            var rows = new MatrixCursor(columns);
            var row = rows.NewRow();
            foreach (string c in columns)
                row.Add(c == IOpenableColumns.DisplayName ? (Java.Lang.Object)file.Name : c == IOpenableColumns.Size ? (Java.Lang.Object)file.Length : null);
            return rows;
        }

        public override Android.Net.Uri Insert(Android.Net.Uri uri, ContentValues values) => null;
        public override int Delete(Android.Net.Uri uri, string selection, string[] selectionArgs) => 0;
        public override int Update(Android.Net.Uri uri, ContentValues values, string selection, string[] selectionArgs) => 0;
    }
}
#endif
