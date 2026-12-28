using HP1.UEScript;
using static HP1.UEScript.UEInput.KeyboardPreset;

// No game files needed. Optional arguments are real HP1, HP2 and HP3 install roots.
string path = Path.GetTempFileName();
try
{
    File.WriteAllText(path, "[Engine.Input]\nW=MoveForward\nA=StrafeLeft\nD=StrafeRight\nS=MoveBackward\nSpace=Jump\nRightMouse=Jump\nLeftMouse=Cast\nJoy1=Jump\nMouseX=Look\n");
    foreach (var game in Enum.GetValues<UEEdition.Game>())
    {
        int i = Array.IndexOf(Enum.GetValues<UEEdition.Game>(), game);
        var ini = new UEIniFile(args.Length == 0 ? path : Path.Combine(args[i], "System", "DefUser.ini"));
        var config = new UEConfig(null, ini);
        config.BindStore(UEConfig.SeededMemory(("User", "Engine.Input", "W", "Personal"),
            ("User", "Engine.Input", "Joy1", "Controller"), ("User", "Engine.Input", "Space", "")));
        var input = new UEInput();
        var original = new UEInput();
        original.LoadBindings(ini.Section("Engine.Input"));
        string Read(UEInput src, string key) => src.TryGetBinding(key, out var value) ? value : "";
        void Expect(string key, string value)
        {
            if (Read(input, key) != value) throw new Exception($"{game} {UEInput.Preset} {key}: expected {value}, got {Read(input, key)}");
        }
        foreach (var mode in new[] { Modern, Classic, Custom, Modern })
        {
            UEInput.Preset = mode;
            input.LoadGameBindings(config.InputBindings(), game);
            Expect("Joy1", "Controller");
            Expect("MouseX", Read(original, "MouseX"));
            Expect("LeftMouse", Read(original, "LeftMouse"));
            if (mode == Classic)
            {
                foreach (var k in new[] { "W", "A", "S", "D", "Space", "RightMouse", "E", "Q", "M" })
                    Expect(k, Read(original, k));
            }
            else if (mode == Custom) { Expect("W", "Personal"); Expect("Space", ""); }
            else
            {
                Expect("RightMouse", game switch {
                    UEEdition.Game.HP1 => "Button bBroomBoost",
                    UEEdition.Game.HP2 => "Button bBroomAction | Button bDuelCycleSpell",
                    _ => "Zoom" });
                if (!Read(input, "Space").StartsWith("Jump") || !Read(input, "W").StartsWith("MoveForward")
                    || !Read(input, "A").StartsWith("StrafeLeft") || !Read(input, "D").StartsWith("StrafeRight")
                    || !Read(input, "S").StartsWith("MoveBackward")) throw new Exception($"Movement: {game}");
                if (game == UEEdition.Game.HP2) { Expect("Q", "Button bDrinkWiggenwell"); Expect("M", "Button bOpenMap"); }
                if (game == UEEdition.Game.HP3) { Expect("M", "ShowMap"); Expect("E", "Use | BypassCutscene | EndCreaturePossess"); }
            }
        }
        Console.WriteLine($"{game} presets passed");
    }
}
finally { File.Delete(path); }
