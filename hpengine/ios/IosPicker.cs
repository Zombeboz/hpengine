#if IOS
using CoreAnimation;
using CoreGraphics;
using Foundation;
using ObjCRuntime;
using UIKit;

namespace HPEngine;

// UIKit alerts keep their preferred action highlighted even as keyboard focus moves.
// Keep one index for the visible selection and for keyboard activation.
internal sealed class IosPicker(string message, string[] choices, int initial, bool allowBack,
    Action<int> choose, string[] backdrops = null, string fallbackBackdrop = null) : UIViewController
{
    readonly UIImageView backdrop = new();
    readonly CAGradientLayer vignette = new();
    readonly UIView cardShadow = new();
    readonly UIVisualEffectView card = new(UIBlurEffect.FromStyle(UIBlurEffectStyle.SystemThinMaterialDark));
    readonly UILabel heading = new();
    readonly List<UIButton> rows = new();
    readonly Dictionary<string, UIImage> backdropCache = new();
    string currentBackdrop;
    int selected = initial;
    bool accepted;

    public override bool CanBecomeFirstResponder => true;
    public override UIInterfaceOrientationMask GetSupportedInterfaceOrientations() => UIInterfaceOrientationMask.Landscape;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View.BackgroundColor = UIColor.FromRGB(12, 16, 24);

        backdrop.ContentMode = UIViewContentMode.ScaleAspectFill;
        backdrop.ClipsToBounds = true;
        View.AddSubview(backdrop);

        vignette.Colors =
        [
            UIColor.FromRGBA(8, 11, 18, 175).CGColor,
            UIColor.FromRGBA(8, 11, 18, 95).CGColor,
            UIColor.FromRGBA(8, 11, 18, 195).CGColor,
        ];
        vignette.Locations = [NSNumber.FromDouble(0), NSNumber.FromDouble(0.45), NSNumber.FromDouble(1)];
        View.Layer.AddSublayer(vignette);

        cardShadow.BackgroundColor = UIColor.Clear;
        cardShadow.Layer.ShadowColor = UIColor.Black.CGColor;
        cardShadow.Layer.ShadowOpacity = 0.55f;
        cardShadow.Layer.ShadowRadius = 24;
        cardShadow.Layer.ShadowOffset = new CGSize(0, 12);
        View.AddSubview(cardShadow);

        card.ClipsToBounds = true;
        card.Layer.CornerRadius = 22;
        card.Layer.BorderWidth = 1;
        card.Layer.BorderColor = UIColor.FromRGBA(218, 185, 118, 95).CGColor;
        cardShadow.AddSubview(card);

        heading.Text = message;
        heading.TextColor = UIColor.FromRGB(248, 242, 226);
        heading.TextAlignment = UITextAlignment.Center;
        heading.Lines = 2;
        heading.Font = UIFont.SystemFontOfSize(allowBack ? 15 : 21, UIFontWeight.Semibold);
        heading.AdjustsFontSizeToFitWidth = true;
        card.ContentView.AddSubview(heading);

        for (int i = 0; i < choices.Length; i++)
        {
            int index = i;
            var row = new UIButton(UIButtonType.Custom);
            row.SetTitle(choices[i], UIControlState.Normal);
            row.SetTitleColor(UIColor.White, UIControlState.Normal);
            row.TitleLabel.Font = UIFont.SystemFontOfSize(17, UIFontWeight.Medium);
            row.Layer.CornerRadius = 11;
            row.Layer.BorderWidth = 1;
            row.TouchUpInside += (_, _) => Accept(index);
            rows.Add(row);
            card.ContentView.AddSubview(row);
        }
        SelectRow(selected, animateBackdrop: false);
        Bind(UIKeyCommand.UpArrow, "previousRow:");
        Bind(UIKeyCommand.LeftArrow, "previousRow:");
        Bind(UIKeyCommand.DownArrow, "nextRow:");
        Bind(UIKeyCommand.RightArrow, "nextRow:");
        Bind(new NSString("\t"), "nextRow:");
        Bind(new NSString("\t"), "previousRow:", UIKeyModifierFlags.Shift);
        Bind(new NSString("\r"), "activateRow:");
        Bind(new NSString(" "), "activateRow:");
        if (allowBack) Bind(UIKeyCommand.Escape, "goBack:");
    }

    void Bind(NSString key, string action, UIKeyModifierFlags flags = 0)
    {
        var command = UIKeyCommand.Create(key, flags, new Selector(action));
        command.WantsPriorityOverSystemBehavior = true;
        AddKeyCommand(command);
    }

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
        Console.WriteLine($"[Picker] {rows.Count} rows, keyboard focus: {BecomeFirstResponder()}");
    }

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        backdrop.Frame = View.Bounds;
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        vignette.Frame = View.Bounds;
        CATransaction.Commit();

        var area = View.SafeAreaLayoutGuide.LayoutFrame;
        double width = Math.Min(420, area.Width - 28);
        double step = Math.Min(56, (area.Height - 80) / rows.Count);
        double height = 68 + step * rows.Count;
        cardShadow.Frame = new CGRect(area.GetMidX() - width / 2, area.GetMidY() - height / 2, width, height);
        card.Frame = cardShadow.Bounds;
        heading.Frame = new CGRect(14, 6, width - 28, 48);
        for (int i = 0; i < rows.Count; i++)
            rows[i].Frame = new CGRect(14, 58 + step * i, width - 28, step - 6);
    }

    [Export("previousRow:")] void Previous(UIKeyCommand sender) => SelectRow(selected - 1);
    [Export("nextRow:")] void Next(UIKeyCommand sender) => SelectRow(selected + 1);
    [Export("activateRow:")] void Activate(UIKeyCommand sender) => Accept(selected);
    [Export("goBack:")] void Back(UIKeyCommand sender) => Accept(rows.Count - 1);

    void SelectRow(int index, bool animateBackdrop = true)
    {
        selected = (index + rows.Count) % rows.Count;
        Console.WriteLine($"[Picker] selected {selected}: {choices[selected]}");
        for (int i = 0; i < rows.Count; i++)
        {
            bool active = i == selected;
            rows[i].Selected = active;
            rows[i].BackgroundColor = active
                ? UIColor.FromRGBA(184, 134, 44, 230)
                : UIColor.FromRGBA(255, 255, 255, 24);
            rows[i].Layer.BorderColor = active
                ? UIColor.FromRGBA(245, 214, 138, 220).CGColor
                : UIColor.FromRGBA(255, 255, 255, 36).CGColor;
        }
        UpdateBackdrop(animateBackdrop);
    }

    void UpdateBackdrop(bool animate)
    {
        string target = backdrops != null && selected < backdrops.Length ? backdrops[selected] : null;
        target ??= currentBackdrop ?? fallbackBackdrop;
        if (string.IsNullOrEmpty(target) || target == currentBackdrop) return;
        var image = LoadBackdrop(target);
        if (image == null) return;
        currentBackdrop = target;
        if (!animate || backdrop.Image == null)
        {
            backdrop.Image = image;
            return;
        }
        UIView.Transition(backdrop, 0.32, UIViewAnimationOptions.TransitionCrossDissolve, () => backdrop.Image = image, null);
    }

    UIImage LoadBackdrop(string name)
    {
        if (backdropCache.TryGetValue(name, out var cached)) return cached;
        string path = NSBundle.MainBundle.PathForResource(name, "jpg", "backdrops");
        if (string.IsNullOrEmpty(path)) return null;
        using var raw = UIImage.FromFile(path);
        var cg = raw?.CGImage;
        if (cg == null) return null;
        // Source screenshots in images/ are 16:9 with 12.5% top/bottom letterbox bars.
        nint cropY = (nint)Math.Round(cg.Height * 0.126);
        nint cropH = (nint)Math.Round(cg.Height * 0.748);
        using var cropped = cg.WithImageInRect(new CGRect(0, cropY, cg.Width, cropH));
        var image = cropped != null ? new UIImage(cropped) : UIImage.FromFile(path);
        backdropCache[name] = image;
        return image;
    }

    void Accept(int index)
    {
        if (accepted) return;
        accepted = true;
        SelectRow(index, animateBackdrop: false);
        choose(selected);
    }
}
#endif
