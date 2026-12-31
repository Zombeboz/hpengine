#if ANDROID
using Android.App;
using Android.Content;
using Android.Provider;
using HPEngine.Packaging;

namespace HPEngine
{
    // The game import's Android half (packaging/GameImport.cs has the copy): the system folder picker (Storage Access
    // Framework, ACTION_OPEN_DOCUMENT_TREE; no storage permission is asked) and the chosen tree read through its
    // documents provider. NOT RUN ON A REAL DEVICE (the emulator's picker and its ExternalStorage provider only).
    static class AndroidImport
    {
        public const int PickFolder = 0x4850, PickModArchive = 0x4851, PickModFolder = 0x4852, ExportSaves = 0x4853, ImportSaves = 0x4854;
        static Action<Android.Net.Uri> _picked;
        public static Activity Activity;   // set by the entry point (the start screen's pickers need it)

        // HPEngineActivity.OnActivityResult, the UI thread. null: the picker was closed without a folder.
        public static void Picked(Android.Net.Uri tree)
        {
            var then = _picked; _picked = null;
            Console.WriteLine($"[Import] the picker answered: {tree?.ToString() ?? "no folder"}");
            then?.Invoke(tree);
        }

        // A system picker of the activity: the answer comes through Picked. then: null when nothing was chosen.
        public static void Pick(Intent intent, int request, Action<Android.Net.Uri> then) => Activity.RunOnUiThread(() =>
        {
            _picked = then;
            try { Activity.StartActivityForResult(intent, request); }
            catch (ActivityNotFoundException) { _picked = null; Console.WriteLine("[Import] this device has no document picker"); then(null); }
        });

        // MobileShell.Import: asks for a folder and copies it into `target` on a worker thread.
        public static ImportJob Start(Activity activity, string target, Func<string, string> whyNot)
        {
            var job = new ImportJob();
            activity.RunOnUiThread(() =>
            {
                _picked = tree =>
                {
                    if (tree is null) { job.Dismiss(); return; }
                    string files = Path.GetDirectoryName(target);
                    new Thread(() => GameImport.Run(new Tree(activity.ContentResolver, tree), target, whyNot, job, () => new Java.IO.File(files).UsableSpace))
                    { IsBackground = true, Name = "game import" }.Start();
                };
                try { activity.StartActivityForResult(new Intent(Intent.ActionOpenDocumentTree), PickFolder); }
                catch (ActivityNotFoundException) { _picked = null; job.Refuse("This device has no folder picker."); }
            });
            return job;
        }

        // A picked tree's files, by the documents provider's child listing.
        internal sealed class Tree(ContentResolver resolver, Android.Net.Uri tree) : IGameTree
        {
            readonly Dictionary<string, string> _ids = new();
            static readonly string[] Columns =
            {
                DocumentsContract.Document.ColumnDocumentId, DocumentsContract.Document.ColumnDisplayName,
                DocumentsContract.Document.ColumnMimeType, DocumentsContract.Document.ColumnSize,
            };

            public IEnumerable<(string Path, long Size)> Files()
            {
                var list = new List<(string, long)>();
                Walk(DocumentsContract.GetTreeDocumentId(tree), "", list);
                return list;
            }

            void Walk(string id, string prefix, List<(string, long)> list)
            {
                using var rows = resolver.Query(DocumentsContract.BuildChildDocumentsUriUsingTree(tree, id), Columns, null, null, null)
                    ?? throw new IOException("The folder could not be read (its provider gave no listing).");
                while (rows.MoveToNext())
                {
                    string child = rows.GetString(0), name = rows.GetString(1);
                    if (rows.GetString(2) == DocumentsContract.Document.MimeTypeDir) Walk(child, prefix + name + "/", list);
                    else { _ids[prefix + name] = child; list.Add((prefix + name, rows.IsNull(3) ? 0 : rows.GetLong(3))); }
                }
            }

            public Stream Open(string path) =>
                resolver.OpenInputStream(DocumentsContract.BuildDocumentUriUsingTree(tree, _ids[path]))
                ?? throw new IOException($"The file {path} could not be opened.");
        }
    }
}
#endif
