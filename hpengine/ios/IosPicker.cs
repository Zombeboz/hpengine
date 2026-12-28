#if IOS
using CoreGraphics;
using Foundation;
using ObjCRuntime;
using UIKit;

namespace HPEngine;

// UIKit alerts keep their preferred action highlighted even as keyboard focus moves.
// Keep one index for the visible selection and for keyboard activation.
internal sealed class IosPicker(string message, string[] choices, int initial, bool allowBack,
    Action<int> choose) : UIViewController
{
    readonly UIView card = new();
    readonly UILabel heading = new();
    readonly List<UIButton> rows = new();
    int selected = initial;
    bool accepted;

    public override bool CanBecomeFirstResponder => true;
    public override UIInterfaceOrientationMask GetSupportedInterfaceOrientations() => UIInterfaceOrientationMask.Landscape;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View.BackgroundColor = UIColor.FromRGB(15, 21, 32);
        card.BackgroundColor = UIColor.FromRGB(31, 40, 55);
        card.Layer.CornerRadius = 20;
        View.AddSubview(card);
        heading.Text = message;
        heading.TextColor = UIColor.White;
        heading.TextAlignment = UITextAlignment.Center;
        heading.Lines = 2;
        heading.Font = UIFont.SystemFontOfSize(allowBack ? 15 : 21, UIFontWeight.Semibold);
        heading.AdjustsFontSizeToFitWidth = true;
        card.AddSubview(heading);
        for (int i = 0; i < choices.Length; i++)
        {
            int index = i;
            var row = new UIButton(UIButtonType.Custom);
            row.SetTitle(choices[i], UIControlState.Normal);
            row.SetTitleColor(UIColor.White, UIControlState.Normal);
            row.TitleLabel.Font = UIFont.SystemFontOfSize(17, UIFontWeight.Medium);
            row.Layer.CornerRadius = 10;
            row.TouchUpInside += (_, _) => Accept(index);
            rows.Add(row);
            card.AddSubview(row);
        }
        SelectRow(selected);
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
        var area = View.SafeAreaLayoutGuide.LayoutFrame;
        double width = Math.Min(408, area.Width - 24);
        double step = Math.Min(58, (area.Height - 80) / rows.Count);
        double height = 64 + step * rows.Count;
        card.Frame = new CGRect(area.GetMidX() - width / 2, area.GetMidY() - height / 2, width, height);
        heading.Frame = new CGRect(10, 4, width - 20, 48);
        for (int i = 0; i < rows.Count; i++)
            rows[i].Frame = new CGRect(12, 56 + step * i, width - 24, step - 5);
    }

    [Export("previousRow:")] void Previous(UIKeyCommand sender) => SelectRow(selected - 1);
    [Export("nextRow:")] void Next(UIKeyCommand sender) => SelectRow(selected + 1);
    [Export("activateRow:")] void Activate(UIKeyCommand sender) => Accept(selected);
    [Export("goBack:")] void Back(UIKeyCommand sender) => Accept(rows.Count - 1);

    void SelectRow(int index)
    {
        selected = (index + rows.Count) % rows.Count;
        Console.WriteLine($"[Picker] selected {selected}: {choices[selected]}");
        for (int i = 0; i < rows.Count; i++)
        {
            rows[i].Selected = i == selected;
            rows[i].BackgroundColor = i == selected ? UIColor.FromRGB(22, 95, 206) : UIColor.FromRGB(49, 60, 77);
        }
    }

    void Accept(int index)
    {
        if (accepted) return;
        accepted = true;
        SelectRow(index);
        choose(selected);
    }
}
#endif
