namespace T6.Content;

// The per-client animation condition state and the pmove-side evaluators (bg_animconditions.obj, server 00831970..00832e00,
// reference Game/Shared/src/BG/bg_animconditions.cpp) with BG_FirstValidItem (0082dd00) and the script selection
// BG_AnimScriptAnimation (0082e310) / BG_AnimScriptEventGetCommand (0082e3e0).
//
// The retail state is `int conditions[25]` per client at +0x5f4 of the client-info block; the evaluators write it from
// the pmove's playerState / usercmd; BG_FirstValidItem compares an item's conditions with it. The inputs the evaluators read
// are named in T6AnimPmoveInput (the pmove_t / playerState_s fields), the world lookups in IT6AnimEvalEnvironment; both
// are seams the pmove port and the weapon lane fill, so nothing here knows how they are produced.

/// <summary>The playerState_s / usercmd_s / pmove_t fields the condition evaluators read.</summary>
public sealed class T6AnimPmoveInput
{
    public int ClientNum { get; init; }
    public int PmType { get; init; }
    public uint PmFlags { get; init; }
    public uint EFlags { get; init; }
    public uint EFlags2 { get; init; }
    public uint WeapFlags { get; init; }
    /// <summary>ps->weapon.weaponData and ps->offHandWeapon.weaponData (the low byte indexes bg_weaponVariantDefs).</summary>
    public uint WeaponData { get; init; }
    public uint OffHandWeaponData { get; init; }
    /// <summary>cmd.weapon.weaponData / cmd.offHandWeapon.weaponData and the offhand weaponIdx.</summary>
    public uint CmdWeaponData { get; init; }
    public uint CmdOffHandWeaponData { get; init; }
    public int CmdOffHandWeaponIdx { get; init; }
    public int WeaponState { get; init; }
    public int DmgDirection { get; init; }
    public int DmgType { get; init; }
    public int ScriptedAnim { get; init; }
    public int ScriptedAnimTime { get; init; }
    public int ViewHeightTarget { get; init; }
    public int WaterLevel { get; init; }
    public float VelocityX { get; init; }
    public float VelocityY { get; init; }
    public float ViewAnglesPitch { get; init; }
    public int VehiclePos { get; init; }
    public int ViewLockedEntNum { get; init; }
    public sbyte ForwardMove { get; init; }
    public sbyte RightMove { get; init; }
    /// <summary>cmd.button_bits[0] (bit 31 is the fire button, the test is `array[0] &lt; 0`).</summary>
    public int ButtonBits0 { get; init; }
    public int ServerTime { get; init; }
    public float AveragePitch { get; init; }
    /// <summary>ps->weaponTime / weaponDelay: BG_AnimScriptEvent scales weapon-timed animations to them.</summary>
    public int WeaponTime { get; init; }
    public int WeaponDelay { get; init; }
}

/// <summary>Lookups and dvars the evaluators consult (bg_weaponVariantDefs, perks, the session mode, the player_* dvars).</summary>
public interface IT6AnimEvalEnvironment
{
    /// <summary>weapDef->playerAnimType / weapClass / bHasBayonet of the variant a weaponData selects (data &amp; 0xff).</summary>
    int PlayerAnimType(uint weaponData);
    int WeaponClass(uint weaponData);
    bool HasBayonet(uint weaponData);
    /// <summary>BG_HasPerk(ps, perk) and BG_WeaponHasPerk(BG_GetViewmodelWeaponIndex(ps), perk).</summary>
    bool HasPerk(T6AnimPmoveInput ps, int perk);
    bool ViewmodelWeaponHasPerk(T6AnimPmoveInput ps, int perk);
    /// <summary>perks[0] bit 0x12 test of BG_LocalEvalPerk (ps->perks[0] &gt;&gt; 0x12 &amp; 1).</summary>
    bool PerksBit18(T6AnimPmoveInput ps);
    /// <summary>sSessionModeState &amp; 0x10 (zombies).</summary>
    bool ZombieMode { get; }
    /// <summary>g_playerAnimTypeIndex_revivee (-1 when unset).</summary>
    int ReviveeAnimTypeIndex { get; }
    /// <summary>
    /// The vehicle anim-set index of the vehicle the player sits in (getVehicleTypeString + BG_GetVehicleAnimSetIndex): -2 when
    /// the vehicle has no type string (retail stores 0xff), -1 when the lookup fails (retail leaves the value unchanged).
    /// </summary>
    int VehicleAnimSetIndex(T6AnimPmoveInput ps);
    float PlayerStrafeAnimCosAngle { get; }
    float PlayerSlopeAnimAngle { get; }
    float PlayerRunThreshold { get; }
    float PlayerMoveThreshold { get; }
    float PlayerKnockbackMoveThreshold { get; }
}

/// <summary>One client's condition values (the retail int[25]).</summary>
public sealed class T6AnimClientConditions
{
    public const int Count = T6AnimScriptBuilder.ConditionCount;
    // Retail unsigned value used for "no vehicle" (0xff).
    const int NoVehicle = 0xff;

    public int[] Values { get; } = new int[Count];

    /// <summary>BG_SetConditionBit: the condition becomes the single bit <paramref name="value"/>.</summary>
    public void SetConditionBit(int condition, int value)
    {
        Values[condition] = 0;
        Values[condition] |= 1 << (value & 31);
    }

    /// <summary>
    /// localClientConditionUpdateFunc[0..24] run in index order (BG_AnimScriptAnimation / BG_AnimScriptEvent): PrevDirection
    /// reads the Direction of the previous update, Direction overwrites it.
    /// </summary>
    public void Update(T6AnimPmoveInput pm, IT6AnimEvalEnvironment env)
    {
        EvalPlayerAnimType(pm, env);
        EvalWeaponClass(pm, env);
        EvalNextPlayerAnimType(pm, env);
        EvalNextWeaponClass(pm, env);
        EvalMounted(pm);
        EvalMoveStatus(pm, env);
        EvalPrevDirection();
        EvalDirection(pm, env);
        EvalDmgDirection(pm);
        EvalDmgType(pm);
        EvalStance(pm);
        EvalUnderhand(pm);
        EvalFiring(pm);
        EvalWeaponPosition(pm);
        EvalSlope(pm, env);
        EvalPerk(pm, env);
        EvalAttachment(pm, env);
        EvalRiotShieldNext(pm);
        EvalVehicleName(pm, env);
        EvalVehicleSeatTo(pm);
        // 20..22 (vehicle seat from / anim stage / entry pos) and 24 (cac) are no-op updaters in retail.
        EvalEvent(pm);
    }

    static uint WeaponForClass(T6AnimPmoveInput pm) => (pm.WeapFlags & 2) == 0 ? pm.WeaponData : pm.OffHandWeaponData;

    static void SetBitCondition(int[] values, int condition, int index)
    {
        values[condition] = 0;
        values[condition] |= 1 << (index & 31);
    }

    // 00831970
    void EvalPlayerAnimType(T6AnimPmoveInput pm, IT6AnimEvalEnvironment env)
    {
        int type = pm.PmType != 8 || env.ReviveeAnimTypeIndex == -1 ? env.PlayerAnimType(WeaponForClass(pm)) : env.ReviveeAnimTypeIndex;
        Values[T6AnimScriptBuilder.PlayerAnimType] = 0;
        BitWord(T6AnimScriptBuilder.PlayerAnimType, type);
    }

    // 00831ad0
    void EvalWeaponClass(T6AnimPmoveInput pm, IT6AnimEvalEnvironment env)
    {
        Values[T6AnimScriptBuilder.WeaponClass] = 0;
        BitWord(T6AnimScriptBuilder.WeaponClass, env.WeaponClass(WeaponForClass(pm)));
    }

    // The next weapon: the command's weapon, or the offhand one when ps->weapFlags & 2 and the command carries one (00831a60).
    static uint NextWeapon(T6AnimPmoveInput pm) =>
        (pm.WeapFlags & 2) == 0 || pm.CmdOffHandWeaponData == 0 || pm.CmdOffHandWeaponIdx == 0 ? pm.CmdWeaponData : pm.CmdOffHandWeaponData;

    void EvalNextPlayerAnimType(T6AnimPmoveInput pm, IT6AnimEvalEnvironment env)
    {
        Values[T6AnimScriptBuilder.NextPlayerAnimType] = 0;
        BitWord(T6AnimScriptBuilder.NextPlayerAnimType, env.PlayerAnimType(NextWeapon(pm)));
    }

    void EvalNextWeaponClass(T6AnimPmoveInput pm, IT6AnimEvalEnvironment env)
    {
        Values[T6AnimScriptBuilder.NextWeaponClass] = 0;
        BitWord(T6AnimScriptBuilder.NextWeaponClass, env.WeaponClass(NextWeapon(pm)));
    }

    // The retail `puVar2 + (index >> 5)` word store: the conditions are one word each, so an index of 32 or more would
    // spill into the next condition's word (never reached by the data: 14 weapon classes, a few dozen anim types).
    void BitWord(int condition, int index)
    {
        if ((uint)index >= 32)
            throw new InvalidOperationException($"condition {condition} bit {index} spills past its 32-bit word (retail writes the next condition)");
        Values[condition] |= 1 << index;
    }

    // 00831c10
    void EvalMounted(T6AnimPmoveInput pm) =>
        Values[T6AnimScriptBuilder.Mounted] = (pm.EFlags & 0x300) != 0 && (pm.EFlags2 & 0x10000000) == 0 ? 1 : 0;

    // 00831d30: stationary 1, walk 2, run 4 as a bit set.
    void EvalMoveStatus(T6AnimPmoveInput pm, IT6AnimEvalEnvironment env)
    {
        float speedSquared = pm.VelocityX * pm.VelocityX + pm.VelocityY * pm.VelocityY;
        float knockback = env.PlayerKnockbackMoveThreshold;
        float run = env.PlayerRunThreshold;
        float move = env.PlayerMoveThreshold;
        int bit = 1;
        if ((pm.PmFlags & 0x100) == 0 || knockback * knockback <= speedSquared)
        {
            if (run * run < speedSquared)
                bit = 4;
            else if (move * move < speedSquared)
                bit = 2;
        }
        Values[T6AnimScriptBuilder.MoveStatus] = bit;
    }

    // 00831ff0
    void EvalPrevDirection()
    {
        if (Values[T6AnimScriptBuilder.Direction] != 0)
            Values[T6AnimScriptBuilder.PrevDirection] = Values[T6AnimScriptBuilder.Direction];
    }

    // 00832020: 0 none, 1 forward, 2 backward, 3 left, 4 right from the usercmd's move axes.
    void EvalDirection(T6AnimPmoveInput pm, IT6AnimEvalEnvironment env)
    {
        float forward = pm.ForwardMove, right = pm.RightMove;
        float length = MathF.Sqrt(forward * forward + right * right);
        if (0.0f <= -length)
            length = 1.0f;
        right *= 1.0f / length;
        forward *= 1.0f / length;
        float cos = env.PlayerStrafeAnimCosAngle;
        int direction;
        if (forward <= cos)
        {
            if (-cos <= forward)
                direction = right <= 0 ? (0 <= right ? 0 : 3) : 4;
            else
                direction = 2;
        }
        else
        {
            direction = 1;
        }
        Values[T6AnimScriptBuilder.Direction] = direction;
    }

    // 00832240
    void EvalDmgDirection(T6AnimPmoveInput pm) =>
        Values[T6AnimScriptBuilder.DmgDirection] = pm.DmgDirection is 1 or 2 or 3 or 4 ? pm.DmgDirection : 0;

    // 00832410: playerState dmgType -> animation damage type.
    void EvalDmgType(T6AnimPmoveInput pm) => Values[T6AnimScriptBuilder.DmgType] = pm.DmgType switch
    {
        2 => 6, 5 => 2, 4 => 5, 3 => 3, 7 => 4, 6 => 7, 1 => 1, 8 => 9, _ => 0,
    };

    // 008325b0: 0 stand, 1 crouch, 2 prone.
    void EvalStance(T6AnimPmoveInput pm)
    {
        int height = pm.ViewHeightTarget;
        int stance;
        if (height == 0x16)
        {
            if (pm.WaterLevel < 3)
            {
                stance = (pm.WaterLevel != 0 ? 1 : 0) + 1;
                if (stance == 1)
                {
                    Values[T6AnimScriptBuilder.Stance] = 2;
                    return;
                }
            }
            else
            {
                stance = 0;
            }
        }
        else if (height == 0x28)
        {
            stance = 2;
        }
        else
        {
            if (height == 0xb)
            {
                Values[T6AnimScriptBuilder.Stance] = 2;
                return;
            }
            stance = 0;
        }
        if ((pm.PmFlags & 0x200000) == 0)
            Values[T6AnimScriptBuilder.Stance] = stance == 2 ? 1 : 0;
        else
            Values[T6AnimScriptBuilder.Stance] = 2;
    }

    void EvalUnderhand(T6AnimPmoveInput pm) => Values[T6AnimScriptBuilder.Underhand] = 0.0f < pm.ViewAnglesPitch ? 1 : 0;

    void EvalFiring(T6AnimPmoveInput pm) => Values[T6AnimScriptBuilder.Firing] = pm.ButtonBits0 < 0 ? 1 : 0;

    // 00832890: hip 0, ads 1, raised 2.
    void EvalWeaponPosition(T6AnimPmoveInput pm) =>
        Values[T6AnimScriptBuilder.WeaponPosition] = (pm.PmFlags & 0x10) != 0 ? 1 : pm.WeaponState == 0x20 ? 2 : 0;

    // 00832980: none 0, up 1, down 2 against the averaged ground pitch.
    void EvalSlope(T6AnimPmoveInput pm, IT6AnimEvalEnvironment env)
    {
        float angle = env.PlayerSlopeAnimAngle;
        Values[T6AnimScriptBuilder.Slope] = pm.AveragePitch <= angle ? (-angle <= pm.AveragePitch ? 0 : 2) : 1;
    }

    // 00832ac0: perk bit index (BG_SetConditionBit): 3 turned, 4 / 6 / 5 session perks, 0 none; pm types 7 / 8 set the bit 2 word.
    void EvalPerk(T6AnimPmoveInput pm, IT6AnimEvalEnvironment env)
    {
        int perk = T6AnimScriptBuilder.Perk;
        if (pm.PmType != 7 && pm.PmType != 8)
        {
            if (!env.PerksBit18(pm) && !env.ViewmodelWeaponHasPerk(pm, 0x12))
            {
                bool session = env.ZombieMode;
                if (session && env.HasPerk(pm, 0x2a))
                    SetConditionBit(perk, 4);
                else if (session && env.HasPerk(pm, 0x13))
                    SetConditionBit(perk, 6);
                else if (session && env.HasPerk(pm, 0x1b))
                    SetConditionBit(perk, 5);
                else
                    SetConditionBit(perk, 0);
                return;
            }
            SetConditionBit(perk, 3);
            return;
        }
        Values[perk] = 0;
        Values[perk] |= 2;
    }

    // 00832bf0
    void EvalAttachment(T6AnimPmoveInput pm, IT6AnimEvalEnvironment env) =>
        Values[T6AnimScriptBuilder.Attachment] = env.HasBayonet(WeaponForClass(pm)) ? 1 : 0;

    void EvalRiotShieldNext(T6AnimPmoveInput pm) =>
        Values[T6AnimScriptBuilder.RiotShieldNext] = (pm.WeapFlags & 0x400000) != 0 ? 1 : 0;

    // 00832cb0: 0xff when not in a vehicle or the vehicle has no anim set; unchanged when the lookup fails.
    void EvalVehicleName(T6AnimPmoveInput pm, IT6AnimEvalEnvironment env)
    {
        if ((pm.EFlags & 0x4000) == 0 || (pm.EFlags & 0x10000) != 0 || (pm.EFlags2 & 0x10000000) != 0)
        {
            Values[T6AnimScriptBuilder.VehicleName] = NoVehicle;
            return;
        }
        int set = env.VehicleAnimSetIndex(pm);
        if (set == -2)
            Values[T6AnimScriptBuilder.VehicleName] = NoVehicle; // no type string
        else if (set >= 0)
            Values[T6AnimScriptBuilder.VehicleName] = set;
    }

    // 00832db0
    void EvalVehicleSeatTo(T6AnimPmoveInput pm)
    {
        if ((pm.EFlags & 0x4000) != 0 && (pm.EFlags & 0x10000) == 0 && (pm.EFlags2 & 0x10000000) == 0)
            SetConditionBit(T6AnimScriptBuilder.VehicleSeatTo, pm.VehiclePos);
    }

    // 00832e00: the scripted animation event, only while PMF_SCRIPTED_ANIM (0x100000) is set.
    void EvalEvent(T6AnimPmoveInput pm)
    {
        if ((pm.PmFlags & 0x100000) == 0)
            return;
        if (pm.ScriptedAnimTime == 0)
            Values[T6AnimScriptBuilder.Event] = pm.ScriptedAnim;
        if (pm.ServerTime < pm.ScriptedAnimTime)
            Values[T6AnimScriptBuilder.Event] = pm.ScriptedAnim;
    }

    /// <summary>
    /// BG_FirstValidItem (0082dd00): the first item all of whose conditions hold: a bit-flag condition when its value shares
    /// a bit with the client's, any other kind when equal; an item without conditions always holds.
    /// </summary>
    public T6AnimScriptItem? FirstValidItem(T6AnimScript script)
    {
        foreach (T6AnimScriptItem item in script.Items)
        {
            bool all = true;
            foreach (T6AnimScriptCondition condition in item.Conditions)
            {
                var kind = T6AnimTables.Conditions[condition.Index].Kind;
                uint client = (uint)Values[condition.Index];
                if (kind == T6AnimConditionKind.BitFlags ? (condition.Value & client) == 0 : client != condition.Value)
                {
                    all = false;
                    break;
                }
            }
            if (all)
                return item;
        }
        return null;
    }
}

/// <summary>The script selection around BG_FirstValidItem (BG_AnimScriptAnimation / BG_AnimScriptEvent).</summary>
public static class T6AnimScriptSelect
{
    /// <summary>pm_type values below this run animations (`ps->pm_type &lt; 10`).</summary>
    const int MaxAnimatedPmType = 10;
    const int EventDeath = 1;

    /// <summary>
    /// BG_AnimScriptAnimation up to BG_ExecuteCommand: refreshes the conditions, picks the first valid item of the movement
    /// type's script and its command number <c>clientNum % numCommands</c>; null when nothing plays (retail -1).
    /// </summary>
    public static T6AnimScriptCommand? Animation(T6AnimScriptData data, T6AnimClientConditions conditions, T6AnimPmoveInput pm,
        IT6AnimEvalEnvironment env, int moveType, int state = 0)
    {
        conditions.Update(pm, env);
        if (pm.PmType >= MaxAnimatedPmType)
            return null;
        T6AnimScript script = data.ScriptAnims[state][moveType];
        if (script.Items.Count == 0)
            return null;
        T6AnimScriptItem? item = conditions.FirstValidItem(script);
        if (item is null || item.Commands.Count == 0)
            return null;
        return item.Commands[pm.ClientNum % item.Commands.Count];
    }

    /// <summary>
    /// BG_AnimScriptEventGetCommand: the first valid item of the event's script, then one of its commands by the retail LCG
    /// (<c>holdrand = holdrand * 0x343fd + 0x269ec3; (int)(holdrand &gt;&gt; 17) % numCommands</c>), advancing <paramref name="holdrand"/>.
    /// </summary>
    public static T6AnimScriptCommand? Event(T6AnimScriptData data, T6AnimClientConditions conditions, T6AnimPmoveInput pm,
        IT6AnimEvalEnvironment env, int scriptEvent, ref uint holdrand)
    {
        conditions.Update(pm, env);
        if (!(scriptEvent == EventDeath || pm.PmType < MaxAnimatedPmType) || data.ScriptEvents[scriptEvent].Items.Count == 0)
            return null;
        T6AnimScriptItem? item = conditions.FirstValidItem(data.ScriptEvents[scriptEvent]);
        if (item is null || item.Commands.Count == 0)
            return null;
        holdrand = unchecked(holdrand * 0x343fd + 0x269ec3);
        return item.Commands[(int)(holdrand >> 17) % item.Commands.Count];
    }
}
