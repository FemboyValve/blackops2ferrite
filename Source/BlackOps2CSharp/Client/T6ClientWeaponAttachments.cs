using System.Numerics;

namespace T6.Game;

/// <summary>
/// Client-side weapon attachment runtime and shader constants (recovered cg_weapon_attachments.obj and
/// cg_weapon_options.obj: CG_RangeFinderEnabled 004b0200, CG_RangeFinderUpdate 004b02c0,
/// CG_SetRangeFinderShaderConstants 004b4940, CG_SetWeaponSharedShaderConstants 004b49c0,
/// CG_SetWeaponHeatConstants 004b4a80, CG_SetWeaponMMSConstants 004b4bd0, WeaponDobjInfo 004b3b50,
/// WeaponOptions::SetupWeaponOptionsRender 004b4250).
/// </summary>
internal static class T6ClientWeaponAttachments
{
    public const int AttachmentAcog = 1;
    public const int AttachmentDualOptic = 3;
    public const int AttachmentHolo = 13;
    public const int AttachmentLongBreath = 16;
    public const int AttachmentMms = 18;
    public const int AttachmentRangeFinder = 19; // 0x13
    public const int AttachmentReflex = 20;
    public const int AttachmentTacKnife = 28;

    public const int PerkColdBlooded = 0x2a;
    public const float RangeFinderTraceLength = 8192.0f; // __real_46000000
    public const float InchesToFeet = 1.0f / 12.0f;      // __real_3daaaaab

    /// <summary>WeaponDobjInfo slot (cg_weapon_options.cpp).</summary>
    internal enum WeaponSlot
    {
        Held = 0,
        Stowed = 1,
        Melee = 2,
    }

    /// <summary>WeaponOptions::SetReticle ReticleType (cg_weapon_options.cpp 004b4250).</summary>
    internal enum ReticleType
    {
        Reflex = 0,
        Rmr = 1,
        Acog = 2,
        Holo = 3,
        ComboUp = 4,
        ComboDown = 5,
        LongBreath = 6,
    }

    /// <summary>One entry in WeaponDobjInfo.modelMasks[8] (cg_weapon_options.cpp).</summary>
    internal struct ModelMaskEntry
    {
        public WeaponSlot Slot;
        public bool IsWeapon;
        public T6WeaponDef? WeaponDef;
        public T6WeaponAttachmentUnique? AttachmentUnique;
        public uint DObjModelMask;
    }

    /// <summary>
    /// WeaponDobjInfo (cg_weapon_options.cpp): tracks which DObj model indices belong to held, stowed, and melee
    /// weapons/attachments so camos, clan tags, heat constants, and optic reticles target the exact models.
    /// </summary>
    internal sealed class WeaponDobjInfo
    {
        public readonly ModelMaskEntry[] ModelMasks = new ModelMaskEntry[8];
        public int NumModelMasks;
        public WeaponSlot AddingSlot;
        public int LastAddedModel = -1;

        public void Reset(WeaponSlot initialSlot = WeaponSlot.Held)
        {
            NumModelMasks = 0;
            AddingSlot = initialSlot;
            LastAddedModel = -1;
        }

        public void AddWeapon(T6WeaponDef def, uint modelMask)
        {
            if (NumModelMasks >= ModelMasks.Length) return;
            ModelMasks[NumModelMasks] = new ModelMaskEntry
            {
                Slot = AddingSlot,
                IsWeapon = true,
                WeaponDef = def,
                DObjModelMask = modelMask,
            };
            LastAddedModel = NumModelMasks++;
        }

        public void AddMelee(T6WeaponDef def, uint modelMask)
        {
            var prev = AddingSlot;
            AddingSlot = WeaponSlot.Melee;
            AddWeapon(def, modelMask);
            AddingSlot = prev;
        }

        public void AddStowed(T6WeaponDef def, uint modelMask)
        {
            var prev = AddingSlot;
            AddingSlot = WeaponSlot.Stowed;
            AddWeapon(def, modelMask);
            AddingSlot = prev;
        }

        public void OrBaseAttachmentMask(int modelIndex)
        {
            if (LastAddedModel >= 0 && LastAddedModel < NumModelMasks)
                ModelMasks[LastAddedModel].DObjModelMask |= 1u << (modelIndex & 31);
        }

        public void AddAttachmentUnique(T6WeaponAttachmentUnique unique, int modelIndex, bool hasAdditional)
        {
            if (NumModelMasks >= ModelMasks.Length) return;
            var slot = unique.attachmentType == AttachmentTacKnife ? WeaponSlot.Melee : AddingSlot;
            uint mask = (hasAdditional ? 3u : 1u) << (modelIndex & 31);
            ModelMasks[NumModelMasks] = new ModelMaskEntry
            {
                Slot = slot,
                IsWeapon = false,
                AttachmentUnique = unique,
                DObjModelMask = mask,
            };
            LastAddedModel = NumModelMasks++;
        }

        /// <summary>WeaponDobjInfo::GetWeapon (004b3b50).</summary>
        public T6WeaponDef? GetWeapon(WeaponSlot slot)
        {
            for (int i = 0; i < NumModelMasks; ++i)
                if (ModelMasks[i].IsWeapon && ModelMasks[i].Slot == slot)
                    return ModelMasks[i].WeaponDef;
            return null;
        }

        public uint GetSlotModelMask(WeaponSlot slot)
        {
            uint mask = 0;
            for (int i = 0; i < NumModelMasks; ++i)
                if (ModelMasks[i].Slot == slot)
                    mask |= ModelMasks[i].DObjModelMask;
            return mask;
        }
    }

    /// <summary>
    /// cg_t rangefinder fields (cg_weapon_attachments.cpp 004b02c0): updated per view frame when Target Finder
    /// (ATTACHMENT_RANGEFINDER) is equipped and ADS is complete.
    /// </summary>
    internal struct RangeFinderState
    {
        public Vector3 TraceHitPos;
        public int TraceHitDistance;
        public bool TraceHitEnemy;
        public bool TimerActive;
        public int StartTime;
    }

    /// <summary>Trace result for <see cref="UpdateRangeFinder"/>.</summary>
    internal readonly record struct RangeFinderTraceHit(bool Hit, Vector3 HitPos, bool IsEnemy, bool TargetHasColdBlooded);

    /// <summary>
    /// CG_RangeFinderEnabled (004b0200): true when <paramref name="weapon"/> has ATTACHMENT_RANGEFINDER (19) and
    /// <paramref name="adsFrac"/> == 1.0f.
    /// </summary>
    internal static bool RangeFinderEnabled(IT6WeaponDefs defs, uint weapon, float adsFrac) =>
        HasRangeFinderAttachment(defs, weapon) && adsFrac == 1.0f;

    /// <summary>Retail bit check from CG_RangeFinderEnabled / CG_RangeFinderUpdate (004b0244).</summary>
    internal static bool HasRangeFinderAttachment(IT6WeaponDefs defs, uint weapon)
    {
        if ((weapon & 0xff) == 0) return false;
        var variant = defs.Variant(weapon);
        if (defs.AttachmentOrNull(weapon, 0) is null && (variant.iAttachments & 0x80000) != 0)
            return true;
        return ((weapon & 0x3f00u) == 0x1300u) ||
               ((weapon & 0xfc000u) == 0x4c000u) ||
               ((weapon & 0x3f00000u) == 0x1300000u);
    }

    /// <summary>
    /// CG_RangeFinderUpdate (004b02c0): traces 8192 units along view axis, computes integer distance in feet,
    /// checks Cold Blooded (perk 0x2a) and min enemy spotting distance, updates timer and triggers loop sound.
    /// </summary>
    internal static bool UpdateRangeFinder(IT6WeaponDefs defs, uint weapon, float adsFrac, uint otherFlags, int time,
        Vector3 viewOrg, Vector3 viewForward, int minEnemySpottingDist,
        Func<Vector3, Vector3, RangeFinderTraceHit> trace, ref RangeFinderState state)
    {
        if (!HasRangeFinderAttachment(defs, weapon)) return false;
        if (adsFrac != 1.0f)
        {
            state.TimerActive = false;
            return false;
        }
        Vector3 end = viewOrg + viewForward * RangeFinderTraceLength;
        var hit = trace(viewOrg, end);
        state.TraceHitEnemy = false;
        if (hit.Hit)
        {
            state.TraceHitPos = hit.HitPos;
            if (hit.IsEnemy && !hit.TargetHasColdBlooded)
                state.TraceHitEnemy = true;
        }
        Vector3 delta = state.TraceHitPos - viewOrg;
        int distFeet = (int)((double)MathF.Sqrt(delta.LengthSquared()) * (double)InchesToFeet);
        if (distFeet == 0)
        {
            state.TimerActive = false;
            return false;
        }
        state.TraceHitDistance = distFeet;
        if (!state.TraceHitEnemy)
        {
            state.TimerActive = false;
            return false;
        }
        bool withinSpotDist = distFeet != -1 && (minEnemySpottingDist < 0 || distFeet < minEnemySpottingDist);
        if (!state.TimerActive && withinSpotDist)
        {
            state.TimerActive = true;
            state.StartTime = time;
        }
        bool playLoopSound = false;
        bool empActive = ((otherFlags >> 6) & 1u) != 0;
        if (!empActive && state.TimerActive && time > state.StartTime)
            playLoopSound = true;
        if (state.TimerActive && !withinSpotDist)
            state.TimerActive = false;
        return playLoopSound;
    }

    /// <summary>
    /// CG_SetWeaponSharedShaderConstants (004b49c0): writes weaponParam0 (0xb3) x=ammoCounter, y=emp(0|1), w=adsRatio.
    /// </summary>
    internal static void SetWeaponSharedShaderConstants(T6ClientShaderConstantSet set, int ammoCounter, uint otherFlags, float adsRatio)
    {
        int slot = AllocConstant(set, "weaponParam0");
        if (slot < 0) return;
        var v = set.Value[slot];
        v.X = ammoCounter;
        v.Y = ((otherFlags >> 6) & 1u) != 0 ? 1.0f : 0.0f;
        v.W = adsRatio;
        set.Value[slot] = v;
    }

    /// <summary>
    /// CG_SetRangeFinderShaderConstants (004b4940): writes weaponParam0 (0xb3) z=1.0 when an enemy is spotted and timer elapsed.
    /// </summary>
    internal static void SetRangeFinderShaderConstants(T6ClientShaderConstantSet set, in RangeFinderState rf, int time)
    {
        int slot = AllocConstant(set, "weaponParam0");
        if (slot < 0) return;
        bool active = rf.TraceHitEnemy && rf.TraceHitDistance != -1 && rf.TimerActive && time > rf.StartTime;
        var v = set.Value[slot];
        v.Z = active ? 1.0f : 0.0f;
        set.Value[slot] = v;
    }

    /// <summary>
    /// CG_SetWeaponHeatConstants (004b4a80): writes weaponParam3 (0xb6) x=normalizedHeat (player weaponHeat / 255 or turret heatVal).
    /// </summary>
    internal static void SetWeaponHeatConstants(T6ClientShaderConstantSet set, float normalizedHeat)
    {
        int slot = AllocConstant(set, "weaponParam3");
        if (slot < 0) return;
        var v = set.Value[slot];
        v.X = normalizedHeat;
        set.Value[slot] = v;
    }

    /// <summary>
    /// CG_SetWeaponMMSConstants (004b4bd0): writes weaponParam4 (0xb7) (offset.x, offset.y, 1/scale.x, 1/scale.y).
    /// </summary>
    internal static void SetWeaponMmsConstants(T6ClientShaderConstantSet set, Vector2 sonarViewOffset, Vector2 sonarViewScale)
    {
        int slot = AllocConstant(set, "weaponParam4");
        if (slot < 0) return;
        float invX = sonarViewScale.X != 0f ? 1.0f / sonarViewScale.X : 0f;
        float invY = sonarViewScale.Y != 0f ? 1.0f / sonarViewScale.Y : 0f;
        set.Value[slot] = new Vector4(sonarViewOffset.X, sonarViewOffset.Y, invX, invY);
    }

    /// <summary>
    /// WeaponOptions::SetupWeaponOptionsRender (004b4250): maps an optic attachment unique to the reticle slot(s)
    /// driven by renderOptions bits 7..12.
    /// </summary>
    internal static ReadOnlySpan<ReticleType> ResolveReticleTypes(int attachmentType, string? viewModelName) => attachmentType switch
    {
        AttachmentReflex => viewModelName is not null && viewModelName.Contains("t6_attach_optic_rmr_view", StringComparison.Ordinal)
            ? [ReticleType.Rmr] : [ReticleType.Reflex],
        AttachmentAcog => [ReticleType.Acog],
        AttachmentHolo => [ReticleType.Holo],
        AttachmentDualOptic => [ReticleType.ComboUp, ReticleType.ComboDown],
        AttachmentLongBreath => [ReticleType.LongBreath],
        _ => [],
    };

    static int AllocConstant(T6ClientShaderConstantSet set, string name)
    {
        int index = set.Alloc(System.Text.Encoding.Latin1.GetBytes(name));
        return (uint)index < T6ClientShaderConstantSet.Count && (set.Used & (1 << index)) != 0 ? index : -1;
    }
}
