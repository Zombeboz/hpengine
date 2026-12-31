using System;
using System.Collections.Generic;

namespace HPEngine.Lua
{
    /// <summary>
    /// A deliberate error of a command: scripts get the message as it is. Every other exception is a fault inside the game. Of that a script
    /// learns only that it happened (see LuaHost.InGame), and the log gets the details.
    /// </summary>
    public class CommandException : Exception
    {
        public CommandException(string message) : base(message) { }
    }

    /// <summary>A name that does not exist. The message suggests the known one most like it.</summary>
    public sealed class UnknownNameException : CommandException
    {
        internal readonly string Problem, Name;
        internal readonly IEnumerable<string> Known;

        public UnknownNameException(string problem, string name, IEnumerable<string> known)
            : base(problem + (HpLibrary.Closest(name, known) is { } close ? $", did you mean '{close}'?" : ""))
        {
            (Problem, Name, Known) = (problem, name, known);
        }
    }

    /// <summary>A fault inside the game that can be named, for a message such as "ChestWood.Foo ran too long". The fault itself is the inner exception.</summary>
    public sealed class GameFaultException : Exception
    {
        public GameFaultException(string problem, Exception fault) : base(problem, fault) { }
    }
}
