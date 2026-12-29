using System;
using System.Collections.Generic;

namespace HPEngine.Lua
{
    /// <summary>
    /// The functions of the game that can be hooked, in plain C# and beside IGameWorld, whose notes on threads, names, values and exceptions
    /// hold here too. One hook per function: who wants what in which order is HookTable's business.
    /// </summary>
    public interface IHookPoints
    {
        /// <summary>
        /// The function a mod means by "Function" or "State.Function" of a class, its own or inherited. Null if that cannot be told yet, because
        /// the class or one it derives from is not loaded. A CommandException if there is no such function or it cannot be hooked.
        /// </summary>
        IHookPoint Find(string cls, string function);

        /// <summary>From now on hook stands in for the function, until Clear, in the calls whose object is wanted.</summary>
        void Set(IHookPoint point, Func<object, bool> wanted, Action<object, IHookCall> hook);
        void Clear(IHookPoint point);

        /// <summary>The names of the loaded classes.</summary>
        IEnumerable<string> Classes { get; }
    }

    /// <summary>A function, and the class and state it was asked for.</summary>
    public interface IHookPoint
    {
        /// <summary>The function itself, the same object for every point that leads to it.</summary>
        object Function { get; }
        /// <summary>What a mod should know before it waits for this function in vain, or null.</summary>
        string Warning { get; }
        /// <summary>False once the class is gone with the level it belonged to.</summary>
        bool IsLoaded { get; }
        /// <summary>
        /// Whether the object a call is for, as Set gives it to its functions, is of that class and in that state: the function may be one that
        /// others inherit too.
        /// </summary>
        bool Covers(object self);
    }

    /// <summary>One call of a hooked function.</summary>
    public interface IHookCall
    {
        /// <summary>The actor, which may be destroyed, or a NamedObject for anything else, or null.</summary>
        object Self { get; }
        /// <summary>What the arguments are now. Those of out parameters change when the function runs.</summary>
        IReadOnlyList<object> Arguments { get; }
        bool IsOut(int argument);
        /// <summary>Replaces the arguments that are not null here. All of them, or none if one does not fit.</summary>
        void Replace(IReadOnlyList<object> arguments);

        /// <summary>What the caller will get. Null: nothing, or the zero of its type.</summary>
        object Result { get; }
        void SetResult(object value);

        /// <summary>Runs the function itself, which sets Result.</summary>
        /// <param name="forMod">A mod asked for this run or changed its arguments: one that runs too long is a fault, and does not end the game.</param>
        void Run(bool forMod);
    }
}
