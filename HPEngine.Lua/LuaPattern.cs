using System;
using global::Lua;

namespace HPEngine.Lua
{
    /// <summary>
    /// Lua 5.2 pattern matching (after lstrlib.c). The library's own matcher cannot be interrupted, and a short pattern can backtrack
    /// for hours; this one calls check every few thousand steps. Character classes are ASCII, as in the C locale.
    /// </summary>
    sealed class LuaPattern
    {
        const char Escape = '%';
        const int MaxCaptures = 32, MaxDepth = 200, StepsPerCheck = 4096;
        const int Unclosed = -1, Position = -2;

        readonly LuaState _state;
        readonly string _s, _p;
        readonly Action _check;
        readonly int[] _start = new int[MaxCaptures], _length = new int[MaxCaptures];
        int _level, _depth, _steps;

        public LuaPattern(LuaState state, string subject, string pattern, Action check) { _state = state; _s = subject; _p = pattern; _check = check; }

        /// <summary>Matches the pattern, from index p of it, at exactly this place. Returns the end of the match or -1.</summary>
        public int MatchAt(int s, int p = 0)
        {
            _level = 0;
            _depth = 0;
            return Match(s, p);
        }

        /// <summary>Captures of the last match; the whole match if the pattern has none and wholeIfNone is set.</summary>
        public LuaValue[] Captures(int start, int end, bool wholeIfNone)
        {
            var result = new LuaValue[_level == 0 && wholeIfNone ? 1 : _level];
            for (int i = 0; i < result.Length; i++) result[i] = Capture(i, start, end);
            return result;
        }

        public LuaValue Capture(int i, int start, int end)
        {
            if (i >= _level) return i == 0 ? _s.Substring(start, end - start) : throw Error("invalid capture index");
            if (_length[i] == Unclosed) throw Error("unfinished capture");
            return _length[i] == Position ? _start[i] + 1 : _s.Substring(_start[i], _length[i]);
        }

        public LuaRuntimeException Error(string message) => new(_state, message, 1);

        void Step(int n = 1)
        {
            if ((_steps += n) < StepsPerCheck) return;
            _steps = 0;
            _check();
        }

        /// <summary>Finds text without pattern characters. Unlike string.IndexOf this can be interrupted.</summary>
        public int FindPlain(int from)
        {
            if (_p.Length == 0) return from;
            for (int s = from; s <= _s.Length - _p.Length; s++)
            {
                // Skip to the next possible start in one go, a bounded stretch at a time.
                int stretch = Math.Min(_s.Length - _p.Length + 1 - s, StepsPerCheck * 16), skip = _s.AsSpan(s, stretch).IndexOf(_p[0]);
                Step(1 + (skip < 0 ? stretch : skip) / 16);
                if (skip < 0) { s += stretch - 1; continue; }
                s += skip;
                Step(1 + _p.Length / 16);
                if (_s.AsSpan(s, _p.Length).SequenceEqual(_p)) return s;
            }
            return -1;
        }

        int Match(int s, int p)
        {
            if (++_depth > MaxDepth) throw Error("pattern too complex");
            try
            {
                while (p < _p.Length)
                {
                    Step();
                    switch (_p[p])
                    {
                        case '(':
                            bool position = p + 1 < _p.Length && _p[p + 1] == ')';
                            if (_level >= MaxCaptures) throw Error("too many captures");
                            _start[_level] = s;
                            _length[_level++] = position ? Position : Unclosed;
                            int opened = Match(s, p + (position ? 2 : 1));
                            if (opened < 0) _level--;
                            return opened;
                        case ')':
                            int open = _level - 1;
                            while (open >= 0 && _length[open] != Unclosed) open--;
                            if (open < 0) throw Error("invalid pattern capture");
                            _length[open] = s - _start[open];
                            int closed = Match(s, p + 1);
                            if (closed < 0) _length[open] = Unclosed;
                            return closed;
                        case '$' when p + 1 == _p.Length:
                            return s == _s.Length ? s : -1;
                        case Escape when p + 1 < _p.Length && _p[p + 1] == 'b':
                            s = MatchBalance(s, p + 2);
                            if (s < 0) return -1;
                            p += 4;
                            continue;
                        case Escape when p + 1 < _p.Length && _p[p + 1] == 'f':
                            p += 2;
                            if (p >= _p.Length || _p[p] != '[') throw Error("missing '[' after '%f' in pattern");
                            int setEnd = ClassEnd(p);
                            char before = s == 0 ? '\0' : _s[s - 1], here = s < _s.Length ? _s[s] : '\0';
                            if (MatchSet(before, p, setEnd - 1) || !MatchSet(here, p, setEnd - 1)) return -1;
                            p = setEnd;
                            continue;
                        case Escape when p + 1 < _p.Length && char.IsAsciiDigit(_p[p + 1]):
                            s = MatchBackReference(s, _p[p + 1]);
                            if (s < 0) return -1;
                            p += 2;
                            continue;
                    }
                    int end = ClassEnd(p);
                    char suffix = end < _p.Length ? _p[end] : '\0';
                    switch (suffix)
                    {
                        case '?':
                            if (MatchSingle(s, p, end))
                            {
                                int taken = Match(s + 1, end + 1);
                                if (taken >= 0) return taken;
                            }
                            p = end + 1;
                            continue;
                        case '*': return MaxExpand(s, p, end);
                        case '+': return MatchSingle(s, p, end) ? MaxExpand(s + 1, p, end) : -1;
                        case '-': return MinExpand(s, p, end);
                        default:
                            if (!MatchSingle(s, p, end)) return -1;
                            s++;
                            p = end;
                            continue;
                    }
                }
                return s;
            }
            finally { _depth--; }
        }

        int MaxExpand(int s, int p, int end)
        {
            int i = 0;
            while (MatchSingle(s + i, p, end)) { i++; Step(); }
            for (; i >= 0; i--)
            {
                Step();
                int rest = Match(s + i, end + 1);
                if (rest >= 0) return rest;
            }
            return -1;
        }

        int MinExpand(int s, int p, int end)
        {
            for (; ; s++)
            {
                Step();
                int rest = Match(s, end + 1);
                if (rest >= 0) return rest;
                if (!MatchSingle(s, p, end)) return -1;
            }
        }

        int MatchBalance(int s, int p)
        {
            if (p + 1 >= _p.Length) throw Error("missing arguments to '%b' in pattern");
            if (s >= _s.Length || _s[s] != _p[p]) return -1;
            char open = _p[p], close = _p[p + 1];
            int depth = 1;
            for (int i = s + 1; i < _s.Length; i++)
            {
                Step();
                if (_s[i] == close) { if (--depth == 0) return i + 1; }
                else if (_s[i] == open) depth++;
            }
            return -1;
        }

        int MatchBackReference(int s, char digit)
        {
            int i = digit - '1';
            if (i < 0 || i >= _level || _length[i] == Unclosed) throw Error($"invalid capture index %{digit}");
            int length = Math.Max(_length[i], 0);
            Step(1 + length / 16);
            return _s.Length - s >= length && _s.AsSpan(_start[i], length).SequenceEqual(_s.AsSpan(s, length)) ? s + length : -1;
        }

        /// <summary>The index after the single-character class at p.</summary>
        int ClassEnd(int p)
        {
            char c = _p[p++];
            if (c == Escape) return p < _p.Length ? p + 1 : throw Error("malformed pattern (ends with '%')");
            if (c != '[') return p;
            if (p < _p.Length && _p[p] == '^') p++;
            do   // a ']' in first place is an ordinary character
            {
                Step();
                if (p >= _p.Length) throw Error("malformed pattern (missing ']')");
                if (_p[p++] == Escape) p++;
            } while (p >= _p.Length || _p[p] != ']');
            return p + 1;
        }

        bool MatchSingle(int s, int p, int end)
        {
            if (s >= _s.Length) return false;
            char c = _s[s];
            switch (_p[p])
            {
                case '.': return true;
                case Escape: return MatchClass(c, _p[p + 1]);
                case '[': return MatchSet(c, p, end - 1);
                default: return _p[p] == c;
            }
        }

        /// <summary>p is at '[' and last at the closing ']'.</summary>
        bool MatchSet(char c, int p, int last)
        {
            bool found = true;
            if (_p[p + 1] == '^') { found = false; p++; }
            while (++p < last)
            {
                Step();
                if (_p[p] == Escape) { if (MatchClass(c, _p[++p])) return found; }
                else if (_p[p + 1] == '-' && p + 2 < last)
                {
                    p += 2;
                    if (_p[p - 2] <= c && c <= _p[p]) return found;
                }
                else if (_p[p] == c) return found;
            }
            return !found;
        }

        static bool MatchClass(char c, char name)
        {
            bool result;
            switch (char.ToLowerInvariant(name))
            {
                case 'a': result = char.IsAsciiLetter(c); break;
                case 'c': result = c < ' ' || c == 127; break;
                case 'd': result = char.IsAsciiDigit(c); break;
                case 'g': result = c > ' ' && c < 127; break;
                case 'l': result = char.IsAsciiLetterLower(c); break;
                case 'p': result = c < 127 && c > ' ' && !char.IsAsciiLetterOrDigit(c); break;
                case 's': result = c == ' ' || c >= '\t' && c <= '\r'; break;
                case 'u': result = char.IsAsciiLetterUpper(c); break;
                case 'w': result = char.IsAsciiLetterOrDigit(c); break;
                case 'x': result = char.IsAsciiHexDigit(c); break;
                case 'z': result = c == '\0'; break;
                default: return name == c;
            }
            return char.IsAsciiLetterUpper(name) ? !result : result;
        }
    }
}
