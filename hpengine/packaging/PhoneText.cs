// The phones' start screen shows the shared services' sentences (Mods.cs, ModInstall.cs, GameImport.cs, the folder's "why
// not") in the screen's language (NOT ORIGINAL, phones only, 2026-12-29). The services keep writing English, for the
// desktop launchers and the journal; here each sentence is matched whole against its English template, "%@" standing for
// what the service put there, and said again from the Tr tables. A sentence with no template (the system's own exception
// texts) is shown as it came.
using System;
using System.Linq;
using System.Text.RegularExpressions;
using HPEngine.Launcher;

namespace HPEngine.Packaging
{
    public static class PhoneText
    {
        // Nested: the arguments that are sentences (or lists) of ours themselves, said again too. Order: a template before a
        // shorter one that would take its sentence.
        static readonly (string English, int[] Nested)[] Templates =
        {
            ("1 file of %@ is not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/%@", []),
            ("%@ files of %@ are not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/%@", []),
            ("%@ and %@ both have %@: the game uses %@'s (later in the order)", [2]),
            ("%@ and 1 more file", []),
            ("%@ and %@ more files", []),
            ("Slot %@ was saved with other mods: loading it may restart its level with the progress you had when you entered it.", []),
            ("Slots %@ were saved with other mods: loading them may restart their level with the progress you had when you entered it.", [0]),
            ("Slot %@ was saved by an older version: it does not load while mods are on.", []),
            ("Slots %@ were saved by an older version: they do not load while mods are on.", [0]),
            ("%@ was made for a newer HP2 engine and does not run in HPEngine. Turn it off in Mods.", []),
            ("%@ was made for a newer HP2 engine and does not run in HPEngine", []),
            ("Could not add the mod: %@", [0]),
            ("Could not change the mods: %@", []),
            ("Could not read %@: %@", [1]),
            ("There is no file or folder %@.", []),
            ("%@ is not a mod folder, a game package or a .zip, .7z or .rar archive. HPEngine never runs a mod's installer: unpack the mod first, then add its folder.", []),
            ("%@ contains the game install, so it can't be added as a mod. Add the mod's own folder instead.", []),
            ("There is already a mod named %@. Remove it first to add this one.", []),
            ("Not enough free space: %@ MB needed, %@ MB free.", []),
            ("Not enough free space: %@ needed, %@ free.", []),
            ("%@ holds no files.", []),
            ("it has an entry that would be written outside the mod folder (%@)", []),
            ("This archive can't be opened here: %@. Unpack it first, then add the unpacked folder.", []),
            ("The folder has a file with a name that cannot be copied: %@", []),
            ("The folder %@ is already there.", []),
            ("The chosen folder is not this game (%@).", [0]),
            ("The copy failed (%@: %@).", []),
            ("The file %@ could not be opened.", []),
            ("no System/%@; %@", [1]),
            ("no System/%@", []),
            ("it has System/%@: it is the third game", []),
            ("%@; %@", [0, 1]),   // InstallRoot.Missing's list; no words of its own, so no table entry
            ("no directory %@/ (there is \"%@/\", but the engine opens the name \"%@\" with exact case, and the file system is case-sensitive)", []),
            ("no directory %@/", []),
        };

        static readonly Regex[] Patterns = Templates.Select(t => new Regex("^" + string.Join("(.+?)", t.English.Split("%@").Select(Regex.Escape)) + "$",
            RegexOptions.Singleline | RegexOptions.CultureInvariant)).ToArray();

        public static string Of(string english)
        {
            if (english is null || Tr.Lang == "en") return english;
            if (Tr.T(english) is var whole && whole != english) return whole;   // a sentence without anything put into it
            for (int i = 0; i < Templates.Length; i++)
            {
                var m = Patterns[i].Match(english);
                if (!m.Success) continue;
                var (template, nested) = Templates[i];
                var args = Enumerable.Range(0, m.Groups.Count - 1).Select(a =>
                {
                    string v = m.Groups[a + 1].Value;
                    if (!nested.Contains(a)) return v;
                    // the slots' numbers ("1, 2 and 3") carry one word of ours
                    return template.StartsWith("Slots ", StringComparison.Ordinal) ? v.Replace(" and ", Tr.T(" and ")) : Of(v);
                }).ToArray();
                return Tr.F(template, args);
            }
            return english;
        }
    }
}
