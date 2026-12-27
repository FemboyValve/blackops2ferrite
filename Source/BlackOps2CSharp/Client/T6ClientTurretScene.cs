using System.Buffers.Binary;
using T6.Content;

namespace T6.Game;

// The turret half of the received cgame models (T6ClientScriptWorld.ModelScene.cs / T6ReceivedCgameModelScene.cs): the
// DObj CG_Turret (t6mp 007a2df0) gives an ET_TURRET packet entity and the bone controllers CG_DoControllers (004445f0)
// runs for it, from the functions of T6ClientTurret.cs. The entity's pose is the resolver's (the scene registers as the
// pose owner of eType 0xb beside 0 and 6): CG_CalcEntityLerpPositions' interpolation and link.
//
// Not here (Docs/T6VehiclePort.md): a carried turret's placement pose (Turret_PlaceTurret_Client), CG_Turret's
// first-person hide of a scoped turret, the effects and sounds. A hidden turret is composed invisible, where retail
// leaves its DObj as it was.
internal sealed partial class T6ClientScriptWorld
{
    /// <summary>The entity types whose client DObj the received-model scene composes: CG_General, CG_ScriptMover, CG_Turret.</summary>
    // CG_General (0), CG_ScriptMover (6), CG_Turret (11), CG_Vehicle / Helicopter / Plane (12..15), and CG_Actor / CG_ActorCorpse (16, 18).
    internal static bool OwnsReceivedModel(int type) =>
        type is 0 or 6 or T6ClientTurret.EntityType or 12 or 13 or 14 or 15 or ActorEntityType or ActorCorpseEntityType;

    sealed class TurretCent
    {
        internal int Generation;
        internal T6ClientTurretPose Pose;
        internal int MinigunTime = int.MinValue;
        internal T6ClientModelScene.Model[]? Models;
        internal T6SkeletalModel[] Skeletons = [];
        internal T6ClientTurretTags Tags;
    }
    readonly Dictionary<int, TurretCent> turretCents = [];
    readonly T6DObjControl[] turretControls = new T6DObjControl[160];
    readonly T6DObjAnimMat[] turretFlat = new T6DObjAnimMat[160];
    static readonly byte[] noPlayerState = new byte[GL.playerState_s.Size];

    // ===== t6mp 007a2df0: CG_Turret, the models of the DObj (007a2e40..007a2f28) =====
    // Nothing for a weapon without a definition. The entity's model (cgs.gameModels[nextState.index]); the viewer
    // T6ClientTurret.UsesAlternateModel describes gets the weapon's worldModel[1] ahead of it.
    void AddTurretModels(byte[] image, List<T6ClientModelScene.Model> models)
    {
        uint weapon = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.weapon));
        // Weapon index 0 is the null weapon (the port's definition table has no entry for it): no second world model.
        T6WeaponDef? def = (weapon & 0xff) == 0 ? null : game.WeaponDefs.Def(weapon);          // 007a2e40 005846f0
        byte[] ps = predictedPlayerState ?? noPlayerState;
        var cg = engine.cgArray ?? throw new InvalidOperationException("Model selection has no cgame owner.");
        uint alternate = def == null || def.worldModel == 0 ? 0 : game.Database.Memory.U32(def.worldModel + 4);
        // BG_HasPerk(&cg.predictedPlayerState, 0x36) (007a2e99 00603d00): perks[1] bit 0x16.
        bool perk = (BinaryPrimitives.ReadUInt32LittleEndian(ps.AsSpan(GL.playerState_s.perks + 4)) >> (0x36 - 32) & 1) != 0;
        if (T6ClientTurret.UsesAlternateModel(image, alternate != 0, perk,
            BinaryPrimitives.ReadUInt32LittleEndian(ps.AsSpan(GL.playerState_s.otherFlags)), cg.clientNum, cg.clientinfo[cg.clientNum].team))
            models.Add(new(alternate));
        int index = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.index));
        if (index != 0) models.Add(new(ReceivedModel(index)));
    }

    /// <summary>
    /// CG_Turret_PreControllers (0040d390), CG_Turret_UpdateMinigun (0079e790) and CG_Turret_DoControllers (007b7830) for
    /// a composed turret: the description with the controlled bone locals. <paramref name="baseLocals"/>: a model's
    /// locals without an animation (DObjCalcBaseAnim).
    /// </summary>
    internal T6ClientModelScene.Description TurretControllers(T6ClientModelScene.Description description,
        Func<uint, T6SkeletalModel> skeleton, Func<uint, T6BoneSample[]> baseLocals)
    {
        if (description.Models.Length == 0 || !cgameModelMotion.TryGetValue(description.Entity, out var motion)) return description;
        if (!turretCents.TryGetValue(description.Entity, out var cent) || cent.Generation != description.Generation)
            turretCents[description.Entity] = cent = new() { Generation = description.Generation };
        if (!ReferenceEquals(cent.Models, description.Models) && (cent.Models == null || !cent.Models.AsSpan().SequenceEqual(description.Models)))
        {
            cent.Skeletons = new T6SkeletalModel[description.Models.Length];
            for (int m = 0; m < cent.Skeletons.Length; ++m) cent.Skeletons[m] = skeleton(description.Models[m].Header);
            cent.Tags = T6ClientTurretTags.Find(cent.Skeletons);
        }
        cent.Models = description.Models;
        byte[] ps = predictedPlayerState ?? noPlayerState;
        byte[] next = motion.Current.Image;
        // cg.frameInterpolation: the fraction CG_InterpolateEntityPosition uses (EvaluatedCGameModelPose).
        float alpha = FrameLerp.FrameInterpolation;
        T6ClientTurret.PreControllers(ref cent.Pose, motion.Previous.Image, next, ps, ClientTime, alpha);
        // Once a cgame frame (the scene is brought up to date more than once in a frame).
        if (cent.MinigunTime != ClientTime)
        {
            cent.MinigunTime = ClientTime;
            uint weapon = BinaryPrimitives.ReadUInt32LittleEndian(next.AsSpan(GL.entityState_s.weapon));
            T6WeaponDef? def = (weapon & 0xff) == 0 ? null : game.WeaponDefs.Def(weapon);
            T6ClientTurret.UpdateMinigun(ref cent.Pose, next, def != null && T6BgWeapons.GetFireType(game.WeaponDefs, weapon) == 7,
                def?.iSpinUpTime ?? 0, def?.iSpinDownTime ?? 0, def?.spinRate ?? 0, xanimFrametime);
        }
        Array.Clear(turretControls);
        T6ClientTurret.DoControllers(cent.Pose, description.Angles, cent.Tags, turretControls);
        var locals = new T6BoneSample[description.Models.Length][];
        int first = 0;
        for (int m = 0; m < locals.Length; ++m)
        {
            // The entity's animation tree poses the bones the controllers leave alone.
            locals[m] = (T6BoneSample[])(description.AnimatedLocals?[m] ?? baseLocals(description.Models[m].Header)).Clone();
            if (first + locals[m].Length > turretFlat.Length) return description;               // more bones than a DObj holds
            T6ClientTurret.ApplyControls(cent.Skeletons[m], locals[m], turretControls, turretFlat, first);
            first += locals[m].Length;
        }
        return description with { AnimatedLocals = locals };
    }

    void ClearTurretCents() => turretCents.Clear();
}
