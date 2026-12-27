using T6.Content.Loader;
using L = T6.Content.Loader.L;

namespace T6.Content.LuiCod;

// Item_RunSingleEventScript006c12d0 / Item_ArePrereqsSatisfied006c1260.
// The action callback is Item_RunScript, not a Lua event or an event-pointer string.
internal sealed class LegacyUiEventScriptOwner(XMemory memory,
    Func<uint, uint, bool> expressionIsTrue, Action<uint, string> runAction,
    Action<string> printError)
{
    readonly record struct Outcome(int Block, int Construct, bool Fired);

    internal void Run(uint item, uint script)
    {
        var outcomes = new List<Outcome>(64);
        // Invalid cyclic authored links are rejected instead of freezing the game.
        var visited = new HashSet<uint>();
        while (script != 0)
        {
            if (!visited.Add(script)) throw new ZoneMemoryException("cyclic GenericEventScript chain");
            int block = memory.I32(script + L.GenericEventScript.blockID);
            int construct = memory.I32(script + L.GenericEventScript.constructID);
            uint action = memory.U32(script + L.GenericEventScript.action);
            if (block == 0 && construct == 0)
            {
                Execute(item, action);
            }
            else
            {
                bool fired = false;
                if (Prerequisites(memory.U32(script + L.GenericEventScript.prerequisites), outcomes))
                {
                    if (memory.I32(script + L.GenericEventScript.type) == 3)
                        fired = true;
                    else
                    {
                        int prior = outcomes.FindIndex(x => x.Block == block && x.Construct == construct);
                        if (prior >= 0) fired = outcomes[prior].Fired;
                        else
                        {
                            uint expression = script + L.GenericEventScript.condition;
                            if (memory.U32(expression + L.ExpressionStatement.filename) != 0)
                                fired = expressionIsTrue(item, expression) ==
                                    (memory.U8(script + L.GenericEventScript.fireOnTrue) != 0);
                        }
                    }
                    if (fired) Execute(item, action);
                }
                if (outcomes.Count < 64) outcomes.Add(new(block, construct, fired));
                else printError("If..Else construct stack overflow.\n");
            }
            script = memory.U32(script + L.GenericEventScript.next);
        }
    }

    void Execute(uint item, uint action)
    {
        // Item_RunScript receives NULL as an ordinary empty action.
        runAction(item, action == 0 ? string.Empty : memory.CString(action));
    }

    bool Prerequisites(uint prerequisite, List<Outcome> outcomes)
    {
        var visited = new HashSet<uint>();
        while (prerequisite != 0)
        {
            if (!visited.Add(prerequisite)) throw new ZoneMemoryException("cyclic ScriptCondition chain");
            int block = memory.I32(prerequisite + L.ScriptCondition.blockID);
            int construct = memory.I32(prerequisite + L.ScriptCondition.constructID);
            bool wanted = memory.U8(prerequisite + L.ScriptCondition.fireOnTrue) != 0;
            // Source accepts any matching stack entry, rather than only the last.
            if (!outcomes.Any(x => x.Block == block && x.Construct == construct && x.Fired == wanted))
                return false;
            prerequisite = memory.U32(prerequisite + L.ScriptCondition.next);
        }
        return true;
    }
}
