// NOT ORIGINAL (touch controls, author 2026-12-29, DECISIONS "Touch: three duel spell buttons"): HP2's duel on a touch
// screen. Each of the three on-screen buttons is one spell: a touch picks that spell and casts it (hold = charge, lift =
// fire; the Expelliarmus button is the shield in one tap). This class turns "which button is touched" into what a pad
// player would press, in the order the script needs, one step per pad read (one per game tick):
//
//   pick     the spell's pick key (the pad defaults' d-pad Left / Down / Right = Button bDuelRictusempra / Mimblewimble /
//            Expelliarmus) until Core's frame shows it picked (WorldFrame.DuelSpell). hgame.harry.PlayerInput reads the
//            pick keys only while the wand's ChargingLevel() is 0, so AltFire is never sent with or before the pick.
//   press    AltFire (the pad's X) until the frame shows the aim the script casts from on release (WorldFrame.DuelAiming):
//            a short tap is not lost to the previous cast's animation, where a release casts nothing.
//   hold     AltFire while the finger rests (the spell charges).
//   release  nothing for one read (the spell fires; Expelliarmus' cast animation is the shield).
//
// A touch on another button while one is held or in progress: the current one is released first (it fires, as a pad
// player would have to), then the new one is picked and cast. Only the newest touch waits; an older waiting one is dropped.
// A lifted finger always ends in a release. A pick or a press the game does not take within GiveUpReads (the player is
// stunned, the duel ended) is dropped, so nothing stays pressed. It writes nothing but pad buttons; it has no SDL in it
// (the headless duel probe runs this same class against the shipped bytecode).
using HP1.UEScript;

namespace HPEngine.Input
{
    internal sealed class TouchDuel
    {
        // Reads a pick or a press waits for the game before it is dropped (2 s of 60 Hz ticks; by eye, NOT ORIGINAL).
        internal const int GiveUpReads = 120;
        internal enum Phase { Idle, Pick, Press, Hold, Release }
        internal Phase Now { get; private set; }
        internal int Spell { get; private set; } = -1;   // the spell in progress, -1 none
        bool _held;                                       // its finger still rests
        int _next = -1; bool _nextHeld;                   // the newest touch, waiting for the release of the one in progress
        int _reads;

        static int PickButton(int spell) => spell == 0 ? UEInput.PadDPadLeft : spell == 1 ? UEInput.PadDPadDown : UEInput.PadDPadRight;

        internal void Touch(int spell) { _next = spell; _nextHeld = true; }
        internal void Lift(int spell)
        {
            if (_next == spell) _nextHeld = false;
            if (Spell == spell) _held = false;
        }
        internal bool Held(int spell) => (Spell == spell && _held) || (_next == spell && _nextHeld);
        internal void Reset() { Now = Phase.Idle; Spell = _next = -1; _held = _nextHeld = false; _reads = 0; }

        // One pad read. picked / aiming: the frame's DuelSpell / DuelAiming. The pad buttons to hold for this read.
        internal uint Step(int picked, bool aiming)
        {
            if (Now == Phase.Release) { Now = Phase.Idle; Spell = -1; return 0; }   // the one read with nothing held
            if (Now == Phase.Idle)
            {
                if (_next < 0) return 0;
                Spell = _next; _held = _nextHeld; _next = -1; _reads = 0;
                Now = Phase.Pick;
            }
            if (Now == Phase.Pick)
            {
                if (picked != Spell)
                {
                    if (++_reads > GiveUpReads) { Now = Phase.Idle; Spell = -1; return 0; }
                    return 1u << PickButton(Spell);
                }
                Now = Phase.Press; _reads = 0;
                return 0;   // the pick key is up for one read before AltFire goes down
            }
            if (Now == Phase.Press)
            {
                if (aiming && _reads > 0) Now = Phase.Hold;   // AltFire went down at least once for this spell
                else if (++_reads > GiveUpReads) { Now = Phase.Release; return 0; }
                else return 1u << UEInput.PadWest;
            }
            // Hold: until the finger lifts or another button is touched
            if (!_held || _next >= 0) { Now = Phase.Release; return 0; }
            return 1u << UEInput.PadWest;
        }
    }
}
