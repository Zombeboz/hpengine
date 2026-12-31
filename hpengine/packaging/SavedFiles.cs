// WHERE A SAVE'S OWN SCRIPT PACKAGES CAN BE READ (D-95, NOT ORIGINAL): Core's one question about the folders the launchers
// keep (HP1.Core IUEInstalledFiles, given to UEGameEngine.Boot), asked only when a save's package record differs from the
// scripts now loaded. The install is never modified and a mod keeps its files in Mods/<name>/ also while it is off, so the
// packages a save was made with are still there unless the mod was removed or updated. Reads only; the placement is
// ModOverlay's. Core decides everything else.
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HPEngine.Packaging
{
    public sealed class SavedFiles : HP1.UEScript.IUEInstalledFiles
    {
        readonly string _install, _data;
        public SavedFiles(string install, string dataDir) { _install = Path.GetFullPath(install); _data = dataDir; }

        public IEnumerable<string> All(string dir) =>
            new[] { ModOverlay.DirFiles(_install, _data, null, dir) }
                .Concat(ModOverlay.InstalledMods(_install).Select(m => ModOverlay.DirFiles(_install, _data, m, dir)))
                .Where(files => files != null).SelectMany(files => files);

        public IReadOnlyDictionary<string, string> With(IReadOnlyList<string> mods, string dir)
        {
            var placed = new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);
            foreach (string mod in mods.Prepend(null))   // the install and its language first, as Prepare
            {
                if (ModOverlay.DirFiles(_install, _data, mod, dir) is not { } files) return null;
                foreach (string f in files) placed[Path.GetFileName(f)] = f;
            }
            return placed;
        }

        public bool IsStock(string file) =>
            !Path.GetRelativePath(_install, file).Split(Path.DirectorySeparatorChar)[0].Equals(ModInstall.ModsDirName, System.StringComparison.OrdinalIgnoreCase);
    }
}
