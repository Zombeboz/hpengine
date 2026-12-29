using System;

namespace HPEngine.Lua
{
    /// <summary>
    /// What one mod may use in one callback: in all its Run and Call calls of one outermost callback, counting only what runs in its own
    /// sandbox. The outermost callback is the Run or Call made while no sandbox is running. MaxString is a length in characters, as Lua's # gives it.
    /// HeapGrowth is for the whole process: see MemoryGuard.
    /// </summary>
    public sealed record LuaLimits(int CallbackMs = 100, long CallbackBytes = 256L << 20, int MaxString = 16 << 20, long HeapGrowth = 2L << 30);

    /// <summary>
    /// A script failed or broke a limit. Trace holds the message and the Lua call stack. Only text: the library's exception would keep the
    /// whole Lua state alive for as long as someone holds the error.
    /// </summary>
    public sealed class LuaScriptException : Exception
    {
        public string Trace { get; }
        /// <summary>The stop was not the script's own error but a limit of the sandbox, which no pcall can catch.</summary>
        public bool IsLimit { get; }

        public LuaScriptException(string message, string trace, bool isLimit = false) : base(message)
        {
            Trace = trace;
            IsLimit = isLimit;
        }
    }
}
