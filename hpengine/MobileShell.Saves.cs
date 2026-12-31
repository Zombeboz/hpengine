// NOT ORIGINAL (DECISIONS 2026-12-30 "Phones: saved games out and back as a .zip"): "Saved games" in the sheet, where the
// app's files cannot be reached from outside (Android; iOS shows them in Files): "Export saves…" writes the stage game's
// saved games into a .zip through the system's document picker, "Import saves…" reads one back and asks before it replaces
// anything (packaging/SaveTransfer.cs has the .zip). The picker answers on any thread; the files are read and written on
// the start screen's own.
using System.IO;
using HPEngine.Launcher;
using HPEngine.Packaging;

namespace HPEngine
{
    static unsafe partial class MobileShell
    {
        sealed record SavesPick(int Game, bool Export, Func<Stream> Open);
        static SavesPick _savesPick;           // the picker's answer, not yet acted on
        static SaveTransfer.Plan _savesPlan;   // an import waiting for "Replace"
        static string _savesNote;              // what the last export or import came to

        static void OpenSaves() { _page = Page.Saves; _focus = null; _savesNote = null; _dirty = true; }

        static void PickSaves(bool export)
        {
            LetGo();   // the picker takes the screen
            _savesNote = null; _dirty = true;
            int game = _games[_sel].N;
            if (export) PlatformActions.Current.CreateDocument($"HPEngine-HP{game}-saves.zip", open => _savesPick = new(game, true, open));
            else PlatformActions.Current.OpenDocument(open => _savesPick = new(game, false, open));
        }

        static void PollSaves()
        {
            if (_savesPick is not { } pick) return;
            _savesPick = null; _dirty = true;
            if (pick.Open == null) return;   // the picker was closed
            try
            {
                if (pick.Export)
                {
                    int n;
                    using (var to = pick.Open()) n = SaveTransfer.Export(_documents, pick.Game, to);
                    _savesNote = Tr.T("Saved games exported.");
                    Say("saves exported", $"saves: game {pick.Game}: exported {n} files");
                    return;
                }
                SaveTransfer.Plan plan;
                using (var from = pick.Open()) plan = SaveTransfer.Read(_documents, pick.Game, from);
                if (plan.Refused != null)
                {
                    _savesNote = Tr.T("This file was refused. Nothing was changed.");
                    Say("saves refused", $"saves: game {pick.Game}: refused: {plan.Refused}");
                }
                else if (plan.Files.Count == 0)
                {
                    _savesNote = Tr.T("This file has no saved games of this game.");
                    Say("saves none", $"saves: game {pick.Game}: no saved games in the file, {plan.Ignored} entries left alone");
                }
                else if (plan.Replaces)
                {
                    _savesPlan = plan; _page = Page.SavesReplace; _focus = null;
                    Say("saves ask", $"saves: game {pick.Game}: {plan.Files.Count} files, saved games would be replaced: asking");
                }
                else ApplySaves(plan);
            }
            // a provider's stream throws the system's own exceptions (Java's on Android)
            catch (Exception e)
            {
                _savesNote = Tr.F(pick.Export ? "The saved games could not be exported: %@" : "The saved games could not be imported: %@", e.Message);
                Say("saves failed", $"saves: game {pick.Game}: {(pick.Export ? "export" : "import")} failed: {e.Message}");
            }
        }

        static void ApplySaves(SaveTransfer.Plan plan)
        {
            try
            {
                int n = SaveTransfer.Apply(_documents, plan);
                _savesNote = Tr.T("Saved games imported.");
                Say("saves imported", $"saves: game {plan.Game}: imported {n} files, {plan.Ignored} entries left alone");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _savesNote = Tr.F("The saved games could not be imported: %@", e.Message);
                Say("saves failed", $"saves: game {plan.Game}: import failed: {e.Message}");
            }
            // HP2's slots on the stage and in its front end come from the files (Rescan looks only at the games)
            if (_games[1].Ready) _slots = Hp2FrontEnd.Scan("", new Hp2FrontEnd.Files(Hp2FrontEnd.SaveDir(Beside(_documents))), Hp2FrontEnd.PortSave);
        }

        static void ReplaceSaves(string by)
        {
            var plan = _savesPlan;
            Back(by);
            ApplySaves(plan);
        }

        static void ComposeSaves(PageFrame p)
        {
            float k = p.K;
            var pal = Palettes[_sel];
            float y = PageTitle(p, Tr.T("Saved games"), null);
            int px = (int)MathF.Round(15 * k);
            void Paragraph(string text, Rgb ink)
            {
                foreach (string l in Wrap(text, px, false, p.TextW)) { Text(l, p.L, y, px, false, ink); y += px * 1.35f; }
                y += 10 * k;
            }
            var game = _games[_sel];
            int files = SaveTransfer.Files(_documents, game.N).Count;
            Paragraph(Tr.T(game.Title), pal.Dim);
            Paragraph(Tr.T("Export puts this game's saved games into one .zip file. Import brings them back, or brings saves from HPEngine on a computer."), pal.Text);
            if (files == 0) Paragraph(Tr.T("No saved games yet"), pal.Dim);
            if (_savesNote != null) Paragraph(_savesNote, pal.Title);
            float by = p.T;
            SideButton(p, "exportsaves", Tr.T("Export saves…"), ref by, files > 0);
            SideButton(p, "importsaves", Tr.T("Import saves…"), ref by);
            BackButton(p);
            _focus ??= files > 0 ? "exportsaves" : "importsaves";
            Console.WriteLine($"[Shell] saves: game {game.N}: {files} files");
        }

        static void ComposeSavesReplace(Arrangement at) => ComposeConfirm(at, Tr.T("Replace saved games?"),
            Tr.T("Saved games on this device in the same places will be replaced."), "savesyes", Tr.T("Replace"));
    }
}
