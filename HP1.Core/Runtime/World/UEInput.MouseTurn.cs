// NOT ORIGINAL (author 2026-12-30, option 3; DECISIONS "HP1's mouse turn"; the override is UEPortScriptOverrides.MouseTurnCeiling):
// which part of HP1's turn this tick is the mouse's. The pad's right stick is the same MouseX axis event as the mouse, so it is
// told apart here, where the pad's poll sends it (PollGamepad); the turn keys arrive in aBaseX / aTurn. A phone's camera finger is
// the mouse (the frontend sends it as mouse counts).
using System;

namespace HP1.UEScript
{
    public sealed partial class UEInput
    {
        bool _padAxis;                    // PollGamepad's own MouseX event is being sent
        float _axisMouse, _axisPad;       // what each added to aMouseX since the last read
        float _mouseOfAxis;               // the mouse's part of the last nonzero aMouseX: PlayerInput's smoothing repeats that motion in ticks with none
        float _keyTurn;                   // the turn keys' part of the tick's axes, before PlayerInput
        // 0 .. 1: the mouse's part of aTurn as PlayerInput left it. Exactly 0 with no mouse in it, exactly 1 with nothing else.
        internal float MouseTurnShare { get; private set; }

        void CountTurnAxis(float added)
        {
            if (_padAxis) _axisPad += added; else _axisMouse += added;
        }

        // The end of ViewportReadInput, before PlayerInput (the paused reads too: their motion is spent there).
        void ReadTurnParts(UEObject pawn)
        {
            float all = Math.Abs(_axisMouse) + Math.Abs(_axisPad);
            if (all != 0f) _mouseOfAxis = Math.Abs(_axisMouse) / all;
            _axisMouse = _axisPad = 0f;
            _keyTurn = pawn.GetF("aTurn") + (UEInterpreter.ToInt(pawn.GetProp("bStrafe")) == 0 ? pawn.GetF("aBaseX") : 0f);
        }

        // Right after PlayerInput: aTurn = (aTurn + aBaseX) x FOVScale + the smoothed aMouseX (PlayerPawn.PlayerInput; 0.01111 its own).
        internal void NoteMouseTurn(UEObject pawn)
        {
            if (UEGameProfile.Current.Game != UEEdition.Game.HP1) return;
            MouseTurnShare = 0f;
            if (_mouseOfAxis == 0f || pawn.GetF("SmoothMouseX") == 0f) return;
            float keys = _keyTurn * (pawn.GetF("DesiredFOV") * 0.01111f), axis = Math.Abs(pawn.GetF("aTurn") - keys);
            if (axis != 0f) MouseTurnShare = _mouseOfAxis * (axis / (axis + Math.Abs(keys)));
        }
    }
}
