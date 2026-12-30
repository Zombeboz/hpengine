// The start screen's "not this game": what a game folder lacks, the first required file by name (WhyNot).
using HPEngine.Packaging;

namespace HPEngine
{
    static unsafe partial class MobileShell
    {
        // The first of `files` (of the System folder, in the order the rule asks for them) that `dir` has not, then what
        // InstallRoot.Missing says of its directories.
        static string Lacks(string dir, params string[] files)
        {
            // each file as the rule looks for it (InstallRoot.IsHp1 / IsHp2: any case; Hp2Valid: the name as written)
            bool Has(string f) => f == InstallRoot.Hp3Exe ? InstallRoot.IsHp3(dir)
                : f is "Engine.dll" or "Startup.int" ? File.Exists(Path.Combine(dir, "System", f)) : InstallRoot.HasSystemFile(dir, f);
            string file = files.FirstOrDefault(f => !Has(f)), directories = InstallRoot.Missing(dir);
            if (file is null) return directories ?? $"it has System/{InstallRoot.Hp3Exe}: it is the third game";
            return "no System/" + file + (directories is null ? "" : "; " + directories);
        }
    }
}
