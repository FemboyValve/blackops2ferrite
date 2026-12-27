using System.Numerics;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

// The local pose of an actor's server DObj: DObjCalcSkel's DObjCalcAnim (t6zm, MP 00449710) over the actor's animation
// tree (G_DObjUpdate binds actorInfo's tree to the DObj). Each model's bones as CalcSkelRootBones / CalcSkelNonRootBones
// take them: the animated rotation, and the animated translation, to which a bone behind the model's roots adds
// XModel.trans. The bone names are the server's animation strings (the names the tree's parts were loaded with).
internal sealed partial class T6ServerGame
{
    readonly Dictionary<uint, (uint[] Names, T6XAnimModel Model, float[] Trans)> actorXAnimModels_ = [];
    readonly T6XAnimCalcAnimInfo actorXAnimCalc_ = new();
    static readonly uint[] ActorAllParts = [~0u, ~0u, ~0u, ~0u, ~0u];

    (uint[] Names, T6XAnimModel Model, float[] Trans) ActorXAnimModel(uint header)
    {
        if (actorXAnimModels_.TryGetValue(header, out var existing)) return existing;
        var memory = Database.Memory;
        int bones = memory.U8(header + L.XModel.numBones), roots = memory.U8(header + L.XModel.numRootBones);
        uint names = memory.U32(header + L.XModel.field5_0x8), quats = memory.U32(header + L.XModel.field7_0x10);
        var boneNames = new uint[bones];
        for (int bone = 0; bone < bones; ++bone)
        {
            ushort name = memory.U16(names + (uint)bone * 2);
            boneNames[bone] = name == 0 ? 0 : ZombieAnimationString(Database.ScriptString(name));
        }
        var local = new short[(bones - roots) * 4];
        for (int i = 0; i < local.Length; ++i) local[i] = memory.I16(quats + (uint)i * 2);
        uint localTrans = memory.U32(header + L.XModel.field8_0x14);
        var trans = new float[(bones - roots) * 3];
        for (int i = 0; i < trans.Length; ++i) trans[i] = memory.F32(localTrans + (uint)i * 4);
        var model = (boneNames, new T6XAnimModel { NumBones = bones, NumRootBones = roots, LocalQuats = local }, trans);
        actorXAnimModels_.Add(header, model);
        return model;
    }

    // The DObj as the XAnim code reads it: the tree, and each model's bone names and shape.
    T6XAnimDObj ActorXAnimDObj(T6ServerDObj dobj, T6XAnimTree tree)
    {
        var parts = dobj.Models.Select(ActorXAnimModel).ToArray();
        return new T6XAnimDObj
        {
            Tree = tree, EntNum = dobj.Entity + 1,
            ModelBoneNames = parts.Select(part => part.Names).ToArray(),
            Models = parts.Select(part => part.Model).ToArray(),
        };
    }

    // Null when the DObj has no actor tree or the tree holds no animation (the model then keeps its bind pose).
    T6BoneSample[][]? ActorDObjLocals(T6ServerDObj dobj)
    {
        if (dobj.ActorAnimationTree is not { Children: not 0 } tree) return null;
        var parts = dobj.Models.Select(ActorXAnimModel).ToArray();
        var obj = ActorXAnimDObj(dobj, tree);
        float[] mat = new float[obj.NumBones * 8];
        T6XAnimCalc.DObjCalcAnim(obj, ActorAllParts, actorXAnimCalc_, mat);
        var result = new T6BoneSample[parts.Length][];
        int flat = 0;
        for (int model = 0; model < parts.Length; ++model)
        {
            var (_, shape, trans) = parts[model];
            var locals = result[model] = new T6BoneSample[shape.NumBones];
            for (int bone = 0; bone < locals.Length; ++bone, ++flat)
            {
                // DObjAnimMat: quat[4], trans[3], transWeight.
                int at = flat * 8;
                var translation = new Vector3(mat[at + 4], mat[at + 5], mat[at + 6]);
                int behind = bone - shape.NumRootBones;
                if (behind >= 0) translation = new(trans[behind * 3] + translation.X, trans[behind * 3 + 1] + translation.Y, trans[behind * 3 + 2] + translation.Z);
                locals[bone] = new(translation, new(mat[at], mat[at + 1], mat[at + 2], mat[at + 3]));
            }
        }
        return result;
    }
}
