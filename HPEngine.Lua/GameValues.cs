using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using HP1.Core;
using HP1.UEScript;
using HP1.UEScript.Render;
using UELib.Core;

namespace HPEngine.Lua
{
    /// <summary>Values of the engine, by the type their property or parameter is declared with, from and to those of IGameWorld.</summary>
    static class GameValues
    {
        /// <summary>A full turn of the engine's rotator.</summary>
        const double Turn = 65536;
        /// <summary>FName entries have 64 characters with the ending zero.</summary>
        const int MaxName = 63;
        /// <summary>The longest string a script may give to the game. Our choice: longer than any text of the game.</summary>
        const int MaxText = 4096;
        static readonly string[] MeshClasses = { "LodMesh", "SkeletalMesh", "VertMesh" };

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        public static bool IsActor(object value) => value is UEObject { IsStruct: false, Class: not null } o && UEInterpreter.ClassIsA(o.Class, "Actor");

        public static UEVector Vector(Vector3 v) => new(v.X, v.Y, v.Z);
        public static Vector3 Vector(UEVector v) => new(v.x, v.y, v.z);
        static Rotation Rotator(UERotator r) => new(r.Pitch * 360 / Turn, r.Yaw * 360 / Turn, r.Roll * 360 / Turn);

        public static UERotator Rotator(string what, Rotation r)
        {
            return new UERotator(Units(r.Pitch), Units(r.Yaw), Units(r.Roll));

            int Units(double degrees)
            {
                double units = Math.Round(degrees * (Turn / 360));
                return Math.Abs(units) <= int.MaxValue ? (int)units : throw new CommandException($"{what}: the rotation is too large");
            }
        }

        // ---- to scripts ----

        public static object Read(UProperty p, object value)
            => p.ArrayDim > 1 ? Enumerable.Range(0, p.ArrayDim).Select(i => ReadOne(p, value is IList list && i < list.Count ? list[i] : null)).ToArray() : ReadOne(p, value);

        static object ReadOne(UProperty p, object value)
        {
            switch (p)
            {
                case UBoolProperty: return UEValue.ToBool(value);
                case UIntProperty: return UEValue.ToInt(value);
                case UFloatProperty: return UEValue.AsFloat(value);
                case UByteProperty:
                    int b = UEValue.ToInt(value);
                    return EnumNames(p) is { } names && b < names.Count ? names[b] : b;
                case UStrProperty: return value?.ToString() ?? "";
                case UNameProperty: return value?.ToString() ?? "None";
                case UObjectProperty: return ReadObject(value);
                case UStructProperty s when Is(s, "Vector"): return Vector(UEValue.AsVector3(value));
                case UStructProperty s when Is(s, "Rotator"): return Rotator(UEValue.AsRotator(value));
                case UStructProperty s: return ReadStruct(s, value);
                case UArrayProperty a: return value is IList items ? items.Cast<object>().Select(item => ReadOne(a.InnerProperty, item)).ToArray() : Array.Empty<object>();
                default: throw new CommandException($"{p.Name} ({TypeOf(p)}) cannot be read by Lua");
            }
        }

        static bool Is(UStructProperty p, string name) => Same(p.Struct?.Name, name);

        static object ReadStruct(UStructProperty p, object value)
        {
            var members = new Dictionary<string, object>();
            for (UStruct s = ShippedLayout.ResolveStruct(p.Struct).Struct; s != null; s = ShippedLayout.ResolveStruct(s.Super as UStruct).Struct)
                foreach (var member in s.EnumerateFields<UProperty>())
                {
                    string name = member.Name.ToString();
                    members.TryAdd(name, Read(member, value is UEObject bag ? bag.GetProp(name) : UEValue.GetStructMember(value, name)));
                }
            return members;
        }

        public static object ReadObject(object value)
        {
            switch (value)
            {
                case null: return null;
                case UEObject o when IsActor(o): return o.Destroyed ? null : o;
                case UEObject o:
                    string name = o.GetProp("Name")?.ToString() ?? "None";
                    string outer = o.GetProp("Outer") is UEObject { IsStruct: false } within ? within.GetProp("Name")?.ToString() : o.OuterPath;
                    return new NamedObject(o.Class?.Name ?? "Package", name, outer == null ? name : outer + "." + name, o, o);
                case UClass c: return new NamedObject("Class", c.Name, UEObjectConfig.ClassPath(c), c, c);
                case UEResourceRef r: return new NamedObject(r.Class, r.Name, r.ObjectPath ?? r.Name, r, (r.Class, r.IdentityKey ?? r.ObjectPath ?? r.Name));
                case UEModelRef m: return new NamedObject("Model", m.Name, m.Name, m, ("Model", m.ExportIndex));
                default: throw new CommandException("this kind of object cannot be read by Lua");
            }
        }

        // ---- from scripts ----

        /// <summary>what: the property or parameter, for the error message.</summary>
        public static object Write(string what, UProperty p, object value)
        {
            string type = $"{what} ({TypeOf(p)})";
            if (p.ArrayDim <= 1) return WriteOne(type, p, value);
            if (p is UStructProperty s && !Is(s, "Vector") && !Is(s, "Rotator")) throw Unsupported(type);
            // An empty place at the end of a list is not seen, and means None for objects. For other types it is an error below.
            if (value is not object[] items || items.Length > p.ArrayDim) throw new CommandException($"{type} needs a list of {p.ArrayDim} values");
            return Enumerable.Range(0, p.ArrayDim).Select(i => WriteOne($"{what}[{i + 1}] ({TypeOf(p, element: true)})", p, i < items.Length ? items[i] : null)).ToList();
        }

        static CommandException Unsupported(string type) => new($"{type} cannot be written by Lua");

        static object WriteOne(string type, UProperty p, object value)
        {
            switch (p)
            {
                case UBoolProperty: return value is bool ? value : throw Wrong("true or false");
                case UIntProperty: return (int)Whole(int.MinValue, int.MaxValue);
                case UFloatProperty: return value is double d && float.IsFinite((float)d) ? (float)d : throw Wrong("a number");
                case UByteProperty when EnumNames(p) is { } names:
                    if (value is not string name) return (byte)Whole(0, names.Count - 1);
                    int at = names.ToList().FindIndex(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
                    return at >= 0 ? (byte)at : throw new UnknownNameException($"{type} has no value '{HpLibrary.Short(name)}'", name, names);
                case UByteProperty: return (byte)Whole(0, 255);
                case UStrProperty: return value is string { Length: <= MaxText } ? value : throw Wrong($"a string of at most {MaxText} characters");
                case UNameProperty: return value is string { Length: > 0 and <= MaxName } text ? new UEName(text) : throw Wrong($"a string of 1 to {MaxName} characters");
                case UObjectProperty o: return value == null ? null : WriteObject(o, value) ?? throw Wrong($"a {TypeOf(p, element: true)} or nil");
                case UStructProperty s when Is(s, "Vector"): return value is Vector3 v ? Vector(v) : throw Wrong("a vec");
                case UStructProperty s when Is(s, "Rotator"): return value is Rotation r ? Rotator(type, r) : throw Wrong("a rot");
                default: throw Unsupported(type);
            }

            double Whole(double min, double max) => value is double d && d == Math.Floor(d) && d >= min && d <= max ? d
                : throw Wrong(string.Create(CultureInfo.InvariantCulture, $"a whole number from {min} to {max}"));

            CommandException Wrong(string wanted) => new($"{type} needs {wanted}, got {Describe(value)}");
        }

        /// <summary>The engine's object, or null if it is not of the declared class.</summary>
        static object WriteObject(UObjectProperty p, object value)
        {
            var classes = UEClassRegistry.Shared;
            var wanted = p.Object as UClass;
            object raw = value is NamedObject named ? named.Value : value;
            bool fits = raw switch
            {
                UClass c => p is UClassProperty { MetaClass: var meta } && (meta == null || classes.IsChildOfClass(c, meta)),
                _ when p is UClassProperty => false,
                UEObject o => classes.IsChildOfClass(o.Class, wanted),
                UEResourceRef r => IsKind(r.Class),
                UEModelRef => IsKind("Model"),
                _ => false,
            };
            return fits ? raw : null;

            // The classes of meshes exist only in the engine: no package says that each derives from Mesh.
            bool IsKind(string cls) => Same(wanted?.Name, "Mesh") && MeshClasses.Contains(cls, StringComparer.OrdinalIgnoreCase) || Same(cls, wanted?.Name)
                || classes.Find(cls) is { } c && classes.IsChildOfClass(c, wanted);
        }

        static string Describe(object value) => value switch
        {
            null => "nil",
            bool b => b ? "true" : "false",
            double d => d.ToString("G14", CultureInfo.InvariantCulture),
            string s => $"'{HpLibrary.Short(s)}'",
            Vector3 => "a vec",
            Rotation => "a rot",
            object[] => "a list",
            NamedObject n => "a " + n.Class,
            UEObject o => "a " + o.Class?.Name,
            _ => "something else",
        };

        // ---- types ----

        static IReadOnlyList<string> EnumNames(UProperty p) => p is UByteProperty { Enum: { } e } ? UEClassRegistry.Shared.EnumNames(e.Name, e.Outer?.Name) : null;

        /// <summary>The type as messages show it: "int", "enum EPhysics", "Pawn", "float[4]".</summary>
        static string TypeOf(UProperty p, bool element = false)
        {
            string type = p switch
            {
                UBoolProperty => "bool",
                UIntProperty => "int",
                UFloatProperty => "float",
                UByteProperty b => b.Enum == null ? "byte" : "enum " + b.Enum.Name,
                UStrProperty => "string",
                UNameProperty => "name",
                UClassProperty c => $"class<{c.MetaClass?.Name ?? "Object"}>",
                UObjectProperty o => o.Object?.Name ?? "Object",
                UStructProperty s => Is(s, "Vector") ? "vec" : Is(s, "Rotator") ? "rot" : "struct " + s.Struct?.Name,
                UArrayProperty a => $"array<{TypeOf(a.InnerProperty)}>",
                _ => p.Type.ToString(),
            };
            return p.ArrayDim > 1 && !element ? $"{type}[{p.ArrayDim}]" : type;
        }

        /// <summary>"ChestWood.Physics (enum EPhysics)", with the first part given.</summary>
        public static string Signature(string before, UProperty p) => $"{before}{p.Name} ({TypeOf(p)})";
    }
}
