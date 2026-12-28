using HPEngine.Input;
using HPEngine.Hud;
using HP1.UEScript;
using SDL;
using static HPEngine.Input.TouchPart;

static void Check(bool ok, string why)
{
    if (!ok) throw new Exception(why);
}

string saved = null;
var layout = new TouchLayout(null, text => saved = text);
foreach (var (w,h) in new[] { (844,390), (1194,834), (1024,768), (667,375) })
{
    layout.Reset(false);
    var right = layout.Circle(Jump, w, h);
    layout.Reset(true);
    Check(Math.Abs(right.X + layout.Circle(Jump,w,h).X - w) < .001, "mirror");
    Check(layout.IsMovement(w*.85f,h*.7f,w,h) && !layout.IsMovement(w*.2f,h*.7f,w,h), "handedness");
    foreach (var part in Enum.GetValues<TouchPart>())
    {
        layout.SetScale(part, 1.6f);
        layout.Move(part, -50, h+50, w, h);
        var (x,y,r) = layout.Circle(part,w,h);
        Check(x >= r && y+r <= h, "edge clamp");
    }
}
layout.Reset(false);
layout.Move(Jump, 500, 150, 1000, 500);
layout.SetScale(Jump, 1.3f);
layout.Floating = false;
layout.Opacity = .45f;
layout.Sensitivity = 2;
layout.Mirror();
Check(layout.LeftHanded && layout.Circle(Cast,1000,500).X < 500, "swapped sides");
layout.Mirror();
var overlap = new TouchLayout();
var cast = overlap.Circle(Cast,1000,500);
overlap.Move(Jump,cast.X,cast.Y,1000,500);
Check(overlap.Crowded(Jump,1000,500) && !layout.Crowded(Jump,1000,500), "overlap detection");
layout.Save();
layout = new TouchLayout(saved);
Check(layout.Circle(Jump,2000,1000) is (1000,300, _), "relative coordinates");
Check(layout.Scale(Jump)==1.3f && layout.Opacity==.45f && !layout.Floating && layout.Sensitivity==2,"roundtrip");
Check(new TouchLayout("bad").Floating, "invalid settings");

TouchControls.Layout = layout;
TouchControls.LinuxEnabled = true; // exercise SDL finger events on the host without an iOS window
TouchControls.UpdateContext(1000,500,false,true);
static void Finger(SDL_EventType type, float x, float y)
{
    SDL_Event ev = default;
    ev.type = (uint)type;
    ev.tfinger.x = x;
    ev.tfinger.y = y;
    TouchControls.Feed(ev, () => false);
}
static UEInput.GamepadState Read()
{
    UEInput.GamepadState state = default;
    TouchControls.MergeGamepad(false, ref state);
    return state;
}
Finger(SDL_EventType.SDL_EVENT_FINGER_DOWN,.5f,.3f);
Check((Read().Buttons & (1u<<UEInput.PadSouth)) != 0, "moved jump");
var quads = new List<HudQuad>();
TouchControls.AppendOverlay(quads,1000,500,false,true);
Check(quads.Any(q=>Math.Abs(q.X0+q.X1-1000)<.01 && Math.Abs(q.Y0+q.Y1-300)<.01 && Math.Abs(q.A-.6f*.45f/.7f)<.001),"rendered hit target and opacity");
Finger(SDL_EventType.SDL_EVENT_FINGER_UP,.5f,.3f);
Finger(SDL_EventType.SDL_EVENT_FINGER_DOWN,.14f,.76f);
Check(Read().LeftX is > 16000 and < 17000, "fixed origin");
Finger(SDL_EventType.SDL_EVENT_FINGER_UP,.14f,.76f);
layout.Floating=true;
Finger(SDL_EventType.SDL_EVENT_FINGER_DOWN,.14f,.76f);
Check(Read().LeftX==0,"floating origin");
// Tethered floating stick: dragging far right pulls origin along so a slight pullback reverses immediately.
Finger(SDL_EventType.SDL_EVENT_FINGER_MOTION,.40f,.76f);
Check(Read().LeftX > 32000, "tethered stick full deflection");
Finger(SDL_EventType.SDL_EVENT_FINGER_MOTION,.35f,.76f);
Check(Read().LeftX > 0 && Read().LeftX < 10000, "tethered stick quick pullback");
Finger(SDL_EventType.SDL_EVENT_FINGER_UP,.35f,.76f);

float lookDx = 0, lookDy = 0;
TouchControls.MouseMotion = (dx, dy) => { lookDx += dx; lookDy += dy; };
Finger(SDL_EventType.SDL_EVENT_FINGER_DOWN,.7f,.5f);
Finger(SDL_EventType.SDL_EVENT_FINGER_MOTION,.715f,.5f);
Check(lookDx > 0 && Read().RightX == 0, "direct touch-drag camera");
Check((Read().Buttons & (1u<<UEInput.PadWest)) == 0, "look finger never auto-casts");
var discs = new List<TouchControls.OverlayDisc>();
TouchControls.CollectOverlay(discs, 1000, 500, false, true);
var playQuads = new List<HudQuad>();
TouchControls.AppendOverlay(playQuads, 1000, 500, false, true);
Check(discs.Count == playQuads.Count && discs.Count == 4, "shared overlay discs match quads in play");
Finger(SDL_EventType.SDL_EVENT_FINGER_UP,.715f,.5f);

// Dragging on Cast button steers camera while keeping Cast held.
lookDx = 0; lookDy = 0;
var castBtn = layout.Circle(Cast, 1000, 500);
Finger(SDL_EventType.SDL_EVENT_FINGER_DOWN, castBtn.X / 1000f, castBtn.Y / 500f);
Finger(SDL_EventType.SDL_EVENT_FINGER_MOTION, (castBtn.X + 20f) / 1000f, castBtn.Y / 500f);
Check((Read().Buttons & (1u<<UEInput.PadWest)) != 0 && lookDx > 0, "drag-to-look while holding Cast");
Finger(SDL_EventType.SDL_EVENT_FINGER_UP, (castBtn.X + 20f) / 1000f, castBtn.Y / 500f);

TouchControls.CollectOverlay(discs, 1000, 500, false, false);
Check(discs.Count == 1, "menu overlay shows only pause disc");
Console.WriteLine("Touch layout tests passed");
