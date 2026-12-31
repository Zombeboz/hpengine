using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using global::Lua;

namespace HPEngine.Lua
{
    /// <summary>
    /// What is stored of hp.saved, as JSON: one table for each mod, under its folder name in any case. Also those of mods that are off or do
    /// not run, which stay as they are.
    ///
    /// A table with the keys 1 to n is an array, any other an object. A key that is a number, true or false has a $ in front there ("$2.5",
    /// "$true"), and so has text that begins with one ("$$x"). Numbers that JSON does not have are {"$number": "Infinity"}, "-Infinity" or "NaN".
    ///
    /// The JSON may come from a stranger, with a save: hence the limits on reading.
    /// </summary>
    sealed class SavedData
    {
        /// <summary>What one mod may store: bytes of JSON, and tables inside each other, hp.saved included.</summary>
        const int MaxModBytes = 1 << 20, MaxDepth = 32;
        /// <summary>All of it.</summary>
        internal const int MaxBytes = 16 << 20;
        const int MaxReadDepth = 64;
        /// <summary>From more damaged mods on the whole file counts as damaged: millions of them would take minutes.</summary>
        const int MaxDamaged = 100;
        const string Number = "$number";
        /// <summary>
        /// The most number keys of one table in one bucket of the library's hash table. There a new key is compared with all others, so a hostile file
        /// could stop the game for seconds. Ordinary numbers share buckets too: 1,000 even ones, or all of some thousand that are 1/4 apart.
        /// </summary>
        const int MaxSameBucket = 10_000;

        // For a file that people read: letters stay letters.
        static readonly JsonWriterOptions Format = new() { Indented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>For each mod its member of the file, "name": {...}, and the bytes that takes with the comma and the line break.</summary>
        Dictionary<string, (string Text, int Bytes)> _mods = new(StringComparer.OrdinalIgnoreCase);

        public void Clear() => _mods.Clear();

        /// <summary>Stores a copy of the table. If something in it cannot be saved, a CommandException says what, and what was stored before stays.</summary>
        public void Store(string mod, LuaTable table)
        {
            string member = new Writer().Member(mod, table);
            if (member == null) _mods.Remove(mod);
            else
            {
                var sized = Sized(member);
                if (_mods.Values.Sum(m => (long)m.Bytes) - _mods.GetValueOrDefault(mod).Bytes + sized.Bytes > MaxBytes - 16)   // the braces around all
                    throw new CommandException($"hp.saved cannot be saved (all mods together have more than {MaxBytes >> 20} MB)");
                _mods[mod] = sized;
            }
        }

        static (string, int Bytes) Sized(string member) => (member, Encoding.UTF8.GetByteCount(member) + 4);

        /// <summary>A new table with what is stored for the mod.</summary>
        public LuaTable Table(string mod, LuaSandbox sandbox)
        {
            if (!_mods.TryGetValue(mod, out var member)) return new LuaTable();
            using var json = Parse("{" + member.Text + "}");
            return ToTable(json.RootElement.EnumerateObject().Single().Value, sandbox);
        }

        public bool IsEmpty => _mods.Count == 0;

        public string ToJson() => IsEmpty ? "{}\n" : "{\n  " + string.Join(",\n  ", _mods.Values.Select(m => m.Text)) + "\n}\n";

        /// <summary>
        /// Replaces everything. Returns the mods whose data is not as ToJson writes it, and why: they have none now. An InvalidDataException if
        /// that is so for the whole; nothing changes then.
        /// </summary>
        public IReadOnlyList<(string Mod, string Problem)> Load(string json)
        {
            (_mods, var damaged) = Read(json);
            return damaged;
        }

        /// <summary>Whether Load would take all of it.</summary>
        public static bool IsSound(string json)
        {
            try { return Read(json).Damaged.Count == 0; }
            catch (InvalidDataException) { return false; }
        }

        static (Dictionary<string, (string, int)> Mods, List<(string, string)> Damaged) Read(string json)
        {
            var mods = new Dictionary<string, (string, int)>(StringComparer.OrdinalIgnoreCase);
            var damaged = new List<(string, string)>();
            try
            {
                using var document = Parse(json);
                foreach (var mod in document.RootElement.EnumerateObject())
                {
                    string name = mod.Name, text = mod.Value.GetRawText();
                    try
                    {
                        if (Encoding.UTF8.GetByteCount(text) > MaxModBytes) throw new InvalidDataException($"more than {MaxModBytes >> 20} MB");
                        ToTable(mod.Value, null);   // so that it cannot fail later
                        mods[name] = Sized($"\"{JsonEncodedText.Encode(name, Format.Encoder)}\": {text}");
                    }
                    catch (Exception e) when (damaged.Count < MaxDamaged)   // of many kinds: another kind of value, half a character, no number
                    {
                        damaged.Add((ModManifest.Clean(name), ModManifest.Clean(e.Message)));
                    }
                }
            }
            catch (Exception e) { throw new InvalidDataException(e.Message, e); }   // no JSON, no table of mods, half a character in a name
            return (mods, damaged);
        }

        static JsonDocument Parse(string json) => JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxReadDepth });

        // ---- from JSON ----

        /// <summary>plain: JSON of any origin, without our marks (JsonText).</summary>
        internal static LuaValue ToValue(JsonElement json, LuaSandbox sandbox, bool plain = false)
        {
            switch (json.ValueKind)
            {
                case JsonValueKind.Null when plain: return LuaValue.Nil;
                case JsonValueKind.Number when plain && !double.IsFinite(json.GetDouble()): throw new CommandException("hp.json.decode: a number is too large");
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                case JsonValueKind.Number: return json.GetDouble();
                case JsonValueKind.String: return Text(json.GetString(), sandbox);
                case JsonValueKind.Object when !plain && json.TryGetProperty(Number, out var number): return ToNumber(number.GetString());
                default: return ToTable(json, sandbox, plain);
            }
        }

        /// <summary>sandbox: where the table will be used. null: makes none, only looks whether it could.</summary>
        static LuaTable ToTable(JsonElement json, LuaSandbox sandbox, bool plain = false)
        {
            LuaTable table = null;
            if (json.ValueKind == JsonValueKind.Array)
            {
                if (sandbox != null) table = new LuaTable(json.GetArrayLength(), 0);
                int i = 0;
                foreach (var item in json.EnumerateArray())
                {
                    var value = ToValue(item, sandbox, plain);
                    table?[++i] = value;
                }
                return table;
            }
            int count = json.GetPropertyCount();   // an exception for anything but an object
            if (sandbox != null) table = new LuaTable(0, count);
            var numbered = new List<(double Key, LuaValue Value)>();
            foreach (var member in json.EnumerateObject())
            {
                string key = member.Name;
                var value = ToValue(member.Value, sandbox, plain);
                if (plain || !key.StartsWith('$')) table?[Text(key, sandbox)] = value;
                else if (key.StartsWith("$$", StringComparison.Ordinal)) table?[Text(key.Substring(1), sandbox)] = value;
                else if (key is "$true" or "$false") table?[key == "$true"] = value;
                else
                {
                    double number = ToNumber(key.Substring(1));
                    if (double.IsNaN(number)) throw new FormatException("a key that is no number");
                    numbered.Add((number, value));
                }
            }
            if (IsCrowded(numbered.Select(n => n.Key), count)) throw new InvalidDataException("too many numbers with the same hash code");
            if (table == null) return null;
            // Highest first. The library reserves room for thousands of values when a number comes a little above the ones before it, so
            // a small file with rising numbers would fill the memory.
            numbered.Sort((a, b) => b.Key.CompareTo(a.Key));
            foreach (var (key, value) in numbered) table[key] = value;
            return table;
        }

        /// <summary>
        /// Whether these keys break the limit for one bucket, in a table with this many keys of all kinds. Text needs no such check: .NET gives it
        /// other hash codes in each run.
        /// </summary>
        static bool IsCrowded(IEnumerable<double> numbers, int size)
        {
            if (size <= MaxSameBucket) return false;
            var buckets = new int[BitOperations.RoundUpToPowerOf2((uint)size)];   // as LuaValueDictionary has them
            foreach (double number in numbers)
                if (++buckets[number.GetHashCode() & (buckets.Length - 1)] > MaxSameBucket) return true;
            return false;
        }

        static LuaValue Text(string text, LuaSandbox sandbox) => sandbox?.Text(text) ?? text;

        static string OfNumber(double number) => number.ToString("R", CultureInfo.InvariantCulture);

        static double ToNumber(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

        // ---- to JSON ----

        /// <summary>Writes one table. Looks into tables without their metatables, so no script runs.</summary>
        internal sealed class Writer
        {
            const string Kinds = "only numbers, text, true, false and tables of them can be";

            readonly ArrayBufferWriter<byte> _bytes = new();
            readonly Utf8JsonWriter _json;
            /// <summary>The tables being written, each inside the one before it, and the keys that lead to the value being written.</summary>
            readonly List<LuaTable> _open = new();
            readonly List<string> _path = new();

            /// <summary>For hp.json.encode instead of hp.saved: no marks, not made for people.</summary>
            readonly bool _plain;

            public Writer(bool plain = false) => (_plain, _json) = (plain, new Utf8JsonWriter(_bytes, plain ? default : Format));

            /// <summary>One value of any kind.</summary>
            public string Text(LuaValue value)
            {
                if (value.Type == LuaValueType.Nil) return "null";
                Write(value);
                _json.Flush();
                return Encoding.UTF8.GetString(_bytes.WrittenSpan);
            }

            /// <summary>The mod's member of the file, or null if the table is empty.</summary>
            public string Member(string mod, LuaTable table)
            {
                if (!table.GetEnumerator().MoveNext()) return null;
                _json.WriteStartObject();
                _json.WritePropertyName(mod);
                Write(table);
                _json.WriteEndObject();
                _json.Flush();
                string text = Encoding.UTF8.GetString(_bytes.WrittenSpan);
                return text.Substring(1, text.Length - 2).Trim();
            }

            void Write(LuaValue value)
            {
                switch (value.Type)
                {
                    case LuaValueType.Boolean: _json.WriteBooleanValue(value.Read<bool>()); break;
                    case LuaValueType.Number: Write(value.Read<double>()); break;
                    case LuaValueType.String: _json.WriteStringValue(Checked(value.Read<string>())); break;
                    case LuaValueType.Table: Write(value.Read<LuaTable>()); break;
                    default: throw Refuse(Kinds);
                }
                if (_json.BytesCommitted + _json.BytesPending > MaxModBytes) throw TooLong();
            }

            void Write(double number)
            {
                if (double.IsFinite(number))
                {
                    _json.WriteNumberValue(number);
                    return;
                }
                if (_plain) throw Refuse("JSON has no infinity and no NaN");
                _json.WriteStartObject();
                _json.WriteString(Number, OfNumber(number));
                _json.WriteEndObject();
            }

            void Write(LuaTable table)
            {
                if (_open.Contains(table)) throw Refuse("it contains itself");
                int most = _plain ? JsonText.MaxDepth : MaxDepth;
                if (_open.Count == most) throw Refuse($"more than {most} tables inside each other");
                _open.Add(table);
                int count = 0;
                double highest = 0;
                bool list = true;
                foreach (var (key, _) in table)
                {
                    if (++count > MaxModBytes / 2) throw TooLong();   // each takes two bytes at least
                    if (key.TryRead(out double number) && number >= 1 && number == Math.Floor(number)) highest = Math.Max(highest, number);
                    else list = false;
                }
                if (list && count > 0 && highest == count)
                {
                    _json.WriteStartArray();
                    for (int i = 1; i <= count; i++) WriteAt($"[{i}]", table[i]);
                    _json.WriteEndArray();
                }
                else
                {
                    // Reading would refuse it.
                    if (!_plain && IsCrowded(table.Where(entry => entry.Key.Type == LuaValueType.Number).Select(entry => entry.Key.Read<double>()), count))
                        throw Refuse("too many keys that are such numbers; tostring(number) works as a key");
                    _json.WriteStartObject();
                    foreach (var (key, value) in table)
                    {
                        string name = Key(key);
                        _json.WritePropertyName(name);
                        WriteAt(key.Type == LuaValueType.String ? "." + HpLibrary.Short(key.Read<string>()) : $"[{name.Substring(1)}]", value);
                    }
                    _json.WriteEndObject();
                }
                _open.RemoveAt(_open.Count - 1);
            }

            void WriteAt(string step, LuaValue value)
            {
                _path.Add(step);
                Write(value);
                _path.RemoveAt(_path.Count - 1);
            }

            string Key(LuaValue key)
            {
                if (_plain) return key.Type == LuaValueType.String ? Checked(key.Read<string>()) : throw Refuse("the keys must be 1 to n without a gap, or all of them text");
                switch (key.Type)
                {
                    case LuaValueType.Boolean: return key.Read<bool>() ? "$true" : "$false";
                    case LuaValueType.Number: return "$" + OfNumber(key.Read<double>());
                    case LuaValueType.String:
                        string text = Checked(key.Read<string>());
                        return text.StartsWith('$') ? "$" + text : text;
                    default: throw Refuse("only numbers, text, true and false can be keys");
                }
            }

            /// <summary>The text, if JSON can hold it: the writer would replace half a character without a word.</summary>
            string Checked(string text)
            {
                if (text.Length > MaxModBytes) throw TooLong();
                for (int i = 0; i < text.Length; i++)
                {
                    if (!char.IsSurrogate(text[i])) continue;
                    if (!char.IsSurrogatePair(text, i)) throw Refuse("the text has half a character");
                    i++;
                }
                return text;
            }

            CommandException Refuse(string reason)
            {
                string path = string.Concat(_path);
                // A long one would hide the rest of the message.
                return Error(path.Length > 100 ? _path[0] : path, reason);
            }

            CommandException TooLong() => Error("", $"more than {MaxModBytes >> 20} MB");

            CommandException Error(string path, string reason) => new(_plain ? $"hp.json.encode: the value{path} cannot be encoded ({reason})" : $"hp.saved{path} cannot be saved ({reason})");
        }
    }
}
