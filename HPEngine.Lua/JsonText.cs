using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;
using global::Lua;

namespace HPEngine.Lua
{
    /// <summary>
    /// hp.json: plain JSON, unlike that of hp.saved (SavedData, which has most of the code).
    ///
    /// Decoding: an object or array becomes a table, null becomes nil, so it leaves out the key or a gap in the list. Of a key that comes twice the last
    /// one counts. Every number becomes a double, so whole ones are exact up to 2^53; one that is too large for that is an error.
    /// Encoding: a table with the keys 1 to n is an array, one with only text as keys an object, and so is an empty one. Any other table is an error, as
    /// are functions, actors, infinity and NaN. The text is ASCII only, with other characters as \u....
    /// </summary>
    static class JsonText
    {
        const int MaxBytes = 1 << 20;
        internal const int MaxDepth = 64;

        public static string Encode(LuaValue value) => new SavedData.Writer(plain: true).Text(value);

        public static object Decode(string text, LuaSandbox sandbox)
        {
            var json = Utf8(text) ?? throw Bad("the text has half a character");
            if (json.Length > MaxBytes) throw Bad($"the text is longer than {MaxBytes >> 20} MB");
            try
            {
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxDepth });
                return sandbox.ToHost(SavedData.ToValue(document.RootElement, sandbox, plain: true));
            }
            catch (JsonException e)
            {
                string problem = e.Message.Split(" LineNumber:")[0];
                throw Bad($"line {e.LineNumber + 1}, byte {e.BytePositionInLine + 1}: {ModManifest.Clean(ModManifest.Cut(problem))}");
            }
            catch (InvalidOperationException) { throw Bad("a text in it has half a character"); }   // \ud800 without its other half
        }

        static CommandException Bad(string problem) => new("hp.json.decode: " + problem);

        /// <summary>
        /// The bytes of a text. Texts from the network have one character for each byte, so one that reads as UTF-8 that way is taken as the bytes it is;
        /// ordinary text practically never does. Null if it has half a character.
        /// </summary>
        public static byte[] Utf8(string text)
        {
            if (!Ascii.IsValid(text) && text.All(c => c <= 0xFF) && Encoding.Latin1.GetBytes(text) is var bytes && System.Text.Unicode.Utf8.IsValid(bytes)) return bytes;
            try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetBytes(text); }
            catch (EncoderFallbackException) { return null; }
        }
    }
}
