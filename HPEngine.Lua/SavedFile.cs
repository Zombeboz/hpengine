using System;
using System.IO;
using System.Text;
using HP1.UEScript;

namespace HPEngine.Lua
{
    /// <summary>The file with the mods' data beside a save. savePath: the save itself, as the engine names it.</summary>
    static class SavedFile
    {
        /// <summary>The text, or null if there is no file. An InvalidDataException if it cannot be one of ours, an IOException or UnauthorizedAccessException if it cannot be read.</summary>
        public static string Read(string savePath)
        {
            string path = UELevelRuntime.LuaDataPath(savePath);
            if (!File.Exists(path)) return null;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > SavedData.MaxBytes) throw new InvalidDataException($"larger than {SavedData.MaxBytes >> 20} MB");
            using var reader = new StreamReader(file, new UTF8Encoding(false, throwOnInvalidBytes: true));
            try { return reader.ReadToEnd(); }
            catch (DecoderFallbackException e) { throw new InvalidDataException(e.Message, e); }
        }

        /// <summary>
        /// Replaces the file; json null: there will be none. A damaged one is kept as .bad. If this fails, the old data goes too, because it
        /// does not belong to the new save.
        /// </summary>
        public static void Write(string savePath, string json)
        {
            string path = UELevelRuntime.LuaDataPath(savePath), temporary = path + ".tmp";
            bool damaged = false;
            try
            {
                if (File.Exists(path))
                {
                    File.SetAttributes(path, FileAttributes.Normal);   // read-only files cannot be replaced
                    damaged = IsDamaged(savePath);
                    if (damaged) File.Move(path, path + ".bad", overwrite: true);
                    damaged = false;
                }
                if (json == null) File.Delete(path);
                else
                {
                    using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write))
                    {
                        file.Write(Encoding.UTF8.GetBytes(json));
                        file.Flush(flushToDisk: true);   // else a power cut could leave the new name with nothing in it
                    }
                    File.Move(temporary, path, overwrite: true);
                }
            }
            catch (Exception)
            {
                if (!damaged) UELevelRuntime.DropLuaData(savePath);
                try { File.Delete(temporary); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                throw;
            }
        }

        static bool IsDamaged(string savePath)
        {
            try { return !SavedData.IsSound(Read(savePath)); }
            catch (InvalidDataException) { return true; }
        }
    }
}
