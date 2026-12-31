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
            // each file as the rule looks for it (InstallRoot.IsHp1 / IsHp2: any case; HP3's marker: IsHp3)
            bool Has(string f) => f == InstallRoot.Hp3Marker ? InstallRoot.IsHp3(dir) : InstallRoot.HasSystemFile(dir, f);
            string file = files.FirstOrDefault(f => !Has(f)), directories = InstallRoot.Missing(dir);
            if (file is null) return directories ?? $"it has System/{InstallRoot.Hp3Marker}: it is the third game";
            return "no System/" + file + (directories is null ? "" : "; " + directories);
        }
    }
}
