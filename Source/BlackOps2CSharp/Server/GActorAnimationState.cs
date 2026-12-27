using T6.Content;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    sealed class ActorAnimationLerp
    {
        internal int Animating, State;
        internal bool Retired;
    }

    // Whole paired004d4d40, including integer bAnimating (not restricted to1).
    static bool Actor_AnimationStateChanged(T6XAnimTree? tree, ActorAnimationLerp lerp, int state) =>
        state != lerp.State || ((state & ~0x100) != 0 &&
            (lerp.Animating == 0 || (tree != null && tree.Children == 0)));

    // Whole00507260->0040b370 server owner. ActorInfo is retained with the
    // constructor's tree rather than a fabricated native process pointer.
    // PostThink004b5881 is the eventual consumer; no partial Think is installed.
    void BG_Actor_UpdateAnimationState(int localClient, uint entity)
    {
        if (localClient != -1 || (env_.SessionModeState() & 0x10) == 0)
            throw Trap(0x00507260, "Actor animation: client-local/dog owner is not ported");
        uint actor = mem.U32(entity + GL.gentity_t.actor);
        if (actor == 0 || !activeActorOwners.TryGetValue(actor, out var owner) ||
            mem.U32(actor + 4) != entity || (mem.U32(actor) & 1) == 0 || owner.Lerp.Retired)
            throw Trap(0x0040b370, "Actor animation: reciprocal active constructor owner is missing");
        int state = mem.I16(entity + 0x90);
        if (!Actor_AnimationStateChanged(owner.Tree, owner.Lerp, state)) return;
        BG_AnimStateDef_SetNewAnimationState(entity, owner, state);
    }

    // Whole paired00792d60. Unsupported admission is completed before the
    // original clear/complete-weight/time/lerp mutation sequence.
    void BG_AnimStateDef_SetNewAnimationState(uint entity, ActiveActorOwner owner, int newState)
    {
        int number = mem.I32(entity + GE.s_number);
        var dobj = Com_GetServerDObj(number);
        if (dobj == null) return; // Genuine TLS GetDObj no-object no-write arm.
        var tree = dobj.ActorAnimationTree;
        if (!ReferenceEquals(tree, owner.Tree) || tree == null ||
            !ReferenceEquals(tree.Pool, ActorAnimationPool))
            throw Trap(0x00792d99, "Actor animation: DObj has a foreign retained tree/pool");
        int type = mem.U16(entity + 0x6a) & 0xff;
        int index = mem.I16(entity + 0x90) & ~0x100;
        if (!zombieAiAnimDefs.TryGetValue(type, out var definition) || definition.States == null ||
            !ReferenceEquals(ZombieScriptAnims(definition.TreeIndex), tree.Anims) ||
            (uint)index >= definition.States.Length)
            throw Trap(0x00792db9, "Actor animation: authored ASD/state/tree binding is missing");
        var state = definition.States[index];
        int sub = mem.U8(entity + 0x92);
        if ((uint)sub >= state.SubStates.Length)
            throw Trap(0x00792dd9, "Actor animation: authored substate is out of range");
        uint anim = state.SubStates[sub].Animation;
        bool restart = (state.Flags & 1) != 0;
        _ = sl.SL_ConvertToString(state.Notify);
        if (env_.DemoPlaybackInitialized == null || env_.DemoPlaybackInitialized())
            throw Trap(0x004a0b30, "Actor animation: initialized demo jump-time owner is not ported");
        //004a0b47 returns literal00c4770c (-1) without playback.00477de0
        //reads CLIENT rates even at localClient=-1; x87 JBE skips unordered.
        float jump = -1f, rate = T6EntityAnimRates.For(Database).Client(number);
        float blend = rate > 0f ? 0.2f / rate : 0.2f;
        var obj = Actor_AnimationStatePreflight(tree, dobj, anim, restart, blend);
        tree.XAnimClearTreeGoalWeights(0, blend);
        tree.XAnimSetCompleteGoalWeight(obj, anim, 1f, blend, rate, state.Notify, 2, restart, -1);
        if (jump >= 0f) tree.XAnimSetTime(anim, jump, -1);
        owner.Lerp.Animating = 1;
        owner.Lerp.State = newState;
    }

    // The authored leaf bone-name table of one animation set and, per model, the SL identity of each of the model's bone names.
    // Valid while the set's leaf entries keep the same bone-name arrays (Matches); a set that gained or lost a leaf is rebuilt.
    sealed class AnimationAdmission(uint[]?[] leafBoneNames, Dictionary<string, uint> stringIds)
    {
        readonly Dictionary<uint, uint[]> models = [];

        internal bool Matches(T6XAnims anims)
        {
            if (anims.Size != leafBoneNames.Length)
                return false;
            for (int i = 0; i < leafBoneNames.Length; ++i)
            {
                ref readonly var entry = ref anims.Entries[i];
                if (!ReferenceEquals(entry.NumAnims != 0 ? null : entry.Parts?.BoneNames, leafBoneNames[i]))
                    return false;
            }
            return true;
        }

        internal uint[] Names(uint model, Func<uint, string?[]> boneNames)
        {
            if (models.TryGetValue(model, out uint[]? ids))
                return ids;
            return models[model] = boneNames(model).Select(name => name != null && stringIds.TryGetValue(name, out uint id) ? id : 0u).ToArray();
        }
    }

    readonly System.Runtime.CompilerServices.ConditionalWeakTable<T6XAnims, AnimationAdmission> animationAdmissions = new();

    AnimationAdmission Actor_AnimationAdmission(T6XAnims anims)
    {
        if (animationAdmissions.TryGetValue(anims, out var cached) && cached.Matches(anims))
            return cached;
        var leaves = new uint[]?[anims.Size];
        var stringIds = new Dictionary<string, uint>(StringComparer.Ordinal);
        for (int i = 0; i < leaves.Length; ++i)
        {
            var entry = anims.Entries[i];
            if (entry.NumAnims != 0) continue;
            if (entry.Parts == null || entry.Parts.BoneNames.Length > 255)
                throw Trap(0x0057a560, "Actor animation: authored leaf/map owner is missing");
            leaves[i] = entry.Parts.BoneNames;
            foreach (uint id in entry.Parts.BoneNames)
                stringIds.TryAdd(S(sl.SL_ConvertToString(id)), id);
        }
        var built = new AnimationAdmission(leaves, stringIds);
        animationAdmissions.AddOrUpdate(anims, built);
        return built;
    }

    T6XAnimDObj Actor_AnimationStatePreflight(T6XAnimTree tree, T6ServerDObj dobj,
        uint anim, bool restart, float blend)
    {
        var anims = tree.Anims;
        if (anim >= anims.Size || anims.Entries[0].NumAnims == 0)
            throw Trap(0x00792ddc, "Actor animation: authored animation/root is invalid");
        // Resolve full parent chain before clear mutates a live goal. Genuine
        // XAnim traversal has16 stack levels; malformed/cyclic trees refuse.
        var chain = new List<uint>();
        for (uint n = anim; ; n = anims.Entries[n].Parent)
        {
            if (n >= anims.Size || chain.Contains(n) || chain.Count == 16)
                throw Trap(0x0057a560, "Actor animation: invalid authored parent hierarchy");
            chain.Add(n);
            if (n == 0) break;
        }
        // Translate the resident XModel's own names into already retained SL identities. Unmatched names cannot match any
        // authored animation. No interning/refcount/bucket mutation occurs during admission. The name table of an animation
        // set and the translation of each model are pure functions of retained zone data, so they are built once per set
        // (AnimationAdmission) instead of re-walking every authored leaf's bone names per setter call.
        var admission = Actor_AnimationAdmission(anims);
        var names = new uint[dobj.Models.Length][];
        for (int m = 0; m < names.Length; ++m)
            names[m] = admission.Names(dobj.Models[m], XModelBoneNames);
        if (names.Sum(model => model.Length) > 160)
            throw Trap(0x0057a560, "Actor animation: DObj bone-map domain exceeds160");
        var infos = new List<T6XAnimInfo>();
        var visited = new HashSet<uint>();
        var work = new Stack<(uint Index, int Depth, uint Parent)>();
        if (tree.Children != 0) work.Push((tree.Children, 0, 0));
        while (work.Count != 0)
        {
            var (infoIndex, depth, parent) = work.Pop();
            if (!visited.Add(infoIndex) || depth >= 16)
                throw Trap(0x0057a560, "Actor animation: invalid retained info hierarchy");
            var info = tree.Pool[infoIndex]; infos.Add(info);
            if (info.Parent != parent)
                throw Trap(0x0057a560, "Actor animation: retained info parent is not reciprocal");
            if (info.Next != 0) work.Push((info.Next, depth, parent));
            if (info.Children != 0) work.Push((info.Children, depth + 1, infoIndex));
        }
        foreach (var info in infos)
        {
            if (info.AnimIndex >= anims.Size)
                throw Trap(0x0057a560, "Actor animation: retained info has foreign animation");
            if (info.NotifyName != 0) _ = sl.SL_ConvertToString(info.NotifyName);
            if (info.AnimToModel != 0) _ = tree.Pool.Strings.Bytes(info.AnimToModel).Length;
        }
        int needed = 0;
        uint existing = tree.XAnimGetInfoIndex(anim);
        if (existing == 0)
            needed = chain.Count(n => tree.XAnimGetInfoIndex(n) == 0);
        else if (restart)
        {
            uint restartRoot = existing;
            for (uint n = existing; n != 0; n = tree.Pool[n].Parent)
                if (anims.Entries[tree.Pool[n].AnimIndex].NumAnims != 0 &&
                    (anims.Entries[tree.Pool[n].AnimIndex].Flags & T6XAnimFlags.SyncRoot) != 0)
                { restartRoot = n; break; }
            var info = tree.Pool[restartRoot];
            bool resets = info.AnimToModel != 0 ||
                (anims.Entries[info.AnimIndex].Flags & T6XAnimFlags.SyncRoot) != 0;
            if (resets && (info.CurrentAnimTime != 0f || info.CycleCount != 0) &&
                info.CycleCount == info.OldCycleCount && blend != 0f && info.Weight != 0f)
            {
                var pending = new Stack<uint>(); pending.Push(restartRoot);
                while (pending.Count != 0)
                {
                    var child = tree.Pool[pending.Pop()]; ++needed;
                    for (uint n = child.Children; n != 0; n = tree.Pool[n].Next) pending.Push(n);
                }
            }
        }
        if (tree.Pool.FreeCount < needed)
            throw Trap(0x0057a560, "Actor animation: pool cannot admit complete setter before mutation");
        return new T6XAnimDObj { Tree = tree, EntNum = dobj.Entity + 1, ModelBoneNames = names };
    }
}
