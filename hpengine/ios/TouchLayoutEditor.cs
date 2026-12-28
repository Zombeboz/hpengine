#if IOS
using CoreGraphics;
using HPEngine.Input;
using UIKit;

namespace HPEngine
{
    internal sealed class TouchLayoutEditor : UIViewController
    {
        static readonly TouchPart[] Parts =
        [
            TouchPart.Move,
            TouchPart.Jump,
            TouchPart.Cast,
            TouchPart.Pause
        ];

        static readonly string[] PartLabels = ["Move", "Jump", "Cast", "Pause"];

        static readonly UIColor AccentColor = UIColor.FromRGB(240, 190, 88);
        static readonly UIColor SurfaceBorder = UIColor.FromWhiteAlpha(1f, 0.22f);

        readonly TouchLayout layout;
        readonly Action done;

        readonly DiscView[] discs = new DiscView[Parts.Length];
        TouchPart selected = TouchPart.Move;

        UIVisualEffectView panel;
        UIView panelHeader;
        UIView panelBody;
        UILabel titleLabel;
        UIButton collapseButton;
        UIButton doneButton;

        UISegmentedControl partSelector;
        UILabel sizeValueLabel;
        UISlider sizeSlider;
        UILabel opacityValueLabel;
        UISlider opacitySlider;
        UILabel sensitivityValueLabel;
        UISlider sensitivitySlider;
        UISegmentedControl stickModeControl;
        UISegmentedControl handednessControl;
        UIButton resetButton;

        UILabel hintLabel;

        bool collapsed;
        bool panelPositioned;
        CGPoint panelCenterRatio = new CGPoint(0.5, 0.30);
        CGPoint panelDragStart;
        CGPoint discDragStart;
        CGRect lastBounds;

        public TouchLayoutEditor(TouchLayout layout, Action done)
        {
            this.layout = layout ?? throw new ArgumentNullException(nameof(layout));
            this.done = done;
            ModalPresentationStyle = UIModalPresentationStyle.FullScreen;
        }

        public override UIInterfaceOrientationMask GetSupportedInterfaceOrientations()
            => UIInterfaceOrientationMask.Landscape;

        public override UIInterfaceOrientation PreferredInterfaceOrientationForPresentation()
            => UIInterfaceOrientation.LandscapeLeft;

        public override bool PrefersStatusBarHidden() => true;

        public override bool PrefersHomeIndicatorAutoHidden => true;

        public override void ViewDidLoad()
        {
            base.ViewDidLoad();

            View.BackgroundColor = UIColor.FromRGB(15, 21, 32);
            View.MultipleTouchEnabled = false;

            BuildHintLabel();
            BuildDiscs();
            BuildPanel();

            SyncControls();
            SelectPart(selected, animate: false);
            ApplyLayout();
        }

        public override void ViewDidLayoutSubviews()
        {
            base.ViewDidLayoutSubviews();

            CGRect bounds = View.Bounds;
            if (bounds.Width <= 1 || bounds.Height <= 1) return;

            bool sizeChanged = bounds != lastBounds;
            lastBounds = bounds;

            if (sizeChanged)
            {
                UIEdgeInsets safe = View.SafeAreaInsets;
                hintLabel.Frame = new CGRect(
                    safe.Left + 16,
                    bounds.Height - safe.Bottom - 26,
                    Math.Max(0, bounds.Width - safe.Left - safe.Right - 32),
                    20);

                ApplyLayout();
                LayoutPanel(bounds, safe, keepRatio: panelPositioned);
                panelPositioned = true;
            }
        }

        void BuildHintLabel()
        {
            hintLabel = new UILabel
            {
                Text = "Drag controls apart · Tap to resize · Drag the panel by its title",
                Font = UIFont.SystemFontOfSize(11, UIFontWeight.Medium),
                TextColor = UIColor.FromWhiteAlpha(1f, 0.62f),
                TextAlignment = UITextAlignment.Center,
                UserInteractionEnabled = false
            };
            View.AddSubview(hintLabel);
        }

        void BuildDiscs()
        {
            for (int i = 0; i < Parts.Length; ++i)
            {
                TouchPart part = Parts[i];
                var disc = new DiscView(part, PartLabels[i]);

                var tap = new UITapGestureRecognizer(() =>
                {
                    SelectPart(part, animate: true);
                });

                var pan = new UIPanGestureRecognizer(gesture => HandleDiscPan(part, disc, gesture))
                {
                    MaximumNumberOfTouches = 1
                };

                disc.AddGestureRecognizer(tap);
                disc.AddGestureRecognizer(pan);

                discs[i] = disc;
                View.AddSubview(disc);
            }
        }

        void BuildPanel()
        {
            var blur = UIBlurEffect.FromStyle(UIBlurEffectStyle.SystemThinMaterialDark);
            panel = new UIVisualEffectView(blur)
            {
                ClipsToBounds = true
            };
            panel.Layer.CornerRadius = 14;
            panel.Layer.BorderWidth = 1;
            panel.Layer.BorderColor = SurfaceBorder.CGColor;

            // Header bar (drag handle + collapse + done)
            panelHeader = new UIView
            {
                BackgroundColor = UIColor.FromWhiteAlpha(1f, 0.06f)
            };
            var headerPan = new UIPanGestureRecognizer(HandlePanelPan)
            {
                MaximumNumberOfTouches = 1
            };
            panelHeader.AddGestureRecognizer(headerPan);

            var grip = new UIView
            {
                BackgroundColor = UIColor.FromWhiteAlpha(1f, 0.36f),
                UserInteractionEnabled = false
            };
            grip.Layer.CornerRadius = 2;
            grip.Tag = 100;

            titleLabel = new UILabel
            {
                Text = "Touch Controls",
                Font = UIFont.SystemFontOfSize(13, UIFontWeight.Semibold),
                TextColor = UIColor.White,
                UserInteractionEnabled = false
            };

            collapseButton = CreateHeaderButton("Hide", UIColor.FromWhiteAlpha(1f, 0.14f), UIColor.White);
            collapseButton.TouchUpInside += (_, _) => ToggleCollapsed();

            doneButton = CreateHeaderButton("Done", AccentColor, UIColor.FromWhiteAlpha(0.08f, 1f));
            doneButton.TitleLabel.Font = UIFont.SystemFontOfSize(13, UIFontWeight.Bold);
            doneButton.TouchUpInside += (_, _) =>
            {
                layout.Save();
                done?.Invoke();
            };

            panelHeader.AddSubview(grip);
            panelHeader.AddSubview(titleLabel);
            panelHeader.AddSubview(collapseButton);
            panelHeader.AddSubview(doneButton);

            // Body controls
            panelBody = new UIView();

            partSelector = new UISegmentedControl(PartLabels)
            {
                SelectedSegment = (int)selected
            };
            StyleSegmented(partSelector);
            partSelector.ValueChanged += (_, _) =>
            {
                if (partSelector.SelectedSegment >= 0 && partSelector.SelectedSegment < Parts.Length)
                    SelectPart(Parts[partSelector.SelectedSegment], animate: true);
            };

            sizeSlider = CreateSlider(0.65f, 1.6f);
            sizeSlider.ValueChanged += (_, _) =>
            {
                float value = (float)Math.Clamp(sizeSlider.Value, 0.65, 1.6);
                float previous = layout.Scale(selected);
                layout.SetScale(selected, value);
                if (value > previous && layout.Crowded(selected, (float)View.Bounds.Width, (float)View.Bounds.Height))
                {
                    layout.SetScale(selected, previous);
                    sizeSlider.Value = previous;
                    return;
                }
                layout.Save();
                sizeValueLabel.Text = FormatPercent(value);
                ApplyLayout();
            };
            (UIView sizeRow, sizeValueLabel) = CreateSliderRow("Size", sizeSlider);

            opacitySlider = CreateSlider(0.15f, 1.0f);
            opacitySlider.ValueChanged += (_, _) =>
            {
                float value = (float)Math.Clamp(opacitySlider.Value, 0.15, 1.0);
                layout.Opacity = value;
                layout.Save();
                opacityValueLabel.Text = FormatPercent(value);
                ApplyLayout();
            };
            (UIView opacityRow, opacityValueLabel) = CreateSliderRow("Opacity", opacitySlider);

            sensitivitySlider = CreateSlider(0.25f, 3.0f);
            sensitivitySlider.ValueChanged += (_, _) =>
            {
                float value = (float)Math.Clamp(sensitivitySlider.Value, 0.25, 3.0);
                layout.Sensitivity = value;
                layout.Save();
                sensitivityValueLabel.Text = $"{value:0.00}×";
            };
            (UIView sensitivityRow, sensitivityValueLabel) = CreateSliderRow("Camera", sensitivitySlider);

            stickModeControl = new UISegmentedControl(new[] { "Fixed", "Floating" });
            StyleSegmented(stickModeControl);
            stickModeControl.ValueChanged += (_, _) =>
            {
                layout.Floating = stickModeControl.SelectedSegment == 1;
                layout.Save();
                ApplyLayout();
            };

            handednessControl = new UISegmentedControl(new[] { "Right-handed", "Left-handed" });
            StyleSegmented(handednessControl);
            handednessControl.ValueChanged += (_, _) =>
            {
                bool left = handednessControl.SelectedSegment == 1;
                if (layout.LeftHanded != left) layout.Mirror();
                layout.Save();
                SyncControls();
                ApplyLayout();
            };

            resetButton = new UIButton(UIButtonType.System)
            {
                BackgroundColor = UIColor.FromWhiteAlpha(1f, 0.12f)
            };
            resetButton.SetTitle("Reset", UIControlState.Normal);
            resetButton.SetTitleColor(UIColor.White, UIControlState.Normal);
            resetButton.TitleLabel.Font = UIFont.SystemFontOfSize(12, UIFontWeight.Semibold);
            resetButton.Layer.CornerRadius = 8;
            resetButton.TouchUpInside += (_, _) =>
            {
                layout.Reset(layout.LeftHanded);
                layout.Save();
                SyncControls();
                ApplyLayout();
            };

            panelBody.AddSubview(partSelector);
            panelBody.AddSubview(sizeRow);
            panelBody.AddSubview(opacityRow);
            panelBody.AddSubview(sensitivityRow);
            panelBody.AddSubview(stickModeControl);
            panelBody.AddSubview(handednessControl);
            panelBody.AddSubview(resetButton);

            panel.ContentView.AddSubview(panelHeader);
            panel.ContentView.AddSubview(panelBody);
            View.AddSubview(panel);
        }

        static UIButton CreateHeaderButton(string title, UIColor bg, UIColor fg)
        {
            var button = new UIButton(UIButtonType.System)
            {
                BackgroundColor = bg
            };
            button.SetTitle(title, UIControlState.Normal);
            button.SetTitleColor(fg, UIControlState.Normal);
            button.TitleLabel.Font = UIFont.SystemFontOfSize(12, UIFontWeight.Semibold);
            button.Layer.CornerRadius = 8;
            return button;
        }

        static UISlider CreateSlider(float min, float max)
        {
            return new UISlider
            {
                MinValue = min,
                MaxValue = max,
                Continuous = true,
                MinimumTrackTintColor = AccentColor,
                MaximumTrackTintColor = UIColor.FromWhiteAlpha(1f, 0.25f)
            };
        }

        static (UIView Row, UILabel ValueLabel) CreateSliderRow(string name, UISlider slider)
        {
            var row = new UIView();
            var label = new UILabel
            {
                Text = name,
                Font = UIFont.SystemFontOfSize(11, UIFontWeight.Medium),
                TextColor = UIColor.FromWhiteAlpha(1f, 0.88f),
                Tag = 1
            };
            var value = new UILabel
            {
                Font = UIFont.MonospacedDigitSystemFontOfSize(11, UIFontWeight.Semibold),
                TextColor = AccentColor,
                TextAlignment = UITextAlignment.Right,
                Tag = 2
            };
            slider.Tag = 3;

            row.AddSubview(label);
            row.AddSubview(slider);
            row.AddSubview(value);
            return (row, value);
        }

        static void StyleSegmented(UISegmentedControl control)
        {
            control.BackgroundColor = UIColor.FromWhiteAlpha(0f, 0.28f);
            control.SelectedSegmentTintColor = UIColor.FromWhiteAlpha(1f, 0.24f);
            control.SetTitleTextAttributes(
                new UIStringAttributes
                {
                    Font = UIFont.SystemFontOfSize(11, UIFontWeight.Medium),
                    ForegroundColor = UIColor.FromWhiteAlpha(1f, 0.78f)
                },
                UIControlState.Normal);
            control.SetTitleTextAttributes(
                new UIStringAttributes
                {
                    Font = UIFont.SystemFontOfSize(11, UIFontWeight.Semibold),
                    ForegroundColor = UIColor.White
                },
                UIControlState.Selected);
        }

        static string FormatPercent(float value) => $"{(int)Math.Round(value * 100f)}%";

        void ToggleCollapsed()
        {
            collapsed = !collapsed;
            collapseButton.SetTitle(collapsed ? "Edit" : "Hide", UIControlState.Normal);
            if (!collapsed) panelBody.Hidden = false;
            UIView.Animate(0.18, () =>
            {
                panelBody.Alpha = collapsed ? 0f : 1f;
                LayoutPanel(View.Bounds, View.SafeAreaInsets, keepRatio: true);
            }, () => { if (collapsed) panelBody.Hidden = true; });
        }

        void SelectPart(TouchPart part, bool animate)
        {
            selected = part;
            int idx = Array.IndexOf(Parts, part);
            if (idx >= 0 && partSelector.SelectedSegment != idx)
                partSelector.SelectedSegment = idx;

            View.InsertSubviewBelow(discs[idx], panel);
            float scale = layout.Scale(part);
            sizeSlider.Value = scale;
            sizeValueLabel.Text = FormatPercent(scale);

            for (int i = 0; i < discs.Length; ++i)
                discs[i].SetSelected(Parts[i] == part, animate);
        }

        void SyncControls()
        {
            float scale = layout.Scale(selected);
            sizeSlider.Value = scale;
            sizeValueLabel.Text = FormatPercent(scale);

            opacitySlider.Value = layout.Opacity;
            opacityValueLabel.Text = FormatPercent(layout.Opacity);

            sensitivitySlider.Value = layout.Sensitivity;
            sensitivityValueLabel.Text = $"{layout.Sensitivity:0.00}×";

            stickModeControl.SelectedSegment = layout.Floating ? 1 : 0;
            handednessControl.SelectedSegment = layout.LeftHanded ? 1 : 0;
        }

        void ApplyLayout()
        {
            CGRect bounds = View.Bounds;
            float w = (float)bounds.Width;
            float h = (float)bounds.Height;
            if (w <= 1f || h <= 1f) return;

            float opacity = Math.Clamp(layout.Opacity, 0.15f, 1.0f);
            for (int i = 0; i < Parts.Length; ++i)
            {
                (float x, float y, float r) = layout.Circle(Parts[i], w, h);
                discs[i].UpdateGeometry(x, y, r, opacity, layout.Floating);
            }
        }

        void HandleDiscPan(TouchPart part, DiscView disc, UIPanGestureRecognizer gesture)
        {
            CGRect bounds = View.Bounds;
            float w = (float)bounds.Width;
            float h = (float)bounds.Height;
            if (w <= 1f || h <= 1f) return;

            switch (gesture.State)
            {
                case UIGestureRecognizerState.Began:
                    SelectPart(part, animate: true);
                    discDragStart = disc.Center;
                    break;

                case UIGestureRecognizerState.Changed:
                    CGPoint delta = gesture.TranslationInView(View);
                    float nx = (float)(discDragStart.X + delta.X);
                    float ny = (float)(discDragStart.Y + delta.Y);
                    layout.Move(part, nx, ny, w, h);
                    ApplyLayout();
                    break;

                case UIGestureRecognizerState.Ended:
                case UIGestureRecognizerState.Cancelled:
                    if (gesture.State == UIGestureRecognizerState.Cancelled || layout.Crowded(part, w, h))
                        layout.Move(part, (float)discDragStart.X, (float)discDragStart.Y, w, h);
                    layout.Save();
                    ApplyLayout();
                    break;
            }
        }

        void HandlePanelPan(UIPanGestureRecognizer gesture)
        {
            CGRect bounds = View.Bounds;
            UIEdgeInsets safe = View.SafeAreaInsets;
            if (bounds.Width <= 1 || bounds.Height <= 1) return;

            switch (gesture.State)
            {
                case UIGestureRecognizerState.Began:
                    panelDragStart = panel.Center;
                    break;

                case UIGestureRecognizerState.Changed:
                    CGPoint delta = gesture.TranslationInView(View);
                    CGPoint target = new CGPoint(panelDragStart.X + delta.X, panelDragStart.Y + delta.Y);
                    CGPoint clamped = ClampPanelCenter(target, panel.Bounds.Size, bounds, safe);
                    panel.Center = clamped;
                    UpdatePanelCenterRatio(clamped, bounds, safe);
                    break;
            }
        }

        void LayoutPanel(CGRect bounds, UIEdgeInsets safe, bool keepRatio)
        {
            double availW = Math.Max(220, bounds.Width - safe.Left - safe.Right - 16);
            double availH = Math.Max(120, bounds.Height - safe.Top - safe.Bottom - 16);
            bool compact = availH < 360 || availW < 580;

            double pad = compact ? 8 : 12;
            double headerH = compact ? 38 : 42;
            double panelW = collapsed
                ? Math.Min(availW, compact ? 250 : 280)
                : Math.Min(availW, compact ? 320 : 376);

            double segH = compact ? 26 : 30;
            double rowH = compact ? 24 : 28;
            double gap = compact ? 5 : 8;
            double resetW = compact ? 64 : 74;

            double y = pad;
            partSelector.Frame = new CGRect(pad, y, panelW - pad * 2, segH);
            y += segH + gap;

            LayoutSliderRow(sizeSlider.Superview, pad, y, panelW - pad * 2, rowH);
            y += rowH + gap * 0.5;
            LayoutSliderRow(opacitySlider.Superview, pad, y, panelW - pad * 2, rowH);
            y += rowH + gap * 0.5;
            LayoutSliderRow(sensitivitySlider.Superview, pad, y, panelW - pad * 2, rowH);
            y += rowH + gap;

            stickModeControl.Frame = new CGRect(pad, y, panelW - pad * 2, segH);
            y += segH + gap;

            double handW = panelW - pad * 2 - resetW - gap;
            handednessControl.Frame = new CGRect(pad, y, Math.Max(120, handW), segH);
            resetButton.Frame = new CGRect(pad + Math.Max(120, handW) + gap, y, resetW, segH);
            y += segH + pad;

            double bodyH = y;
            double panelH = collapsed ? headerH : Math.Min(availH, headerH + bodyH);

            panelHeader.Frame = new CGRect(0, 0, panelW, headerH);
            panelBody.Frame = new CGRect(0, headerH, panelW, bodyH);

            // Header subviews
            UIView grip = panelHeader.ViewWithTag(100);
            if (grip != null)
                grip.Frame = new CGRect(panelW * 0.5 - 16, 5, 32, 3.5);

            double btnH = compact ? 24 : 28;
            double btnY = (headerH - btnH) * 0.5 + 2;
            double doneW = compact ? 54 : 60;
            double hideW = compact ? 48 : 54;
            doneButton.Frame = new CGRect(panelW - pad - doneW, btnY, doneW, btnH);
            collapseButton.Frame = new CGRect(doneButton.Frame.X - 6 - hideW, btnY, hideW, btnH);
            titleLabel.Frame = new CGRect(pad, btnY, Math.Max(40, collapseButton.Frame.X - pad - 6), btnH);

            CGPoint desired = keepRatio
                ? new CGPoint(
                    safe.Left + (bounds.Width - safe.Left - safe.Right) * panelCenterRatio.X,
                    safe.Top + (bounds.Height - safe.Top - safe.Bottom) * panelCenterRatio.Y)
                : new CGPoint(bounds.GetMidX(), safe.Top + panelH * 0.5 + (compact ? 6 : 16));

            CGSize panelSize = new CGSize(panelW, panelH);
            panel.Bounds = new CGRect(0, 0, panelW, panelH);
            CGPoint clamped = ClampPanelCenter(desired, panelSize, bounds, safe);
            panel.Center = clamped;
            UpdatePanelCenterRatio(clamped, bounds, safe);
        }

        static void LayoutSliderRow(UIView row, double x, double y, double w, double h)
        {
            row.Frame = new CGRect(x, y, w, h);
            double labelW = 54;
            double valueW = 46;
            double sliderX = labelW + 4;
            double sliderW = Math.Max(40, w - sliderX - valueW - 4);
            row.ViewWithTag(1).Frame = new CGRect(0, 0, labelW, h);
            row.ViewWithTag(3).Frame = new CGRect(sliderX, 0, sliderW, h);
            row.ViewWithTag(2).Frame = new CGRect(sliderX + sliderW + 4, 0, valueW, h);
        }

        static CGPoint ClampPanelCenter(CGPoint center, CGSize size, CGRect bounds, UIEdgeInsets safe)
        {
            double margin = 6;
            double minX = safe.Left + margin + size.Width * 0.5;
            double maxX = bounds.Width - safe.Right - margin - size.Width * 0.5;
            double minY = safe.Top + margin + size.Height * 0.5;
            double maxY = bounds.Height - safe.Bottom - margin - size.Height * 0.5;

            double x = minX <= maxX ? Math.Clamp(center.X, minX, maxX) : bounds.GetMidX();
            double y = minY <= maxY ? Math.Clamp(center.Y, minY, maxY) : bounds.GetMidY();
            return new CGPoint(x, y);
        }

        void UpdatePanelCenterRatio(CGPoint center, CGRect bounds, UIEdgeInsets safe)
        {
            double spanW = Math.Max(1, bounds.Width - safe.Left - safe.Right);
            double spanH = Math.Max(1, bounds.Height - safe.Top - safe.Bottom);
            panelCenterRatio = new CGPoint(
                Math.Clamp((center.X - safe.Left) / spanW, 0, 1),
                Math.Clamp((center.Y - safe.Top) / spanH, 0, 1));
        }

        sealed class DiscView : UIView
        {
            readonly TouchPart part;
            readonly UIView fill;
            readonly UIView knob;
            readonly UILabel label;
            readonly UIView selectionRing;
            bool isSelected;

            public DiscView(TouchPart part, string text)
            {
                this.part = part;
                ClipsToBounds = false;
                UserInteractionEnabled = true;

                fill = new UIView
                {
                    BackgroundColor = UIColor.Black.ColorWithAlpha(0.36f),
                    UserInteractionEnabled = false,
                    ClipsToBounds = true
                };
                fill.Layer.BorderColor = UIColor.FromWhiteAlpha(1f, 0.72f).CGColor;
                fill.Layer.BorderWidth = 1.6f;

                if (part == TouchPart.Move)
                {
                    knob = new UIView
                    {
                        BackgroundColor = UIColor.FromWhiteAlpha(1f, 0.22f),
                        UserInteractionEnabled = false
                    };
                    knob.Layer.BorderColor = UIColor.FromWhiteAlpha(1f, 0.48f).CGColor;
                    knob.Layer.BorderWidth = 1.0f;
                    fill.AddSubview(knob);
                }

                label = new UILabel
                {
                    Text = text,
                    TextAlignment = UITextAlignment.Center,
                    TextColor = UIColor.White,
                    AdjustsFontSizeToFitWidth = true,
                    MinimumScaleFactor = 0.6f,
                    UserInteractionEnabled = false
                };

                selectionRing = new UIView
                {
                    BackgroundColor = UIColor.Clear,
                    UserInteractionEnabled = false,
                    Alpha = 0f
                };
                selectionRing.Layer.BorderColor = AccentColor.CGColor;
                selectionRing.Layer.BorderWidth = 2.5f;

                AddSubview(fill);
                AddSubview(label);
                AddSubview(selectionRing);
            }

            public void UpdateGeometry(float x, float y, float r, float opacity, bool floating)
            {
                float d = Math.Max(20f, r * 2f);
                Center = new CGPoint(x, y);
                Bounds = new CGRect(0, 0, d, d);

                fill.Frame = Bounds;
                fill.Layer.CornerRadius = d * 0.5f;
                fill.Alpha = opacity;

                if (part == TouchPart.Move)
                {
                    fill.Layer.BorderColor = (floating
                        ? AccentColor.ColorWithAlpha(0.88f)
                        : UIColor.FromWhiteAlpha(1f, 0.72f)).CGColor;
                    if (knob != null)
                    {
                        float kd = d * 0.42f;
                        knob.Frame = new CGRect((d - kd) * 0.5f, (d - kd) * 0.5f, kd, kd);
                        knob.Layer.CornerRadius = kd * 0.5f;
                    }
                }

                float fontSize = Math.Clamp(r * (part == TouchPart.Pause ? 0.36f : 0.34f), 9f, 18f);
                label.Font = UIFont.SystemFontOfSize(fontSize, UIFontWeight.Semibold);
                label.Frame = new CGRect(4, 0, Math.Max(12, d - 8), d);
                label.Alpha = Math.Max(0.45f, opacity);

                float pad = 5f;
                selectionRing.Frame = new CGRect(-pad, -pad, d + pad * 2f, d + pad * 2f);
                selectionRing.Layer.CornerRadius = (d + pad * 2f) * 0.5f;
            }

            public void SetSelected(bool value, bool animate)
            {
                if (isSelected == value && animate) return;
                isSelected = value;

                Action apply = () =>
                {
                    selectionRing.Alpha = value ? 1f : 0f;
                    Transform = value ? CGAffineTransform.MakeScale(1.03f, 1.03f) : CGAffineTransform.MakeIdentity();
                };

                if (animate)
                    UIView.Animate(0.14, apply);
                else
                    apply();
            }
        }
    }
}
#endif
