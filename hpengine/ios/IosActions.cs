#if IOS
using CoreGraphics;
using Foundation;
using UIKit;
using UniformTypeIdentifiers;
using System;

namespace HPEngine.Packaging
{
    internal sealed class IosActions : PlatformActions, IAppSettings
    {
        protected override bool Open(string url) => SDL.SDL3.SDL_OpenURL(url) || Refused("open url: " + SDL.SDL3.SDL_GetError());

        // UIActivityViewController over the start screen's view (SDL's window is the key window of the active scene). It
        // does not block: SDL's event pump runs UIKit's loop. An iPad needs the popover's source, or presenting throws.
        // The view controller on screen (SDL's window is the key window of the active scene); null: there is no window.
        static UIViewController Top()
        {
            var window = UIApplication.SharedApplication.ConnectedScenes.OfType<UIWindowScene>()
                .OrderByDescending(s => s.ActivationState == UISceneActivationState.ForegroundActive)
                .SelectMany(s => s.Windows).FirstOrDefault(w => w.IsKeyWindow);
            var top = window?.RootViewController;
            while (top?.PresentedViewController != null) top = top.PresentedViewController;
            return top;
        }

        protected override bool Share(string path, ShareAnchor anchor)
        {
            var top = Top();
            if (top == null) return Refused("share: no window");
            var sheet = new UIActivityViewController(new NSObject[] { NSUrl.FromFilename(path) }, null);
            if (sheet.PopoverPresentationController is { } popover)
            {
                var b = top.View.Bounds;
                popover.SourceView = top.View;
                popover.SourceRect = new CGRect(b.X + anchor.X * b.Width, b.Y + anchor.Y * b.Height, anchor.Width * b.Width, anchor.Height * b.Height);
            }
            top.PresentViewController(sheet, true, null);
            return true;
        }

        // UIDocumentPickerViewController for an archive (.zip; .7z / .rar too, refused with their reason) or a folder. The
        // picked item stays outside the app: access to it is asked for and held until the add ended. NOT RUN ON A REAL
        // DEVICE.
        ModPicker _picker;   // the delegate, held while the picker is up
        public override void PickMod(bool folder, Action<PickedMod> picked)
        {
            var top = Top();
            if (top == null) { Refused("pick: no window"); picked(null); return; }
            var sheet = new UIDocumentPickerViewController(folder ? new[] { UTTypes.Folder } : new[] { UTTypes.Archive }, false);
            _picker = new ModPicker(url =>
            {
                _picker = null;
                if (url == null) { picked(null); return; }
                bool held = url.StartAccessingSecurityScopedResource();
                string path = url.Path;
                picked(new PickedMod(System.IO.Path.GetFileName(path), mods => mods.Add(path), held ? url.StopAccessingSecurityScopedResource : null));
            });
            sheet.Delegate = _picker;
            top.PresentViewController(sheet, true, null);
        }

        sealed class ModPicker(Action<NSUrl> answer) : UIDocumentPickerDelegate
        {
            public override void DidPickDocument(UIDocumentPickerViewController controller, NSUrl[] urls) => answer(urls is { Length: > 0 } ? urls[0] : null);
            public override void WasCancelled(UIDocumentPickerViewController controller) => answer(null);
        }

        // iOS plays none of these when its own switch (Settings, Sounds & Haptics, System Haptics) is off. The start screen's
        // thread is the main thread. NOT RUN ON A REAL DEVICE.
        UISelectionFeedbackGenerator _change;
        UIImpactFeedbackGenerator _press;
        UINotificationFeedbackGenerator _refused;
        public override void Haptic(Tick tick)
        {
            if (tick == Tick.Change) (_change ??= new UISelectionFeedbackGenerator()).SelectionChanged();
            else if (tick == Tick.Press) (_press ??= new UIImpactFeedbackGenerator(UIImpactFeedbackStyle.Light)).ImpactOccurred();
            else if (tick == Tick.Refused) (_refused ??= new UINotificationFeedbackGenerator()).NotificationOccurred(UINotificationFeedbackType.Warning);
        }
        public override bool ReduceMotion => UIAccessibility.IsReduceMotionEnabled;

        // NSUserDefaults, where the touch layout is kept too (IosEntry.cs).
        public override IAppSettings Settings(string documents) => this;
        public string Get(string key) => NSUserDefaults.StandardUserDefaults.StringForKey(key);
        public void Set(string key, string value) => NSUserDefaults.StandardUserDefaults.SetString(value, key);
    }
}
#endif
