using System;
using System.Text;

namespace HP1.UEScript
{
    // NOT ORIGINAL (Lua): what the player types, taken from the keyboard before any script of the game sees it. Game scripts, and so mods, can change
    // the text of the console, the keys and the moment a line runs. Through this a console word can make sure that a line is the player's own.
    public sealed class UETypedLine
    {
        const int MaxLength = 300;

        readonly StringBuilder _text = new();
        bool _entering;
        /// <summary>The console was just opened: what its key itself types is not part of the line.</summary>
        bool _opened;

        /// <summary>Gets each line as it was typed, when Enter arrives, before the game does.</summary>
        public Action<string> LineEntered;

        /// <summary>A character as the system gives it. Only the Backspace of the control characters means something here.</summary>
        public void Char(int ch)
        {
            if (_opened) return;
            if (ch == '\b') _text.Length = Math.Max(0, _text.Length - 1);
            else if (ch >= ' ') _text.Append((char)ch);
            if (_text.Length > MaxLength) _text.Remove(0, 1);
        }

        /// <summary>To call before a key press goes to the game. shortcut: Ctrl is down, without Alt. opens: it is the console's key, as the game has it.</summary>
        public void KeyDown(string key, bool shortcut, bool opens = false)
        {
            _entering = key == "Enter";
            // Tilde, the usual key, always: a line then begins there, whatever the game does with it.
            _opened = opens || key == "Tilde";
            // These can change, bring back or leave the line: what was typed before does not count then.
            if (_opened || shortcut && key.Length == 1 || key is "Escape" or "Tab" or "Left" or "Right" or "Up" or "Down" or "Home" or "End" or "PageUp" or "PageDown" or "Insert" or "Delete"
                or "LeftMouse" or "RightMouse" or "MiddleMouse") Clear();
            if (_entering) LineEntered?.Invoke(_text.ToString().Trim());
        }

        /// <summary>To call when the game has dealt with it.</summary>
        public void KeyDone()
        {
            if (_entering) Clear();
            _entering = false;
        }

        public void Clear() => _text.Clear();

        /// <summary>
        /// While the press of Enter is being dealt with: if this line is all that was typed since the console was opened, or since the line before, the line as
        /// it was typed. Else null. The game gets only the low byte of a character, and drops it if that is a control character.
        /// </summary>
        public string Entered(string line)
        {
            line = line.Trim();
            string typed = _text.ToString().Trim();
            if (!_entering || line.Length == 0) return null;
            int start = typed.Length;
            for (int left = line.Length; left > 0;)
            {
                if (--start < 0) return null;
                char seen = (char)(byte)typed[start];
                if (seen == line[left - 1]) left--;
                else if (!char.IsControl(seen)) return null;
            }
            while (start > 0 && char.IsControl((char)(byte)typed[start - 1])) start--;
            return start == 0 ? typed : null;
        }
    }
}
