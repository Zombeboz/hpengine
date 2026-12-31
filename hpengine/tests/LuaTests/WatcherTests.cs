// Live reload: what the host does with a mod that changed on disk.
using HPEngine.Lua;

static partial class Program
{
    /// <summary>On Windows a junction: a symbolic link needs a right that a user does not have.</summary>
    static bool LinkFolder(string link, string target)
    {
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(link, target); return true; }
        using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { RedirectStandardOutput = true });
        mklink.WaitForExit();
        return mklink.ExitCode == 0;
    }

    static void HostLiveReload()
    {
        const string script = "hp.after('ChestBronze', 'Open', function() hp.message('v1 hook') end)";
        var rig = new Rig(r => r.Hooks.Add("ChestBronze", "Open"), script);
        void Change(string text)
        {
            rig.Edit("A", text);
            rig.Changed.Add("A");
            rig.Tick(0.1f);
        }
        Change(script.Replace("v1", "v2"));
        Opens("the hooks of the old run are gone", rig, "v2 hook | 1,2 -> 1");
        Change("\nx = = 1");
        Check("a broken file: file and line", rig.World.Messages.Count == 1 && rig.World.Messages[0].StartsWith("Lua mod A stopped: main.lua:2:"), rig.Said());
        rig.Said();
        rig.Tick(0.1f, 3);
        Said("it stays stopped", rig, "");
        Change("hp.message('fixed')");
        Said("until it is repaired", rig, "fixed");
    }
}
