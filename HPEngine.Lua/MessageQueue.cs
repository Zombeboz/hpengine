using System;
using System.Collections.Generic;

namespace HPEngine.Lua
{
    /// <summary>Messages waiting to be shown one at a time on one line.</summary>
    sealed class MessageQueue
    {
        /// <summary>How long a message is shown, and how long at least while others wait. The first is that of the engine's load notice.</summary>
        public const float Seconds = 6, SecondsIfOthersWait = 2;
        /// <summary>A mod may send one every tick, of any length. Beyond this many waiting ones the newest are dropped.</summary>
        public const int MaxWaiting = 20, MaxLength = 500;

        readonly Action<string> _log;
        readonly LinkedList<string> _waiting = new();
        float _shownFor;

        public MessageQueue(Action<string> log) => _log = log;

        public void Add(string text)
        {
            if (text.Length > MaxLength) text = text.Substring(0, char.IsHighSurrogate(text[MaxLength - 1]) ? MaxLength - 1 : MaxLength);
            foreach (string line in text.Split('\r', '\n'))
            {
                if (line.Trim() is not { Length: > 0 } shown) continue;
                if (_waiting.Count < MaxWaiting) _waiting.AddLast(shown);
                else _log($"[lua] message dropped, {MaxWaiting} are waiting: {shown}");
            }
        }

        /// <summary>To call every tick. Whether the next message may be shown now.</summary>
        public bool Due(float dt, bool showing)
        {
            _shownFor += dt;
            return _waiting.Count > 0 && (!showing || _shownFor >= SecondsIfOthersWait);
        }

        /// <summary>Takes the next message, or as many of its words as fit. The rest comes next.</summary>
        public string Next(Func<string, bool> fits)
        {
            string text = _waiting.First.Value;
            _waiting.RemoveFirst();
            _shownFor = 0;
            if (text.Length == 1 || fits(text)) return text;
            int low = 1, high = text.Length - 1;   // the longest part that fits, one character at least
            while (low < high)
            {
                int middle = (low + high + 1) / 2;
                if (fits(text.Substring(0, middle))) low = middle;
                else high = middle - 1;
            }
            int space = text.LastIndexOf(' ', low);
            int end = space > 0 ? space : low;
            _waiting.AddFirst(text.Substring(end).TrimStart());
            return text.Substring(0, end);
        }
    }
}
