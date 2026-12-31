// TEXTURE OVERRIDES OF AN ENABLED MOD (NOT ORIGINAL, D-94; public issue #51). A mod with .dds files under Textures/
// replaces the texels of world and actor textures; the package and everything Core knows of the texture stay. The
// convention is the Direct3D 10/11 renderers' external textures (Marijn Kentie, d3d10drv v29 texconverter.cpp
// TexConverter::loadOverride): Textures/<Package>/<Group>[/<SubGroup>]/<Name>.dds, every dot of the object's full name a
// folder, found without regard to case, class Texture only (never fire, water, ice or scripted textures), the
// replacement's size never in a UV. HP1/HP2 on desktop only; the HUD and menus keep the game's textures.
// The index is built once at start from the mod overlay's file list; nothing is looked for on disk in play.
using System;
using System.Collections.Generic;
using System.IO;
using HP1.UEScript;
using UELib;

namespace HPEngine
{
    public sealed class TextureOverrides
    {
        public const string Tag = "[TextureOverrides] ";

        // full object path (Package.Group.Name) -> the .dds file
        readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
        public int Count => _files.Count;
        public int Extra { get; private set; }   // names with a further dot (Name.bump.dds): the renderers' extra maps, not read
        public bool TryGet(string path, out string file) => _files.TryGetValue(path, out file);
        public static string Skipped(string file, string why) => Tag + $"skipped {file}: {why} (the original texture is drawn)";

        // files: (path inside the mod, file), in mod order; a later file of the same object path wins. null: no override.
        public static TextureOverrides Index(IReadOnlyList<(string Rel, string Source)> files)
        {
            if (files is null || files.Count == 0) return null;
            var index = new TextureOverrides();
            foreach (var (rel, source) in files)
            {
                if (PathOf(rel) is string path) index._files[path] = source;
                else index.Extra++;
            }
            return index;
        }

        // "Textures/Pkg/Group/Name.dds" -> "Pkg.Group.Name"; null: not an object's file (no package folder, or a dot inside
        // a folder or the name, which no object name has).
        public static string PathOf(string rel)
        {
            string[] parts = rel.Replace('\\', '/').Split('/');
            if (parts.Length < 3 || !parts[0].Equals("Textures", StringComparison.OrdinalIgnoreCase)
                || !parts[^1].EndsWith(".dds", StringComparison.OrdinalIgnoreCase)) return null;
            parts[^1] = parts[^1][..^4];
            for (int i = 1; i < parts.Length; i++)
                if (parts[i].Length == 0 || parts[i].Contains('.')) return null;
            return string.Join('.', parts, 1, parts.Length - 1);
        }

        // Class Texture exactly, read from the package's export table (once per package file: only the overridden paths
        // are kept). The package is the one UETextureSource reads the path from.
        readonly Dictionary<string, HashSet<string>> _textureClass = new(StringComparer.Ordinal);
        public bool IsTexture(UETextureSource src, string path)
        {
            int dot = path.IndexOf('.');
            if (dot <= 0) return false;
            foreach (string file in src.Packages)
            {
                if (!Path.GetFileNameWithoutExtension(file).AsSpan().Equals(path.AsSpan(0, dot), StringComparison.OrdinalIgnoreCase)) continue;
                if (!_textureClass.TryGetValue(file, out var set))
                {
                    set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    string name = Path.GetFileNameWithoutExtension(file);
                    UnrealPackage pkg = UEPackageCache.Plain(file);
                    lock (pkg)
                        foreach (var exp in pkg.Exports)
                            if (exp.ClassName?.ToString() == "Texture" && UETextureSource.FullPathOf(name, exp) is string full && _files.ContainsKey(full))
                                set.Add(full);
                    _textureClass[file] = set;
                }
                if (set.Contains(path)) return true;
            }
            return false;
        }
    }
}
