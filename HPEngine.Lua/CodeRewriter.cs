using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using global::Lua;
using global::Lua.CodeAnalysis;
using global::Lua.Runtime;

namespace HPEngine.Lua
{
    /// <summary>
    /// Changes two kinds of instruction in compiled code. Each is replaced by a jump to a stub at the end of the function, which ends with a
    /// jump back. Nothing else moves, so existing jumps and line numbers stay right.
    ///
    /// CONCAT A B C (the .. operator) can make a string of up to 2 GB before the next check, and is the only instruction that nests C# calls
    /// when it runs a metamethod. A function of ours does it instead:
    ///     LOADK X concat; CALL X (no arguments, one result); MOVE A X
    /// X is one new register above the function's own. The function reads its operands from the caller's registers B to C.
    ///
    /// VARARG A 0 (all of ..., as in f(...) or {...}) gives extra values in LuaCSharp 0.5.8 when an earlier call used a register above the
    /// last value: it raises the top of the stack but does not lower it. A call that returns nothing puts the top at A first:
    ///     LOADK A nothing; CALL A (no arguments, no results); VARARG A 0
    ///
    /// LuaCSharp runs instructions without checking them, and neither it nor Instruction.Jmp refuses a number that does not fit into its bits: the rest of
    /// the instruction is changed then, and the interpreter reads outside its arrays. So both limits are checked here, before anything runs.
    /// </summary>
    static class CodeRewriter
    {
        /// <summary>A register has eight bits in an instruction, and the compiler uses 255 for "none".</summary>
        const int MaxRegisters = 255;

        static readonly LuaFunction Nothing = new("vararg", (_, _) => new ValueTask<int>(0));

        /// <summary>concat(distance, count) gives a function whose operands are the count values that start distance slots below its own frame.</summary>
        public static Prototype Apply(Prototype p, Func<int, int, LuaFunction> concat)
        {
            var children = p.ChildPrototypes.ToArray();
            for (int i = 0; i < children.Length; i++) children[i] = Apply(children[i], concat);
            var code = new List<Instruction>(p.Code.ToArray());
            var lines = new List<int>(p.LineInfo.ToArray());
            var constants = new List<LuaValue>(p.Constants.ToArray());
            var concats = new Dictionary<(int, int), int>();
            int x = p.MaxStackSize, count = code.Count, nothing = -1;
            if (x > MaxRegisters) throw TooComplex(0);
            for (int pc = 0; pc < count; pc++)
            {
                var old = code[pc];
                if (old.OpCode == OpCode.Concat)
                {
                    if (!concats.TryGetValue((old.B, old.C), out int k))
                    {
                        // A called function's frame starts right after X.
                        k = AddConstant(concat(1 + x - old.B, old.C - old.B + 1));
                        concats.Add((old.B, old.C), k);
                    }
                    AddStub(pc, Instruction.LoadK((byte)x, (uint)k), Instruction.Call((byte)x, 1, 2), Instruction.Move((byte)old.A, (ushort)x));
                }
                else if (old.OpCode == OpCode.VarArg && old.B == 0)
                {
                    if (nothing < 0) nothing = AddConstant(Nothing);
                    AddStub(pc, Instruction.LoadK((byte)old.A, (uint)nothing), Instruction.Call((byte)old.A, 1, 1), old);
                }
            }
            return new Prototype(p.ChunkName, p.LineDefined, p.LastLineDefined, p.ParameterCount, concats.Count > 0 ? x + 1 : x, p.HasVariableArguments,
                constants.ToArray(), code.ToArray(), children, lines.ToArray(), p.LocalVariables.ToArray(), p.UpValues.ToArray());

            int AddConstant(LuaFunction function)
            {
                constants.Add(function);
                return constants.Count - 1 <= Instruction.MaxArgBx ? constants.Count - 1 : throw TooComplex(0);
            }

            LuaCompileException TooComplex(int pc) => new(p.ChunkName.TrimStart('@'), new SourcePosition(lines[pc], 0), 0, "function or expression too complex", null);

            void AddStub(int pc, params Instruction[] stub)
            {
                // The jump back is the longer one.
                if (code.Count + stub.Length - pc > Instruction.MaxArgSBx) throw TooComplex(pc);
                code[pc] = Instruction.Jmp(0, code.Count - (pc + 1));
                code.AddRange(stub);
                code.Add(Instruction.Jmp(0, pc + 1 - (code.Count + 1)));
                while (lines.Count < code.Count) lines.Add(lines[pc]);
            }
        }
    }
}
