using System;
using System.Globalization;
using System.Numerics;
using global::Lua;

namespace HPEngine.Lua
{
    /// <summary>
    /// A value of ours that scripts can hold. To Lua it is a userdata: it has no fields that rawget or pairs could reach, and all it does
    /// goes through its metatable, which a script can neither get nor replace. Belongs to one sandbox.
    /// </summary>
    abstract class ScriptValue : ILuaUserData
    {
        internal readonly LuaSandbox Owner;
        readonly LuaTable _metatable;

        protected ScriptValue(LuaSandbox owner, LuaTable metatable) { Owner = owner; _metatable = metatable; }

        LuaTable ILuaUserData.Metatable { get => _metatable; set { } }
    }

    /// <summary>An actor, until the level ends: then the target goes, whatever becomes of the object.</summary>
    sealed class ActorProxy : ScriptValue
    {
        public object Target;
        /// <summary>Kept for messages about an actor that is gone.</summary>
        public readonly string Class, Name;

        public ActorProxy(LuaSandbox owner, LuaTable metatable, object target, string cls, string name) : base(owner, metatable)
            => (Target, Class, Name) = (target, cls, name);
    }

    /// <summary>An object that is not an actor. Target is null once the level has ended.</summary>
    sealed class ObjectProxy : ScriptValue
    {
        public NamedObject Target;
        public readonly string Class, Name, Path;

        public ObjectProxy(LuaSandbox owner, LuaTable metatable, NamedObject target) : base(owner, metatable)
            => (Target, Class, Name, Path) = (target, target.Class, target.Name, target.Path);
    }

    sealed class VecValue : ScriptValue
    {
        public readonly double X, Y, Z;

        public VecValue(LuaSandbox owner, LuaTable metatable, double x, double y, double z) : base(owner, metatable) => (X, Y, Z) = (x, y, z);

        /// <summary>Null if the game could not use it.</summary>
        public Vector3? ToWorld()
        {
            var v = new Vector3((float)X, (float)Y, (float)Z);
            return float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) ? v : null;
        }

        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"vec({X:G7}, {Y:G7}, {Z:G7})");
    }

    sealed class RotValue : ScriptValue
    {
        public readonly double Pitch, Yaw, Roll;

        public RotValue(LuaSandbox owner, LuaTable metatable, double pitch, double yaw, double roll) : base(owner, metatable)
            => (Pitch, Yaw, Roll) = (pitch, yaw, roll);

        /// <summary>Null if the game could not use it.</summary>
        public Rotation? ToWorld() => double.IsFinite(Pitch) && double.IsFinite(Yaw) && double.IsFinite(Roll) ? new Rotation(Pitch, Yaw, Roll) : null;

        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"rot({Pitch:G7}, {Yaw:G7}, {Roll:G7})");
    }
}
