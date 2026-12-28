#if IOS
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Foundation;
using UIKit;
using HPEngine.Input;
using HP1.UEScript;

namespace HPEngine
{
    static unsafe partial class Program
    {
        sealed record IosGameCandidate(string Folder, string Label, UEEdition.Game ExpectedGame, string Path);

        static string[] iosArgs;
        static nint sdlHandle;

        static int RunIos(string[] args)
        {
            string framework = Path.Combine(NSBundle.MainBundle.BundlePath, "Frameworks", "SDL3.framework", "SDL3");
            sdlHandle = NativeLibrary.Load(framework);
            NativeLibrary.SetDllImportResolver(typeof(SDL.SDL3).Assembly,
                (name, _, _) => name == "SDL3" ? sdlHandle : 0);
            // The .NET iOS host passes Main no arguments; the launch arguments (Xcode scheme, devicectl) are in NSProcessInfo.
            iosArgs = args.Length > 0 ? args : NSProcessInfo.ProcessInfo.Arguments.Skip(1).ToArray();
            // Landscape only, as Info.plist. Without it SDL (3.4.16 UIKit_ComputeViewFrame) judges the orientation by
            // statusBarOrientation, which a scene-based app does not report, and swapped the landscape window to portrait
            // (1640x2360 drawn into a 2360x1640 screen: shifted, black bars, edges cut off).
            SDL.SDL3.SDL_SetHint("SDL_ORIENTATIONS", "LandscapeLeft LandscapeRight");
            // Touches are the on-screen controls (Input/TouchControls.cs), not also a mouse: SDL's emulated mouse would turn
            // and click as well.
            SDL.SDL3.SDL_SetHint("SDL_TOUCH_MOUSE_EVENTS", "0");
            SDL.SDL3.SDL_SetHint("SDL_MOUSE_TOUCH_EVENTS", "0");

            // SDL owns UIApplicationMain and calls the engine on UIKit's main thread.
            var runApp = (delegate* unmanaged[Cdecl]<int, byte**, delegate* unmanaged[Cdecl]<int, byte**, int>, void*, int>)
                NativeLibrary.GetExport(sdlHandle, "SDL_RunApp");
            return runApp(0, null, &IosMain, null);
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static int IosMain(int argc, byte** argv)
        {
            try
            {
                Console.WriteLine($"[iOS] launch arguments: {(iosArgs.Length == 0 ? "none" : string.Join(' ', iosArgs))}");
                var defaults = NSUserDefaults.StandardUserDefaults;
                string key = "TouchLayout.v1." + UIDevice.CurrentDevice.UserInterfaceIdiom;
                TouchControls.Layout = new TouchLayout(defaults.StringForKey(key), value => defaults.SetString(value, key));
                if (iosArgs.Contains("--root") || iosArgs.Contains("--selftest-gpu")) return Run(iosArgs);

                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                (var installed, var problems) = DiscoverIosGames(docs);

                if (installed.Count == 0)
                {
                    string message = "Copy an installed PC Harry Potter game folder into On My iPhone or On My iPad → Harry Potter in Files "
                        + "(or with Finder over USB):\n"
                        + "• game (Harry Potter 1)\n"
                        + "• hp2 (Harry Potter 2)\n"
                        + "• hp3 (Harry Potter 3)\n\n"
                        + "Each folder must contain System and Maps. Reopen HPEngine when the copy finishes.";
                    if (problems.Count > 0)
                        message += "\n\nDetected issues:\n" + string.Join("\n", problems);
                    Console.Error.WriteLine(message);
                    FatalBox(message);
                    return Packaging.InstallRoot.ExitCode;
                }

                // Device smoke tests select the same launch path as a tap.
                int pick = Array.IndexOf(iosArgs, "--ios-game");
                string requested = pick >= 0 ? iosArgs[pick + 1] : null;
                if (pick >= 0) iosArgs = [.. iosArgs.Take(pick), .. iosArgs.Skip(pick + 2)];
                IosGameCandidate selected = requested != null ? installed.Single(g => g.Folder == requested)
                    : PickIosGame(installed);

                string[] launchArgs = BuildIosLaunchArgs(docs, selected, iosArgs);
                Console.WriteLine($"[iOS] launching {selected.Label} ({selected.Path}): {string.Join(' ', launchArgs)}");
                int status = Run(launchArgs);
                // SDL's UIKit delegate deliberately keeps UIApplication alive when
                // SDL_main returns. The desktop engine has one session per process
                // and leaves its last frame behind. Finish only after Run unwinds.
                if (status == 0)
                {
                    QueuedWriter.Drain();
                    Environment.Exit(0);
                }
                return status;
            }
            catch (Exception error)
            {
                // Managed exceptions cannot cross the native SDL_main callback.
                Console.Error.WriteLine(error);
                return 1;
            }
        }

        static (List<IosGameCandidate> Installed, List<string> Problems) DiscoverIosGames(string docs)
        {
            var candidates = new[]
            {
                new IosGameCandidate("game", "Philosopher’s Stone", UEEdition.Game.HP1, Path.Combine(docs, "game")),
                new IosGameCandidate("hp2", "Chamber of Secrets", UEEdition.Game.HP2, Path.Combine(docs, "hp2")),
                new IosGameCandidate("hp3", "Prisoner of Azkaban", UEEdition.Game.HP3, Path.Combine(docs, "hp3")),
            };

            var installed = new List<IosGameCandidate>();
            var problems = new List<string>();

            foreach (var candidate in candidates)
            {
                if (!Directory.Exists(candidate.Path))
                    continue;

                string missing = Packaging.InstallRoot.Missing(candidate.Path);
                if (missing is not null)
                {
                    string issue = $"{candidate.Folder}: {missing}";
                    Console.WriteLine($"[iOS] skipping {issue}");
                    problems.Add($"• {issue}");
                    continue;
                }

                UEEdition.Game detected = UEEdition.Of(candidate.Path).Game;
                if (detected != candidate.ExpectedGame)
                {
                    string issue = $"{candidate.Folder}: expected {candidate.ExpectedGame}, found {detected}";
                    Console.WriteLine($"[iOS] skipping {issue}");
                    problems.Add($"• {issue}");
                    continue;
                }

                Console.WriteLine($"[iOS] found {candidate.Label} at {candidate.Path}");
                installed.Add(candidate);
            }

            return (installed, problems);
        }

        static IosGameCandidate PickIosGame(List<IosGameCandidate> installed)
        {
            int focus = 0;
            string fallbackBackdrop = installed[0].Folder;
            string[] gameBackdrops = installed.Select(g => g.Folder).Append(null).ToArray();
            while (true)
            {
                var games = installed.Select(g => g.Label).Append($"Controls · {SavedControls()}").ToArray();
                int choice = Choose("Choose a game", games, focus, backdrops: gameBackdrops, fallbackBackdrop: fallbackBackdrop);
                if (choice < installed.Count) return installed[choice];
                focus = choice;
                string[] modes = ["Modern", "Classic", "Custom"];
                int mode = Choose($"Keyboard and mouse · {SavedControls()}\nCustom uses saved in-game bindings.",
                    [.. modes, "Edit Touch Layout", "Back"], Array.IndexOf(modes, SavedControls()), allowBack: true,
                    fallbackBackdrop: fallbackBackdrop);
                if (mode == modes.Length) EditTouchLayout();
                if (mode < modes.Length) NSUserDefaults.StandardUserDefaults.SetString(modes[mode], "KeyboardPreset");
            }
        }

        // SDL calls IosMain synchronously on the UIKit thread. Keep servicing
        // that run loop until Done, then restore SDL's window before the picker.
        static void EditTouchLayout() =>
            ShowPanel(done => new TouchLayoutEditor(TouchControls.Layout, done));

        static void ShowPanel(Func<Action, UIViewController> create)
        {
            // On cold launch SDL can call main before sceneDidBecomeActive.
            var scene = UIApplication.SharedApplication.ConnectedScenes.OfType<UIWindowScene>()
                .OrderByDescending(s => s.ActivationState == UISceneActivationState.ForegroundActive).First();
            var previous = scene.Windows.FirstOrDefault(w => w.IsKeyWindow);
            bool finished = false;
            using var panel = create(() => finished = true);
            using var window = new UIWindow(scene) { RootViewController = panel };
            window.MakeKeyAndVisible();
            try
            {
                while (!finished)
                {
                    using var pool = new NSAutoreleasePool();
                    using var until = NSDate.FromTimeIntervalSinceNow(.05);
                    NSRunLoop.Main.RunUntil(NSRunLoopMode.Default, until);
                }
            }
            finally
            {
                window.Hidden = true;
                window.RootViewController = null;
                previous?.MakeKeyWindow();
            }
        }

        static string SavedControls() => NSUserDefaults.StandardUserDefaults.StringForKey("KeyboardPreset") switch
        {
            "Classic" => "Classic", "Custom" => "Custom", _ => "Modern"
        };

        static int Choose(string message, string[] choices, int initial, bool allowBack = false,
            string[] backdrops = null, string fallbackBackdrop = null)
        {
            int selected = initial;
            ShowPanel(done => new IosPicker(message, choices, initial, allowBack, index =>
            {
                selected = index;
                done();
            }, backdrops, fallbackBackdrop));
            return selected;
        }

        static string[] BuildIosLaunchArgs(string docs, IosGameCandidate game, string[] extraArgs)
        {
            var launch = new List<string> { "--root", game.Path, "--controls", SavedControls() };

            switch (game.ExpectedGame)
            {
                case UEEdition.Game.HP2:
                {
                    string hp2SaveDir = Path.Combine(docs, "HP2Data", "Save");
                    Directory.CreateDirectory(Path.Combine(hp2SaveDir, "Slot1"));
                    if (!extraArgs.Contains("--hp2-savedir"))
                    {
                        launch.Add("--hp2-savedir");
                        launch.Add(hp2SaveDir);
                    }
                    if (!extraArgs.Contains("--hp2-cmdline"))
                    {
                        bool hasSave = new FileInfo(Path.Combine(hp2SaveDir, "Slot1", "save0.hp1sav")) is { Exists: true, Length: > 0 };
                        launch.Add("--hp2-cmdline");
                        launch.Add(hasSave ? " -LOADGAME=0  -SAVESLOT=1" : "PrivetDr.unr  -SAVESLOT=1");
                    }
                    break;
                }
                case UEEdition.Game.HP3:
                {
                    string hp3DataDir = Path.Combine(docs, "HP3Data");
                    if (!extraArgs.Contains("--hp3-data"))
                    {
                        launch.Add("--hp3-data");
                        launch.Add(hp3DataDir);
                    }
                    break;
                }
            }

            launch.AddRange(extraArgs);
            return launch.ToArray();
        }
    }
}
#endif
