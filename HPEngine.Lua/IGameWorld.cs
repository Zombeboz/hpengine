using System.Collections.Generic;
using System.Numerics;

namespace HPEngine.Lua
{
    /// <summary>Pitch, yaw and roll in degrees.</summary>
    public readonly record struct Rotation(double Pitch, double Yaw, double Roll);

    /// <summary>
    /// An object of the game that is not an actor, such as a texture or a class. Value is the implementation's own object. Two with an equal
    /// Identity are the same object: neither the path (a map may use a name twice) nor Value (it may be made anew for each read) tells that.
    /// </summary>
    public sealed record NamedObject(string Class, string Name, string Path, object Value, object Identity);

    /// <summary>
    /// The game as the commands reach it, in plain C#. Actors are the implementation's own objects. All calls are made on the game-logic
    /// thread. Names of classes, properties and functions ignore case; an unknown one is an UnknownNameException.
    /// Classes are Class or Package.Class.
    ///
    /// Values of properties, arguments and results: null, bool, numbers (double when given), string (also for names and enum values),
    /// Vector3, Rotation, actors, NamedObject, object[] for arrays, and, only when read, IDictionary&lt;string, object&gt; for other
    /// structs. A value that does not fit is a CommandException that names the property and its type. An
    /// exception of any other type is a fault inside the game.
    /// </summary>
    public interface IGameWorld
    {
        /// <summary>A mod is about to be loaded, for the first time or again.</summary>
        void ModLoaded();

        /// <summary>HP1, HP2 or HP3.</summary>
        string Game { get; }

        object Player { get; }
        object Level { get; }
        string LevelName { get; }

        string ClassOf(object actor);
        string NameOf(object actor);

        /// <summary>The actor of that name in the level, or null.</summary>
        object Find(string name);
        IEnumerable<object> All(string cls);
        IEnumerable<object> Near(Vector3 pos, float radius, string cls);
        /// <summary>The new actor, which does not come back when the player returns to the level, or null if the game refuses the spot.</summary>
        object Spawn(string cls, Vector3 pos, Rotation rot);

        object Get(object actor, string prop);
        void Set(object actor, string prop, object value);
        /// <summary>Through the game's own move functions. False if the game refuses.</summary>
        bool MoveTo(object actor, Vector3 pos);
        bool TurnTo(object actor, Rotation rot);
        void Destroy(object actor);
        object Call(object actor, string function, object[] args);
        bool IsA(object actor, string cls);
        /// <summary>False once the actor is destroyed.</summary>
        bool IsValid(object actor);

        /// <summary>Shows a line to the player.</summary>
        void Message(string text);
        /// <summary>Runs one console command that CallPolicy allows, as the player's own, and returns what it says.</summary>
        string Console(string command);
        /// <summary>
        /// Only asks for the change of level and returns: the level must not be loaded inside this call, where the load would count
        /// against the calling script's time.
        /// </summary>
        void Travel(string map);
    }
}
