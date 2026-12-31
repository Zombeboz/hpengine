#if ANDROID
using Android.App;
using Android.Content;
using Android.Content.PM;
using HPEngine.Packaging;
using Org.Libsdl.App;

[assembly: Application(Icon = "@mipmap/ic_launcher")]

namespace HPEngine
{
    // SDL's activity (the Java classes and their binding are in the ppy.SDL3-CS package) owns the window surface and
    // calls Main on its own SDL thread. The Java name is fixed so `am start -n org.hpengine.android/.HPEngineActivity` finds it.
    [Activity(Name = "org.hpengine.android.HPEngineActivity", MainLauncher = true, Exported = true,
        ScreenOrientation = ScreenOrientation.SensorLandscape, LaunchMode = LaunchMode.SingleInstance,
        Theme = "@android:style/Theme.NoTitleBar.Fullscreen",
        // SDL's own manifest list (android-project/app/src/main/AndroidManifest.xml) and, beyond it, the display's density and
        // colour mode: none of these restarts the activity. A restart ends the game (SDL's onDestroy quits the engine and
        // the process ends, see RunAndroid): seen in the emulator with `wm density`, a change SDL's surface callbacks
        // carry without one.
        ConfigurationChanges = ConfigChanges.Density | ConfigChanges.ColorMode | ConfigChanges.LayoutDirection | ConfigChanges.Locale | ConfigChanges.GrammaticalGender
            | ConfigChanges.FontScale | ConfigChanges.FontWeightAdjustment | ConfigChanges.Orientation | ConfigChanges.UiMode
            | ConfigChanges.ScreenLayout | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize | ConfigChanges.Keyboard
            | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation)]
    public class HPEngineActivity : SDLActivity
    {
        // No libmain.so: the engine is managed code, entered through Main below.
        protected override string[] GetLibraries() => ["SDL3"];
        protected override void Main() => Program.RunAndroid(this);

        // No frame is presented from the pause on (PhoneSurface). onResume: SDL's thread is still held in its event pump
        // until the surface is back, so nothing presents before that.
        protected override void OnPause() { PhoneSurface.Paused = true; base.OnPause(); }
        protected override void OnResume() { base.OnResume(); PhoneSurface.Paused = false; }

        // The system folder picker's answer for the game import (AndroidImport.cs).
        protected override void OnActivityResult(int requestCode, Result resultCode, Intent data)
        {
            base.OnActivityResult(requestCode, resultCode, data);
            if (requestCode is AndroidImport.PickFolder or AndroidImport.PickModArchive or AndroidImport.PickModFolder) AndroidImport.Picked(resultCode == Result.Ok ? data?.Data : null);
        }
    }

    static unsafe partial class Program
    {
        internal static void RunAndroid(Activity activity)
        {
            int code = 1;
            try
            {
                // SDLActivity.nativeRunMain is not used, so nothing has called SDL_RunApp.
                SDL.SDL3.SDL_SetMainReady();
                SDL.SDL3.SDL_SetHint("SDL_ORIENTATIONS", "LandscapeLeft LandscapeRight");
                // Touches are the on-screen controls (Input/TouchControls.cs), not also a mouse, and a mouse is not a finger.
                SDL.SDL3.SDL_SetHint("SDL_TOUCH_MOUSE_EVENTS", "0");
                SDL.SDL3.SDL_SetHint("SDL_MOUSE_TOUCH_EVENTS", "0");
                // The system's Back comes as a key (the start screen: back a page; a game: Escape, Input/SdlKeyMap.cs) and
                // does not close the activity under the game.
                SDL.SDL3.SDL_SetHint("SDL_ANDROID_TRAP_BACK_BUTTON", "1");
                // Launch arguments: `am start ... --esa args --map,Lev_Tut1` (a string array extra).
                string[] args = activity.Intent?.GetStringArrayExtra("args") ?? [];
                Console.WriteLine($"[Android] launch arguments: {(args.Length == 0 ? "none" : string.Join(' ', args))}");
                // The player's layout of the on-screen controls, kept in the app's own files.
                Input.TouchControls.Layout = MobileShell.LoadTouchLayout(Path.Combine(activity.FilesDir.AbsolutePath, "touch-layout.txt"));
                if (args.Contains("--root") || args.Contains("--selftest-gpu")) code = Run(args);
                else
                {
                    // The start screen (MobileShell.cs). The games are in the app's own files (hp1, hp2, hp3), copied there
                    // by the import; a folder a computer put into the app's folder on the shared storage
                    // (Android/data/org.hpengine.android/files) is taken as it lies.
                    string own = activity.FilesDir.AbsolutePath;
                    MobileShell.Also = activity.GetExternalFilesDir(null)?.AbsolutePath;
                    MobileShell.Import = (target, whyNot) => AndroidImport.Start(activity, target, whyNot);
                    MobileShell.StartsAgain = true;
                    MobileShell.TouchEditor = true;
                    AndroidImport.Activity = activity;
                    Console.WriteLine($"[Android] games: {own}; also {MobileShell.Also ?? "nowhere"}");
                    code = RunMobileShell(own, args, null, Java.Util.Locale.Default.ToLanguageTag());
                }
                Console.WriteLine($"[Android] engine returned {code}");
            }
            catch (Exception error)
            {
                // A managed exception must not unwind into SDL's Java thread.
                Console.Error.WriteLine(error);
            }
            // One session per process (the games keep their state in statics). A game that ended by itself is followed by the
            // start screen (MobileShell.BackTo, NOT ORIGINAL): the activity's task is started again, and this process ends, so
            // the system starts a new one for it — the start screen and the next game run as after a tap on the icon.
            // Otherwise the activity closes and the process ends. Left alive, Android would hand the old process a new activity.
            if (MobileShell.BackTo != 0)
            {
                var again = Android.Content.Intent.MakeRestartActivityTask(activity.ComponentName);
                again.PutExtra("args", MobileShell.AgainArgs(activity.Intent?.GetStringArrayExtra("args") ?? []));
                Console.WriteLine($"[Android] the app starts again, on the start screen with game {MobileShell.BackTo}; process {Environment.ProcessId} ends");
                QueuedWriter.Drain();
                activity.StartActivity(again);
                Java.Lang.JavaSystem.Exit(0);
            }
            QueuedWriter.Drain();
            activity.FinishAndRemoveTask();
            Java.Lang.JavaSystem.Exit(code);
        }
    }
}
#endif
