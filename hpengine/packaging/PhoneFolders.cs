// NOT ORIGINAL (DECISIONS 2026-12-29 "Phones: ..."): where a phone keeps the port's own files of each game, beside the
// game folders in <documents> and never inside them: HP1Data, HP2Data, HP3Data, each with HPEngineData (settings,
// Mods.ini, run journals). The same folders MobileShell.PlayArgs hands the engine.
using System;
using System.IO;
using HPEngine.Launcher;

namespace HPEngine.Packaging
{
    public static class PhoneFolders
    {
        // game: 1, 2 or 3 (MobileShell.Game.N).
        public static string Data(string documents, int game)
        {
            string beside = Path.Combine(documents, "hp1");   // the launcher's rules name HP2Data / HP3Data beside HP1's folder
            return game switch
            {
                1 => Path.Combine(documents, "HP1Data"),
                2 => Path.GetDirectoryName(Hp2FrontEnd.SaveDir(beside)),
                3 => Hp3Scope.Data(beside),
                _ => throw new ArgumentOutOfRangeException(nameof(game)),
            };
        }

        public static string DataDir(string documents, int game) => Path.Combine(Data(documents, game), InstallRoot.DataDirName);
        public static string Hp1SaveDir(string documents) => Path.Combine(Data(documents, 1), "Save");
        public static string LogsDir(string documents, int game) => Path.Combine(DataDir(documents, game), "logs");

        // "Share log": the journal of the game's last run (run_*.log, the newest by its name's date); null: never played.
        public static string LastRunLog(string documents, int game)
        {
            string logs = LogsDir(documents, game);
            return RunJournal.Newest(RunJournal.Names(logs)) is string name ? Path.Combine(logs, name) : null;
        }

        // What the app may hand to another app (android/ShareProvider.cs): a run journal of one of the three games,
        // named by its path below `documents`. Anything else: null.
        public static string SharedLog(string documents, string relative)
        {
            string full = Path.GetFullPath(Path.Combine(documents, relative));
            for (int game = 1; game <= 3; game++)
                if (RunJournal.Is(Path.GetFileName(full)) && Path.GetDirectoryName(full) == Path.GetFullPath(LogsDir(documents, game)))
                    return File.Exists(full) ? full : null;
            return null;
        }
    }
}
