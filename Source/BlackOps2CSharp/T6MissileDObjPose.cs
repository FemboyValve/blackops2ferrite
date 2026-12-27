using T6.Content.Loader;

namespace T6.Game;

internal static class T6MissileDObjPose
{
    // CG_PreProcess_GetDObj builds an untagged model pair; DObjCalcBaseAnim's
    // duplicate mask melds shared names before calculating child transforms.
    internal static Dictionary<string, (System.Numerics.Vector3 Position, System.Numerics.Quaternion Rotation)>[]
        BindPoses(XAssetDatabase database, T6PlayerPoseSampler sampler, uint[] headers, T6.Content.T6BoneSample[][]? animated = null)
    {
        var models = headers.Select(sampler.Model).ToArray();
        var names = new ushort[headers.Length][];
        for (int model = 0; model < headers.Length; ++model)
        {
            names[model] = new ushort[models[model].Bones.Count];
            uint table = database.Memory.U32(headers[model] + L.XModel.field5_0x8);
            for (int bone = 0; bone < names[model].Length; ++bone)
                names[model][bone] = database.Memory.U16(table + (uint)bone * 2);
        }
        int[][] duplicates = T6DObjPose.DuplicateSources(names, Enumerable.Repeat((byte)0xff, headers.Length).ToArray());
        var flat = new List<T6DObjAnimMat>(160);
        var result = new Dictionary<string, (System.Numerics.Vector3, System.Numerics.Quaternion)>[headers.Length];
        for (int model = 0; model < headers.Length; ++model)
        {
            // DObjCalcAnim's locals when the missile's animation tree plays (useanimtree on a deployed weapon).
            var local = animated?[model] ?? sampler.BaseLocals(headers[model]);
            var raw = new T6DObjAnimMat[local.Length];
            result[model] = [];
            for (int bone = 0; bone < local.Length; ++bone)
            {
                int duplicate = duplicates[model][bone], parent = models[model].Bones[bone].Parent;
                raw[bone] = duplicate >= 0 ? flat[duplicate] : parent < 0 ? T6DObjPose.Root(local[bone]) : T6DObjPose.Child(raw[parent], local[bone]);
                flat.Add(raw[bone]);
                var neutral = raw[bone].ToNeutral();
                result[model].Add(models[model].Bones[bone].Name, (neutral.Translation, neutral.Rotation));
            }
        }
        return result;
    }
}
