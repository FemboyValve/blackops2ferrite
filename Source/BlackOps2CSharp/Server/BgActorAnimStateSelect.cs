namespace T6.Game;

// The BG side of the AnimStateDef tables (aiIndexMap, t6zm 0103db38) as BG_AnimStateDef_SetNewAnimationState
// (t6zm 00792d60) reads them for either side: the state row of entityState un2 (+0x90, with bit 0x100 masked), its
// substate (+0x92), the substate's animation, the state's notify name and its restart flag (flags bit 0). The tables are
// one process global in retail, loaded by the server's precache (GZombieAnimState.cs); the client reads the same ones.
internal sealed partial class T6ServerGame
{
    internal readonly record struct ActorAnimStateRow(ushort Animation, ushort Notify, bool Restart);

    internal ActorAnimStateRow BG_ActorAnimStateRow(byte aiType, int state, int sub)
    {
        // A remote client's content shell has no server init to run LoadZombieAnimStateDefs: the client's BG_AnimStateDef_Load.
        if (IsClientContentShell && zombieAiAnimDefs.TryGetValue(aiType, out var pending) && pending.States == null)
            LoadZombieAnimStateDef(pending);
        if (!zombieAiAnimDefs.TryGetValue(aiType, out var definition) || definition.States == null)
            throw Trap(0x00792db9, $"BG_AnimStateDef_SetNewAnimationState: AI type {aiType} has no loaded AnimStateDef");
        int index = state & ~0x100;
        if ((uint)index >= (uint)definition.States.Length)
            throw Trap(0x00792dcf, $"BG_AnimStateDef_SetNewAnimationState: state {index} is outside the AnimStateDef");
        var row = definition.States[index];
        if ((uint)sub >= (uint)row.SubStates.Length)
            throw Trap(0x00792ddc, $"BG_AnimStateDef_SetNewAnimationState: substate {sub} is outside state {index}");
        return new(row.SubStates[sub].Animation, row.Notify, (row.Flags & 1) != 0);
    }
}
