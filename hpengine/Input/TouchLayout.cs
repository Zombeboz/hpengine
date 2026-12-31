using System;
using System.Linq;
using System.Globalization;

namespace HPEngine.Input;

// The first four are the parts of the old saved layout; Skip and HP2's three duel spells (Attack, Second, Shield, in the
// duel's order) came with the editor (TouchEditor.cs) and follow Menu, Jump and Cast until the player sets them. Lesson is
// HP2's spell lesson's cross of four arrows, one control: until the player moves it, it stands where the stick stands
// (also a stick the player moved; author 2026-12-30), and its size and opacity follow the stick's until set. Once moved it
// has a place of its own: moving the stick no longer moves it, and moving it never moves the stick.
internal enum TouchPart { Move, Jump, Cast, Pause, Skip, Attack, Second, Shield, Lesson }

// Positions use screen fractions. An untouched control stands at its default place, in units of screen height, on any
// aspect ratio. The stick and the action buttons (author 2026-12-31, DECISIONS "Touch: default places of the stick and the
// buttons"; NOT ORIGINAL): from the PHYSICAL edges, moved inward by a third of the side's safe-area inset (SafeInsets), as
// the Delta emulator's standard skin places its pad on an iPhone with a notch; the rim at least DefaultFloor from the
// physical edge. The Linux / Steam Deck touch mode keeps the places it had (TouchControls.LinuxEnabled).
//
// Menu (Pause) and Skip (author 2026-12-29, DECISIONS "Touch: Menu top right, Skip below it"): the default place of Menu
// is the TOP RIGHT corner, inside the device's safe area (SafeInsets) and clear of the screen's rounded corner (iOS reports
// no top inset in landscape, yet the corner is rounded), and Skip sits directly below it. Top left is where
// HP1 and HP2 draw the health bolt. They do NOT mirror for a left-handed layout: both hands keep them top right (the
// stick and the action buttons mirror). A saved layout stores -1 for a control the player never moved, so an untouched
// Menu follows this default; a Menu the player moved keeps the place they chose (also if that place is the old top left:
// a place dragged there cannot be told from the old default kept on purpose, and it is the player's).
internal sealed class TouchLayout
{
    // -1: never set by the player. X, Y: the part's default place; Scale (the parts that follow another) and Opacity:
    // the followed part's (Parent), for the old four the layout's Opacity.
    readonly (float X, float Y, float Scale, float Opacity)[] parts = new (float, float, float, float)[PartCount];
    readonly Action<string> persist;
    float opacity, sensitivity;
    const int PartCount = 9, EditorParts = 8, OldParts = 4;
    // The saved text: opacity, camera speed, floating, left-handed, x,y,scale of the old four parts (the 16 fields of every
    // layout saved before the editor), then x,y,scale of the others and every part's own opacity. A layout of the editor
    // before the lesson's cross has 36 fields (eight parts).
    const int OldFields = 4 + OldParts * 3, EditorFields = 4 + EditorParts * 4, Fields = 4 + PartCount * 4;
    // The lesson's cross: an arrow's radius of its arm (the stick's radius at the cross's size), by eye (NOT ORIGINAL).
    internal const float ArrowSize = .55f;
    public float Opacity { get => opacity; set => opacity = Math.Clamp(value, .15f, 1); }
    public float Sensitivity { get => sensitivity; set => sensitivity = Math.Clamp(value, .25f, 3); }
    public bool Floating { get; set; }
    public bool LeftHanded { get; private set; }
    // The device's safe-area insets as fractions of the surface (left and right of its width, top and bottom of its
    // height): rounded corners, the camera cut-out, the home bar. The frontend sets it from SDL_GetWindowSafeArea
    // (TouchControls.ReadSafeArea; the editor from the start screen's); zero where the window has none. Used by the
    // default places, and passed to Core as the side insets (HPEngineProgram.PrepareStep: HP2's HUD).
    internal static (float Left, float Top, float Right, float Bottom) SafeInsets;
    // The gap between Menu and Skip, of the screen's height (by eye, NOT ORIGINAL).
    const float SkipGap = .02f;
    // Menu's default centre from the right inset and from the top inset, of the screen's height: the place it had before
    // 2026-12-29's move to .11 / .13 (the author asked for that move while the old editor showed Menu elsewhere than the
    // game; with one placement for both he asked for it back near the edge the same day; by eye, NOT ORIGINAL).
    const float MenuFromRight = .07f, MenuFromTop = .07f;
    // The default centres of the stick, Jump and Cast from the physical side edge and bottom edge, of the screen's height
    // (the stick from the left, the two buttons from the right; mirrored for a left-handed layout). The side distances and
    // the stick's and Cast's heights are the ones the controls always had; Jump's height (it was .15, in the corner: author
    // 2026-12-31 "too close to the edge") is the upper button's of the Delta emulator's standard landscape skin
    // (rileytestut/GBADeltaCore, Controller Skin/info.json: A 52 / 110 of 375 points from the right / bottom edge, B 128 /
    // 52, the pad 96 / 96, that is .14 / .29, .34 / .14 and .25 / .25). NOT ORIGINAL.
    const float MoveFromSide = .22f, MoveFromBottom = .24f, JumpFromSide = .14f, JumpFromBottom = .29f, CastFromSide = .34f, CastFromBottom = .13f;
    // The share of the side's safe-area inset the three move inward by: the same skin for an iPhone with a notch (inset 44
    // points) stands 14 (the pad) and 16 points (the buttons) farther from the side edge, and no higher.
    const float InsetShare = 1 / 3f;
    // The least gap between a default control's rim and the physical edge, of the screen's height: for a control made
    // larger. Not Menu's and Skip's (their places are older).
    const float DefaultFloor = .04f;

    // The parts on the screen together: on foot and on the broom the same; in HP2's duel Jump and Cast give way to the three.
    internal static readonly TouchPart[] PlayParts = [TouchPart.Move, TouchPart.Jump, TouchPart.Cast, TouchPart.Pause, TouchPart.Skip];
    internal static readonly TouchPart[] DuelParts = [TouchPart.Move, TouchPart.Attack, TouchPart.Second, TouchPart.Shield, TouchPart.Pause, TouchPart.Skip];
    internal static readonly TouchPart[] LessonParts = [TouchPart.Lesson, TouchPart.Pause];

    // HP2's duel: how far inward of its default place the stick stands, of the screen's height, clear of the game's own
    // pictures on its side of the screen (the spell selector's column, the wand). TouchControls.AppendOverlay sets it once a
    // duel from that frame's HUD and UpdateContext clears it when the duel is over; the editor shows the place without it.
    // NOT ORIGINAL (author 2026-12-31).
    internal static float DuelStickAside;

    // The player has placed neither the part nor the one its place is derived from.
    internal bool AtDefault(TouchPart part) => parts[(int)part].X < 0 && part switch
    {
        TouchPart.Second => AtDefault(TouchPart.Jump) && AtDefault(TouchPart.Cast),
        _ => Parent(part) == part || AtDefault(Parent(part)),
    };

    static TouchPart Parent(TouchPart part) => part switch
    {
        TouchPart.Skip => TouchPart.Pause,
        TouchPart.Attack => TouchPart.Jump,
        TouchPart.Second or TouchPart.Shield => TouchPart.Cast,
        TouchPart.Lesson => TouchPart.Move,
        _ => part,
    };

    public TouchLayout(string saved = null, Action<string> persist = null)
    {
        this.persist = persist;
        Reset(false);
        if (saved == null) return;
        var fields = saved.Split(',');
        if (fields.Length is not (OldFields or EditorFields or Fields)) return;
        var v = new float[fields.Length];
        for (int i = 0; i < fields.Length; ++i)
            if (!float.TryParse(fields[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !float.IsFinite(v[i])) return;
        Opacity = v[0];
        Sensitivity = v[1];
        Floating = v[2] != 0;
        LeftHanded = v[3] != 0;
        int count = v.Length == OldFields ? OldParts : (v.Length - 4) / 4;
        for (int i = 0; i < count; i++)
        {
            int j = 4 + i * 3;
            float scale = i >= OldParts && v[j + 2] < 0 ? -1 : Math.Clamp(v[j + 2], .65f, 1.6f);
            float own = v.Length != OldFields && v[4 + count * 3 + i] >= 0 ? Math.Clamp(v[4 + count * 3 + i], .15f, 1) : -1;
            parts[i] = (v[j], v[j + 1], scale, own);
        }
    }

    public void Save()
    {
        if (persist == null) return;
        float[] values = [Opacity, Sensitivity, Floating ? 1 : 0, LeftHanded ? 1 : 0,
            .. parts.SelectMany(p => new[] { p.X, p.Y, p.Scale }), .. parts.Select(p => p.Opacity)];
        persist(string.Join(",", Array.ConvertAll(values, x => x.ToString("R", CultureInfo.InvariantCulture))));
    }

    public void Reset(bool leftHanded)
    {
        LeftHanded = leftHanded;
        Floating = true;
        Opacity = .7f;
        Sensitivity = 1;
        for (int i = 0; i < parts.Length; i++) parts[i] = (-1, -1, i < OldParts ? 1 : -1, -1);
    }

    public void Mirror()
    {
        LeftHanded = !LeftHanded;
        for (int i = 0; i < parts.Length; ++i)
            if (parts[i].X >= 0 && (TouchPart)i is not (TouchPart.Pause or TouchPart.Skip)) parts[i].X = 1 - parts[i].X;   // Menu and Skip stay where they are in both hands
    }

    // The part is too close to another one of those shown with it (the editor's red ring).
    public bool Crowded(TouchPart part, float width, float height, TouchPart[] shown = null)
    {
        var a = Circle(part, width, height);
        foreach (var other in shown ?? PlayParts)
        {
            if (other == part) continue;
            var b = Circle(other, width, height);
            float dx = a.X - b.X, dy = a.Y - b.Y;
            float minimum = Math.Max(a.R + b.R, 1.25f * Math.Max(a.R, b.R));
            if (dx * dx + dy * dy < minimum * minimum) return true;
        }
        return false;
    }

    public float Scale(TouchPart part) => parts[(int)part].Scale is >= 0 and var own ? own : Scale(Parent(part));
    public void SetScale(TouchPart part, float value) => parts[(int)part].Scale = Math.Clamp(value, .65f, 1.6f);
    public float OpacityOf(TouchPart part) => parts[(int)part].Opacity is >= 0 and var own ? own : Parent(part) == part ? Opacity : OpacityOf(Parent(part));
    public void SetOpacity(TouchPart part, float value) => parts[(int)part].Opacity = Math.Clamp(value, .15f, 1);

    public void Move(TouchPart part, float x, float y, float width, float height)
    {
        if (width <= 0 || height <= 0) return;
        var p = parts[(int)part];
        parts[(int)part] = (Math.Clamp(x / width, 0, 1), Math.Clamp(y / height, 0, 1), p.Scale, p.Opacity);
    }

    public (float X, float Y, float R) Circle(TouchPart part, float width, float height)
    {
        float scale = Scale(part), x, y, r;
        bool linux = TouchControls.LinuxEnabled;   // the accepted bottom-anchored places of the physical edges
        switch (part)
        {
            case TouchPart.Move: (x, y) = linux ? (.22f * height, height - .24f * height) : FromCorner(LeftHanded, MoveFromSide, MoveFromBottom, width, height); r = .12f; if (!linux) x += (LeftHanded ? -1 : 1) * DuelStickAside * height; break;
            case TouchPart.Jump: (x, y) = linux ? (width - .14f * height, height - .15f * height) : FromCorner(!LeftHanded, JumpFromSide, JumpFromBottom, width, height); r = .085f; break;
            case TouchPart.Cast: (x, y) = linux ? (width - .34f * height, height - .13f * height) : FromCorner(!LeftHanded, CastFromSide, CastFromBottom, width, height); r = .075f; break;
            case TouchPart.Pause: (x, y, r) = (width - SafeInsets.Right * width - MenuFromRight * height, SafeInsets.Top * height + MenuFromTop * height, .045f); break;
            // Skip: Menu's column, directly below it; above it when Menu was moved to the bottom of the screen.
            case TouchPart.Skip:
                {
                    var m = Circle(TouchPart.Pause, width, height);
                    r = .045f;
                    float own = r * height * scale, below = m.Y + m.R + SkipGap * height + own;
                    (x, y) = (m.X, below + own <= height - SafeInsets.Bottom * height ? below : m.Y - m.R - SkipGap * height - own);
                    break;
                }
            // the duel's attack in Jump's place, the shield in Cast's, the second spell above and between the two (one and a
            // half of Cast's radius clear of the higher of them; by eye, NOT ORIGINAL)
            case TouchPart.Attack: { var j = Circle(TouchPart.Jump, width, height); (x, y, r) = (j.X, j.Y, .085f); break; }
            case TouchPart.Shield: { var c = Circle(TouchPart.Cast, width, height); (x, y, r) = (c.X, c.Y, .075f); break; }
            // the cross as one circle: where the stick stands; its arm (the stick's radius) and an arrow beyond it
            case TouchPart.Lesson: { var m = Circle(TouchPart.Move, width, height); (x, y, r) = (m.X, m.Y, .12f * (1 + ArrowSize)); break; }
            default:
                {
                    var j = Circle(TouchPart.Jump, width, height); var c = Circle(TouchPart.Cast, width, height);
                    float above = MathF.Min(j.Y - j.R, c.Y - c.R) - c.R * 1.5f;
                    // a layout that keeps the two at the top of the screen: below them instead
                    (x, y, r) = ((j.X + c.X) / 2, above - c.R >= 0 ? above : MathF.Max(j.Y + j.R, c.Y + c.R) + c.R * 1.5f, .075f);
                    break;
                }
        }
        var saved = parts[(int)part];
        // the derived places (Skip, the duel's) follow parts that are mirrored or not already
        if (linux && LeftHanded && part is TouchPart.Move or TouchPart.Jump or TouchPart.Cast) x = width - x;
        if (saved.X >= 0) (x, y) = (saved.X * width, saved.Y * height);
        float radius = r * height * scale;
        float margin = radius + .015f * height;
        // A default of Menu and Skip stays inside the safe area; one of the stick and the buttons DefaultFloor from the
        // physical edge; a place the player chose only on the screen. The lesson's whole cross stays inside the safe area
        // wherever it is.
        bool atDefault = !linux && AtDefault(part), menu = part is TouchPart.Pause or TouchPart.Skip;
        var (left, top, right, bottom) = atDefault && menu || part == TouchPart.Lesson ? SafeInsets : default;
        float floor = atDefault && !menu ? radius + DefaultFloor * height : 0;
        float Least(float inset) => Math.Max(inset + margin, floor);
        float x0 = Least(left * width), y0 = Least(top * height);
        return (Math.Clamp(x, x0, Math.Max(x0, width - Least(right * width))),
                Math.Clamp(y, y0, Math.Max(y0, height - Least(bottom * height))), radius);
    }

    // A default centre: `side` of the screen's height from the right or left edge plus InsetShare of that side's inset,
    // `up` from the bottom edge.
    static (float X, float Y) FromCorner(bool right, float side, float up, float width, float height)
    {
        float x = (right ? SafeInsets.Right : SafeInsets.Left) * width * InsetShare + side * height;
        return (right ? width - x : x, height - up * height);
    }

    public bool IsMovement(float x, float y, float width, float height)
    {
        var stick = Circle(TouchPart.Move, width, height);
        float dx = x - stick.X, dy = y - stick.Y;
        if (dx * dx + dy * dy <= 1.5625f * stick.R * stick.R) return true;
        if (!Floating) return false;
        return stick.X > width / 2 ? x > width * .6f : x < width * .4f;
    }
}
