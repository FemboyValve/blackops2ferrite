using T6.Content;

namespace T6.Game;

/// <summary>
/// The game's host of the player animation script: BG_AnimScriptAnimation / BG_AnimScriptEvent as the pmove calls them. It
/// owns the per-client condition state, adapts the managed playerState and usercmd to the evaluators' inputs
/// (T6AnimPmoveInput) and the weapon definitions to their lookups (IT6AnimEvalEnvironment), and plays the chosen commands into
/// the playerState's legs / torso animation (T6BgPlayAnim). The script data comes from the plugin
/// (T6PlayerAnimScript + T6AnimScriptBuilder over the zone rawfile).
///
/// Wiring: <see cref="T6AnimScriptFactory"/> builds it and sets <c>T6PmoveHost.AnimScripts</c>, which routes the pmove seams
/// (AnimScriptAnimation / AnimScriptEvent / PlayAnim with the retail force, isContinue and pml.Holdrand arguments) here.
/// </summary>
internal sealed class T6AnimScriptHost : IT6PlayerAnimScript
{
    readonly T6AnimScriptData data_;
    readonly Evaluators evaluators_;
    readonly T6AnimPlayEnvironment play_;
    readonly Dictionary<int, T6AnimClientConditions> conditions_ = [];

    public T6AnimScriptHost(T6AnimScriptData data, IT6WeaponDefs weaponDefs, IT6PmoveHooks hooks, T6AnimPlayEnvironment? play = null,
        T6AnimDvars? dvars = null)
    {
        data_ = data ?? throw new ArgumentNullException(nameof(data));
        evaluators_ = new Evaluators(weaponDefs ?? throw new ArgumentNullException(nameof(weaponDefs)), hooks, dvars ?? new T6AnimDvars());
        play_ = play ?? new T6AnimPlayEnvironment();
    }

    T6AnimClientConditions Conditions(int clientNum)
    {
        if (!conditions_.TryGetValue(clientNum, out var conditions))
            conditions_[clientNum] = conditions = new T6AnimClientConditions();
        return conditions;
    }

    /// <summary>BG_AnimScriptAnimation(pm, movetype, force): 1 changed, 0 not changed, -1 nothing chosen.</summary>
    public int AnimScriptAnimation(T6Pmove pm, int moveType, int force)
    {
        evaluators_.Pm = pm;
        return T6BgPlayAnim.AnimScriptAnimation(pm.Ps, Input(pm), data_, Conditions(pm.Ps.ClientNum), evaluators_, play_, moveType, force);
    }

    /// <summary>BG_AnimScriptEvent(pm, event, isContinue, force, holdrand): the forced duration, or -1.</summary>
    public int AnimScriptEvent(T6Pmove pm, int scriptEvent, int isContinue, int force, ref uint holdrand)
    {
        evaluators_.Pm = pm;
        return T6BgPlayAnim.AnimScriptEvent(pm.Ps, Input(pm), data_, Conditions(pm.Ps.ClientNum), evaluators_, play_, scriptEvent,
            isContinue, force, ref holdrand);
    }

    /// <summary>The event's script through BG_FirstValidItem and the retail LCG, without the condition update
    /// BG_AnimScriptEvent runs first (PM_UpdateVisionAnims, server 008477e0).</summary>
    public int? EventCommandAnimation(T6Pmove pm, int scriptEvent, ref uint holdrand)
    {
        if (pm.Ps.PmType >= 10 || data_.ScriptEvents[scriptEvent].Items.Count == 0)
            return null;
        T6AnimScriptItem? item = Conditions(pm.Ps.ClientNum).FirstValidItem(data_.ScriptEvents[scriptEvent]);
        if (item is null || item.Commands.Count == 0)
            return null;
        holdrand = unchecked(holdrand * 0x343fd + 0x269ec3);
        return item.Commands[(int)(holdrand >> 17) % item.Commands.Count].AnimIndex[0];
    }

    /// <summary>BG_PlayAnim(ps, animNum, bodyPart, forceDuration, setTimer, isContinue, force): the duration when the legs changed, else -1.</summary>
    public int PlayAnim(T6PlayerState ps, int animNum, int bodyPart, int forceDuration, int setTimer, int isContinue, int force) =>
        T6BgPlayAnim.PlayAnim(ps, data_, play_, animNum, bodyPart, forceDuration, setTimer, isContinue, force);

    /// <summary>The pmove_t / playerState_s / usercmd_s fields the evaluators read.</summary>
    static T6AnimPmoveInput Input(T6Pmove pm)
    {
        T6PlayerState ps = pm.Ps;
        return new T6AnimPmoveInput
        {
            ClientNum = ps.ClientNum,
            PmType = ps.PmType,
            PmFlags = ps.PmFlags,
            EFlags = ps.EFlags,
            EFlags2 = ps.EFlags2,
            WeapFlags = ps.WeapFlags,
            WeaponData = ps.WeaponData,
            OffHandWeaponData = ps.OffHandWeaponData,
            CmdWeaponData = pm.Cmd.WeaponData,
            CmdOffHandWeaponData = pm.Cmd.OffHandWeapon,
            CmdOffHandWeaponIdx = (int)(pm.Cmd.OffHandWeapon & 0xff),
            WeaponState = ps.Weaponstate,
            DmgDirection = ps.DmgDirection,
            DmgType = ps.DmgType,
            ScriptedAnim = ps.ScriptedAnim,
            ScriptedAnimTime = ps.ScriptedAnimTime,
            ViewHeightTarget = ps.ViewHeightTarget,
            WaterLevel = ps.Waterlevel,
            VelocityX = ps.Velocity.X,
            VelocityY = ps.Velocity.Y,
            ViewAnglesPitch = ps.ViewanglesPitch,
            VehiclePos = ps.VehiclePos,
            ForwardMove = pm.Cmd.Forwardmove,
            RightMove = pm.Cmd.Rightmove,
            ButtonBits0 = unchecked((int)pm.Cmd.ButtonBits0),
            ServerTime = pm.Cmd.ServerTime,
            // pm->averagePitch: PM_Footsteps' slope history over bg_slopeFrames frames of PM_CalcPlayerPitch (T6Footsteps).
            AveragePitch = pm.AveragePitch,
            WeaponTime = ps.WeaponTime,
            WeaponDelay = ps.WeaponDelay,
        };
    }

    /// <summary>The evaluators' world: the weapon definitions, perks and dvars (IT6AnimEvalEnvironment).</summary>
    sealed class Evaluators(IT6WeaponDefs defs, IT6PmoveHooks hooks, T6AnimDvars dvars) : IT6AnimEvalEnvironment
    {
        public T6Pmove? Pm { get; set; }

        public int PlayerAnimType(uint weaponData) => defs.Def(weaponData).playerAnimType;
        public int WeaponClass(uint weaponData) => defs.Def(weaponData).weapClass;
        public bool HasBayonet(uint weaponData) => defs.Def(weaponData).bHasBayonet;

        T6PlayerState Ps(T6AnimPmoveInput input) =>
            Pm is { } pm && pm.Ps.ClientNum == input.ClientNum ? pm.Ps : throw new InvalidOperationException("no pmove for the evaluated client");

        public bool HasPerk(T6AnimPmoveInput input, int perk) => T6MoveWeapons.HasPerk(Ps(input), (uint)perk, hooks);
        public bool ViewmodelWeaponHasPerk(T6AnimPmoveInput input, int perk) =>
            T6MoveWeapons.WeaponHasPerk(T6MoveWeapons.ViewmodelWeapon(Ps(input), hooks), (uint)perk, hooks);
        public bool PerksBit18(T6AnimPmoveInput input) => ((Ps(input).Perks0 >> 0x12) & 1) != 0;
        public bool ZombieMode => ((Pm?.SessionModeState ?? 0) & 0x10) != 0;
        // g_playerAnimTypeIndex_revivee (bg_weapons_load_obj.cpp / BgWeaponsClear.cs): index of "revivee" in mp/playeranimtypes.txt, or -1.
        public int ReviveeAnimTypeIndex => defs is T6ZoneWeaponDefs z ? z.Registry.g_playerAnimTypeIndex_revivee : -1;

        // BG_LocalEvalVehicleName reaches getVehicleTypeString through the pmove handler: vehicles are the killstreak lane (G7).
        public int VehicleAnimSetIndex(T6AnimPmoveInput input) =>
            throw new NotSupportedException("BG_LocalEvalVehicleName: vehicle animation sets are not ported (retail 00832cb0, pmoveHandlers.getVehicleTypeString)");

        public float PlayerStrafeAnimCosAngle => dvars.PlayerStrafeAnimCosAngle;
        public float PlayerSlopeAnimAngle => dvars.PlayerSlopeAnimAngle;
        public float PlayerRunThreshold => dvars.PlayerRunThreshold;
        public float PlayerMoveThreshold => dvars.PlayerMoveThreshold;
        public float PlayerKnockbackMoveThreshold => dvars.PlayerKnockbackMoveThreshold;
    }
}

/// <summary>The player_* dvars the animation conditions read, at their registration defaults (DvarCatalog.g.cs).</summary>
internal sealed class T6AnimDvars
{
    public float PlayerStrafeAnimCosAngle = 0.5f;        // "player_strafeAnimCosAngle"
    public float PlayerSlopeAnimAngle = 30f;             // "player_slopeAnimAngle"
    public float PlayerRunThreshold = 110f;              // "player_runThreshhold"
    public float PlayerMoveThreshold = 2f;               // "player_moveThreshhold"
    public float PlayerKnockbackMoveThreshold = 160f;    // "player_knockbackMoveThreshhold"
}
