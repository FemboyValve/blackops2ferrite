using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

// ============================================================================
// The player presentation of a RETAIL wire (T6RetailWire.Enabled), produced on the CLIENT as the retail cgame does.
//
// On the Ferrite-to-Ferrite wire the server resolves every player's DObj and writes the "t6.player-models" lane
// (GPlayerPresentation.cs). A retail dedicated server sends only entityState_s / clientState_s, so the lane is built here, from the retail snapshot, in
// the SAME format (T6PresentationWire v10, derived records: the replicated animation numbers and no poses, which T6DerivedPlayerPoses animates). The
// Ferrite server writer is untouched and the existing presentation (T6RemotePlayerPresentation, T6PlayerDObjCompositions) reads this lane unchanged.
//
// Recomp sources (I:\github\BlackOps2; t6mp labels):
//   CG_SetNextSnap 0049a8d0 (Game/Client/src/CGame/cg_snapshot_mp.cpp:403-691): each clientState_s of the snapshot makes its cg.bgs.clientinfo[]
//       valid and copies the model (configstring 0x436 + modelindex) and the six attachments (0x436 + attachModelIndex[i], 0xa41 + attachTagIndex[i]);
//       a changed name marks the DObj dirty. (This is retail's CG_NewClientInfo / CG_LoadClientInfo: there is no separate function in t6mp, the copy
//       is inline in CG_SetNextSnap.)
//   CG_UpdatePlayerDObj 0046b550 (cg_players_mp.cpp:1157) / CG_Player 0046aad0 (:312) / CG_Corpse 0046b220 (:123): the DObj of the entity, made with
//       BG_UpdatePlayerDObj from clientinfo[es->clientNum] (a corpse: its own record, copied from the client's at death).
//   BG_UpdatePlayerDObj 00830ea0 (Game/Shared/src/BG/bg_animation.cpp:2035-2297): models[] = body, AttachWeapon, AttachStowedWeapon, the six ci attachments;
//       the hide part bits (held, dual wield, stowed weapon tags).
//   BG_GetPlayerWeaponForDObj 00830830 (CIL_library/source_part11.cpp:1418): the DObj's weapon is lerp.u.player.primaryWeapon (the turret.ownerNum alias
//       of the union, es + 0x60), zero for a corpse, a vehicle seat that disables weapons, or a viewlocked player.
//   CG_AttachWeaponWorldModel 004b4d00 (cg_weapon_utils.cpp:7-109), BG_AttachWeaponStowedModel 00830d30 (bg_animation.cpp:550-615): see
//       T6RetailPlayerZoneContent.
//
// Ghidra artifacts NOT ported: u.actor.freeCameraLockOnAllowed / u.turret.heatVal in BG_UpdatePlayerDObj are the stowedWeapon word (es + 0x64: the same
// union slot, a byte-after alias of the stowed weapon), u.turret.pivotOffset / u.anonymous.data[6] the melee weapon (es + 0x6c); the "undefined4
// uStack_4ec[35]" frame gap that holds a bone index byte in the hide-tag loops; ghidra_bytes<3> in the dual wield weapon rewrite (weaponIdx replaced,
// the other three bytes cleared).
//
// NOT RETAIL (stand-ins; each is a state retail keeps in clientinfo_t that this client does not own yet):
//  * ci->usingKnife / usingGrenade / leftHandGun / hideWeapon / hideWeaponClipModel / showReloadClipInHand are set by BG_PlayerAnimation's condition
//    updates (the client animation, Docs/T6ClientAnimation.md step 2); they are false here, so the melee and in-hand grenade models of
//    CG_AttachWeaponWorldModel are not added and the left-hand dual wield tag is the dual weapon's default.
//  * the pose is the derived one (legs / torso animation numbers sampled by T6DerivedPlayerPoses), not BG_PlayerAngles' controllers.
//  * eType 3 (items) and 0x10 / 0x12 (actors) are not part of this lane; missiles (4) are listed without models (CG_Missile composes its own DObj).
//  * the entity number of the client's own player is left out, as the Ferrite server does (PresentationVisibleTo).
// ============================================================================

/// <summary>The lane a retail snapshot gets for its player presentation (null: nothing to add).</summary>
internal interface IT6RetailPlayerLane
{
    /// <summary>A gamestate arrived: the client infos, DObj compositions and model tables are forgotten (CG_Init / the new level). <paramref name="configstrings"/> = its table.</summary>
    void Gamestate(string[] configstrings);

    /// <summary>The "t6.player-models" lane of <paramref name="snapshot"/> for the client <paramref name="clientNum"/> (clc.clientNum); null when the content is not ready.</summary>
    byte[]? Build(T6RetailClSnapshot snapshot, int clientNum);

    /// <summary>A server command the client received (CL_ParseCommandString): "2 &lt;index&gt; \"&lt;value&gt;\"" is CL_ConfigstringModified, applied to the lane's table.</summary>
    void ServerCommand(string text);

    /// <summary>
    /// CG_UpdateWeaponVisibilityInternal 0046c020 for the player <paramref name="clientNum"/>: <paramref name="tagWorld"/> answers the world origin and forward axis of a bone of the
    /// entity's DObj as it was posed (CG_DObjGetWorldBoneMatrix), <paramref name="trace"/> is CG_TraceCapsule of a point (mask 0x1001, the entity passed), <paramref name="viewOrigin"/> the refdef vieworg.
    /// Sets ci->hideWeapon (the weapon's bones are hidden in the next snapshot's lane).
    /// </summary>
    void UpdateWeaponVisibility(int clientNum, int time, Func<string, (Vector3 Origin, Vector3 Forward)?> tagWorld, Vector3 viewOrigin, T6RetailWeaponVisibility.Trace trace);

    /// <summary>
    /// CG_DropWeaponClip 00469ee0 for the player entity <paramref name="entityNumber"/>: when the "drop clip" note stamped ci->dropWeaponClipTime less than 100 ms before
    /// <paramref name="time"/> (cg.time), the clip world model of the primary weapon is thrown from tag_clip. <paramref name="tagMatrix"/> answers the world origin and the
    /// three axes of a bone of the DObj as posed (CG_DObjGetWorldTagMatrix), <paramref name="playerVelocity"/> is CG_GetPlayerVelocity of the entity. The stamp is cleared
    /// whatever the outcome; the result is the request for DynEntCl_CreateEntityModel, null when nothing is thrown.
    /// </summary>
    T6RetailClipDrop? DropWeaponClip(int entityNumber, int time, Func<string, (Vector3 Origin, Vector3 X, Vector3 Y, Vector3 Z)?> tagMatrix, Func<Vector3> playerVelocity) => null;
}

/// <summary>An XModel the player DObj holds: its asset header, its name and its bone names in pose order.</summary>
internal readonly record struct T6RetailModelRef(uint Header, string Name, string[] Bones);

/// <summary>One model of the DObj after the body: the model, the tag of its parent model it hangs from (null / empty: none) and that parent's DObj index (the body is 0).</summary>
internal readonly record struct T6RetailModelSpec(T6RetailModelRef Model, string? Tag, int ParentModel, bool IgnoreCollision, Vector3 Translation, Vector3 Angles);

/// <summary>What BG_UpdatePlayerDObj reads of the entityState_s for the weapon models.</summary>
internal readonly record struct T6RetailWeaponInputs(uint Primary, uint Weapon, uint Stowed, uint Melee, uint Offhand, byte WeaponModel,
    uint EFlags, uint EFlags2, int EntityType, bool UsingKnife = false, bool UsingGrenade = false, byte MeleeModel = 0,
    bool LeftHandGun = false, bool HideClip = false, bool ShowClip = false);

/// <summary>The weapon half of a player DObj: the models AttachWeapon / AttachStowedWeapon add after the body, and the hide tags of the held, dual wield and stowed weapon.</summary>
internal sealed class T6RetailWeaponComposition
{
    /// <summary>Models in DObj order after the body (DObj index 1..); a spec's ParentModel is an absolute DObj index.</summary>
    public readonly List<T6RetailModelSpec> Models = [];
    /// <summary>DObj indices of the held, dual wield and stowed weapon models (-1: not attached).</summary>
    public int Held = -1, Dual = -1, Stowed = -1;
    /// <summary>The DObj index after the last model AttachWeapon added (retail uStack_4d0): the models 1..WeaponEnd-1 are the held weapon's (hidden whole by ci->hideWeapon).</summary>
    public int WeaponEnd = 1;
    public string[] HeldHideTags = [], DualHideTags = [], StowedHideTags = [];
}

/// <summary>The content the composition needs (models by name and the weapon half); the zone-backed one is T6RetailPlayerZoneContent.</summary>
internal interface IT6RetailPlayerContent
{
    /// <summary>bgs->GetXModel(name): the model of the loaded database, false when it holds none by that name.</summary>
    bool TryModel(string name, out T6RetailModelRef model);

    /// <summary>bgs->AttachWeapon + bgs->AttachStowedWeapon + the weapon hide tags of BG_UpdatePlayerDObj.</summary>
    T6RetailWeaponComposition ComposeWeapons(in T6RetailWeaponInputs inputs);

    /// <summary>Changes whenever the content a composition depends on changes (the weapon registry filling): a cached composition is rebuilt when it moves.</summary>
    int Revision => 0;

    /// <summary>CG_UpdateWeaponVisibilityInternal 0046c020 (source_part26.cpp:1556-1620): ci->usingKnife = BG_IsKnifeMeleeAnim(torsoAnim); ci->usingGrenade = the visible offhand is an equipment slot weapon.</summary>
    void ConditionState(int torsoAnim, uint offhandWeapon, bool offhandVisible, out bool usingKnife, out bool usingGrenade) { usingKnife = usingGrenade = false; }

    /// <summary>CG_Item 00432b20 (source_part22.cpp:1463): the one world model of a dropped weapon and its world attachments (tag_weapon); false: nothing to draw.</summary>
    bool ComposeItem(uint weapon, out T6RetailModelRef model, List<T6RetailModelSpec> attachments) { model = default; return false; }

    /// <summary>The notetracks of <paramref name="animation"/> crossed while its clock ran from <paramref name="fromMilliseconds"/> to <paramref name="toMilliseconds"/> (milliseconds since it started; <paramref name="fromStart"/>: the first update, notes at time 0 count), by name, in time order.</summary>
    void CrossedNotetracks(uint bodyHeader, int animation, int fromMilliseconds, int toMilliseconds, bool fromStart, List<string> names) { }

    /// <summary>CG_UpdateWeaponVisibilityInternal: the weapon world model's x extent and base pose offset (mins.x, maxs.x, baseMat->trans.x) and the tag its DObj bone hangs on (CG_GetWeaponAttachBone); false: no model.</summary>
    bool WeaponGeometry(uint weapon, byte weaponModel, bool leftHandGun, out float minsX, out float maxsX, out float baseTransX, out string tag) { minsX = maxsX = baseTransX = 0; tag = ""; return false; }

    /// <summary>CG_ProcessClientNote 00435ef0 "drop clip": the weapon's class is the rocket launcher (bg_weaponVariantDefs[weapon &amp; 0xff]->weapDef->weapClass), which leaves dropWeaponClipTime alone.</summary>
    bool IsRocketLauncher(uint weapon) => false;

    /// <summary>BG_GetClipWorldModel 00878600: the XModel header of the weapon's clip world model, 0 when it has none.</summary>
    uint ClipWorldModel(uint weapon) => 0;

    /// <summary>The model's own bind pose (what an unanimated DObj publishes: XModel base translation / rotation per bone).</summary>
    (Vector3 Translation, Quaternion Rotation)[] BindPose(in T6RetailModelRef model) => [];
}

/// <summary>CG_SetNextSnap's clientinfo copy and BG_UpdatePlayerDObj's composition over a retail snapshot, written as the t6.player-models lane.</summary>
internal sealed class T6RetailPlayerPresentation : IT6RetailPlayerLane
{
    /// <summary>MAX_CLIENTS of the retail gamestate (cg.bgs.clientinfo[0x12]).</summary>
    const int ClientInfoCount = T6RetailGamestate.MaxClients;
    /// <summary>CS_MODELS and the script-string tag configstrings (0049b0ee.. / 0049b185..; the same bases T6ClientActors reads).</summary>
    internal const int ModelConfigstring = 0x436, TagConfigstring = 0xa41;
    const int MaxDObjModels = 32;
    const int NameSize = 64;

    sealed class ClientInfo
    {
        public bool Valid;
        /// <summary>clientState_s.offhandWeaponVisible (CG_SetNextSnap 0049a8d0: ci->offhandWeaponVisible).</summary>
        public int OffhandVisible;
        public string Model = "";
        public readonly string[] AttachModels = ["", "", "", "", "", ""], AttachTags = ["", "", "", "", "", ""];
        /// <summary>Bumped when the model or an attachment changes (retail: dobjDirty = 1).</summary>
        public int Version;
        /// <summary>The client animation state the notetracks and the weapon visibility test set (clientInfo_t leftHandGun, hideWeaponClipModel, showReloadClipInHand, hideWeapon, nextHideWeaponTime; DObjWeapon).</summary>
        public bool LeftHandGun, HideClip, ShowClip, HideWeapon;
        public int NextHideWeaponTime;
        public uint DObjWeapon;
        /// <summary>clientInfo_t.dropWeaponClipTime (+0x5e0): cg.time of the "drop clip" note, 0 when none is pending.</summary>
        public int DropWeaponClipTime;

        public void Dirty() => ++Version;

        public void Set(string model, string[] attachModels, string[] attachTags)
        {
            bool changed = model != Model;
            for (int i = 0; i < 6 && !changed; ++i)
                changed = attachModels[i] != AttachModels[i] || attachTags[i] != AttachTags[i];
            if (!changed) return;
            Model = model;
            for (int i = 0; i < 6; ++i) { AttachModels[i] = attachModels[i]; AttachTags[i] = attachTags[i]; }
            ++Version;
        }

        public ClientInfo Copy()
        {
            var copy = new ClientInfo { Valid = Valid, Model = Model, OffhandVisible = OffhandVisible, LeftHandGun = LeftHandGun, HideClip = HideClip,
                ShowClip = ShowClip, HideWeapon = HideWeapon, DObjWeapon = DObjWeapon, DropWeaponClipTime = DropWeaponClipTime };
            for (int i = 0; i < 6; ++i) { copy.AttachModels[i] = AttachModels[i]; copy.AttachTags[i] = AttachTags[i]; }
            return copy;
        }
    }

    /// <summary>The composition of one entity's DObj (BG_UpdatePlayerDObj's result), reused until its inputs change.</summary>
    sealed class Composition
    {
        public T6RetailModelRef[] Models = [];
        public byte[] Wide = [];
        public bool[] Ignore = [];
        public bool[] Explicit = [];
        public Quaternion[] Rotation = [];
        public Vector3[] Translation = [];
        public readonly uint[] Hide = new uint[5];
        /// <summary>An item: its models carry their bind poses (no animation numbers), as the server writes an unanimated DObj.</summary>
        public (Vector3 Translation, Quaternion Rotation)[][]? Bind;
    }

    readonly record struct Key(object? Info, int Version, uint Primary, uint Weapon, uint Stowed, byte WeaponModel, uint EFlags2Bits, int EntityType,
        int Revision, int Conditions);

    sealed class AnimTrack
    {
        public int Animation = -1, Start, Last;
    }

    sealed class Entry
    {
        public int EntityType;
        public readonly AnimTrack Legs = new(), Torso = new();
        /// <summary>What the weapon visibility test needs of the last player image (DObj weapon, weapon model byte).</summary>
        public bool HasPlayerInputs;
        public uint Primary;
        /// <summary>lerp.u.player.primaryWeapon as the state holds it (CG_Player passes it to CG_DropWeaponClip; Primary is BG_GetPlayerWeaponForDObj's).</summary>
        public uint PrimaryWeapon;
        /// <summary>The clientinfo of es->clientNum a live player entity was last resolved with.</summary>
        public ClientInfo? Info;
        public byte WeaponModel;
        public ClientInfo? Corpse;
        public Key LastKey;
        public bool HasKey;
        public Composition? Composition;
    }

    readonly Func<IT6RetailPlayerContent?> provider;
    readonly Func<string, float>? gravity;
    readonly Func<bool>? disableWeaponsOnVehicle;
    readonly Func<int> random;
    readonly Action<string>? log;
    readonly HashSet<string> reported = [];
    readonly T6PresentationWireWriter writer = new(T6GameMemory.MAX_CLIENTS, 1000);
    readonly ClientInfo[] infos = Enumerable.Range(0, ClientInfoCount).Select(_ => new ClientInfo()).ToArray();
    readonly Dictionary<int, Entry> entries = [];
    readonly List<int> rows = new(64);
    readonly HashSet<int> present = [];
    readonly MemoryStream stream = new();
    BinaryWriter? output;
    IT6RetailPlayerContent? content;
    string[] configstrings = [];
    long levelGeneration;

    /// <summary>The configstring a LIVE cgame holds (server "cs" updates after the gamestate); null / empty: the gamestate's own table is read.</summary>
    public Func<int, string?>? LiveConfigstring { get; set; }

    /// <summary>cgameGlob->time, the clock CG_ProcessClientNote stamps dropWeaponClipTime with; null: the snapshot's server time the note was found at.</summary>
    public Func<int>? ClientTime { get; set; }

    public T6RetailPlayerPresentation(Func<IT6RetailPlayerContent?> provider, Func<string, float>? gravity = null,
        Func<bool>? disableWeaponsOnVehicle = null, Action<string>? log = null, Func<int>? random = null)
    {
        // Default: a stream of the match seed (T6SessionRandom), not Random.Shared, so remote weapon hide timing repeats run to run.
        var seeded = new T6SessionRandom.Stream(T6SessionRandom.RemoteWeaponVisibility);
        this.random = random ?? (() => seeded.Next());
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        this.gravity = gravity;
        this.disableWeaponsOnVehicle = disableWeaponsOnVehicle;
        this.log = log;
    }

    public void Gamestate(string[] configstrings)
    {
        this.configstrings = (string[])(configstrings ?? throw new ArgumentNullException(nameof(configstrings))).Clone();   // later "2" commands change this copy
        foreach (var info in infos) { info.Valid = false; info.LeftHandGun = info.HideClip = info.ShowClip = info.HideWeapon = false; info.DObjWeapon = 0; info.NextHideWeaponTime = 0; info.DropWeaponClipTime = 0; info.Set("", ["", "", "", "", "", ""], ["", "", "", "", "", ""]); }
        entries.Clear();
        content = null;
        ++levelGeneration;   // a new model-table epoch for the writer: every definition is sent again
        reported.Clear();
    }

    /// <summary>
    /// CL_ParseServerMessage hands each new server command to the cgame's CL_CGameNeedsServerCommand (the port: GHudServerCommands.cs), whose '2' arm is
    /// CL_ConfigstringModified 004cf050 (CIL_library/source_part27.cpp:2671; cl_cgame_mp.cpp:231): the command is tokenised as three arguments,
    /// argv[1] = the index (0..0xaf5, else ERR_DROP "configstring > MAX_CONFIGSTRINGS"), argv[2] = the new string. The same change is applied to the lane's own
    /// table, so a model registered after the gamestate resolves on the next snapshot.
    /// A string over the command size travels in fragments (GHudServerCommands.cs CL_CGameNeedsServerCommand): '%' starts the big configstring buffer with
    /// "2 &lt;argv1&gt; &lt;argv2&gt;", '&amp;' appends argv[2], the "'" command appends its argv[2] and then runs the assembled "2 index value" command through the '2' arm.
    /// The buffer is limited to 0x4fff bytes ("bcs exceeded BIG_INFO_STRING" is a Com_Error in the cgame; here the command is dropped).
    /// </summary>
    public void ServerCommand(string text)
    {
        if (text.Length < 2 || text[1] != ' ' || configstrings.Length == 0) return;
        switch (text[0])
        {
            case '2':
                ApplyConfigstring(text);
                break;
            case '%':
                if (TryArguments(text, out string index, out string first))
                    bigConfigstring = "2 " + index + " " + first;
                break;
            case '&':
                if (TryArguments(text, out _, out string part) && bigConfigstring.Length + part.Length <= 0x4fff)
                    bigConfigstring += part;
                break;
            case '\'':
                if (TryArguments(text, out _, out string last) && bigConfigstring.Length + last.Length <= 0x4fff)
                {
                    bigConfigstring += last;
                    ApplyConfigstring(bigConfigstring);
                }
                break;
        }
    }

    string bigConfigstring = "";

    // Tokenize(text, 3, true): the command word, argv[1] and argv[2] (a quoted token runs to the next quote, Com_Parse has no escapes).
    static bool TryArguments(string text, out string argument1, out string argument2)
    {
        argument1 = argument2 = "";
        int at = 0;
        string[] tokens = new string[3];
        for (int n = 0; n < 3; ++n)
        {
            while (at < text.Length && text[at] == ' ') ++at;
            if (at >= text.Length) return n >= 2;
            if (text[at] == '"')
            {
                int end = text.IndexOf('"', at + 1);
                tokens[n] = end < 0 ? text[(at + 1)..] : text[(at + 1)..end];
                at = end < 0 ? text.Length : end + 1;
            }
            else
            {
                int end = at;
                while (end < text.Length && text[end] > ' ') ++end;
                tokens[n] = text[at..end];
                at = end;
            }
        }
        argument1 = tokens[1]; argument2 = tokens[2];
        return true;
    }

    void ApplyConfigstring(string command)
    {
        // an assembled big string is "2 index value" with the value unquoted and possibly holding spaces: argv[2] is then the rest of the line
        int at = 1;
        while (at < command.Length && command[at] == ' ') ++at;
        int start = at;
        while (at < command.Length && command[at] >= '0' && command[at] <= '9') ++at;
        if (at == start || !int.TryParse(command.AsSpan(start, at - start), out int index) || (uint)index >= (uint)configstrings.Length) return;
        while (at < command.Length && command[at] == ' ') ++at;
        string value;
        if (at < command.Length && command[at] == '"')
        {
            int end = command.IndexOf('"', at + 1);
            value = end < 0 ? command[(at + 1)..] : command[(at + 1)..end];
        }
        else
            value = command[at..];
        configstrings[index] = value;
    }


    string Configstring(int index)
    {
        if (LiveConfigstring?.Invoke(index) is { Length: > 0 } live) return live;
        return (uint)index < (uint)configstrings.Length ? configstrings[index] : "";
    }

    static string Truncate(string text, int size) => text.Length < size ? text : text[..(size - 1)];

    void Report(string message)
    {
        if (reported.Add(message)) log?.Invoke("T6 retail player presentation: " + message);
    }

    // ===== CG_SetNextSnap 0049a8d0, the client states (cg_snapshot_mp.cpp:403-691) =====
    void AdmitClients(T6RetailClSnapshot snapshot)
    {
        var models = new string[6];
        var tags = new string[6];
        for (int n = 0; n < snapshot.ClientCount; ++n)
        {
            ReadOnlySpan<byte> state = snapshot.Client(n);
            int index = BinaryPrimitives.ReadInt32LittleEndian(state[GL.clientState_s.clientIndex..]);
            if ((uint)index >= ClientInfoCount) continue;
            var info = infos[index];
            info.Valid = true;                                                                    // infoValid = 1
            info.OffhandVisible = BinaryPrimitives.ReadInt32LittleEndian(state[GL.clientState_s.offhandWeaponVisible..]);   // cg_snapshot_mp.cpp:444: ci->offhandWeaponVisible
            string model = Truncate(Configstring(ModelConfigstring + BinaryPrimitives.ReadInt32LittleEndian(state[GL.clientState_s.modelindex..])), NameSize);
            for (int i = 0; i < 6; ++i)
            {
                models[i] = Truncate(Configstring(ModelConfigstring + BinaryPrimitives.ReadInt32LittleEndian(state[(GL.clientState_s.attachModelIndex + i * 4)..])), NameSize);
                tags[i] = Truncate(Configstring(TagConfigstring + BinaryPrimitives.ReadInt32LittleEndian(state[(GL.clientState_s.attachTagIndex + i * 4)..])), NameSize);
            }
            info.Set(model, models, tags);
        }
    }

    static T6MissilePresentation.Trajectory ReadTrajectory(ReadOnlySpan<byte> image, int offset) => new(image[offset],
        BinaryPrimitives.ReadInt32LittleEndian(image[(offset + 4)..]), BinaryPrimitives.ReadInt32LittleEndian(image[(offset + 8)..]),
        ReadVector(image, offset + 12), ReadVector(image, offset + 24));

    static Vector3 ReadVector(ReadOnlySpan<byte> image, int offset) => new(
        BinaryPrimitives.ReadSingleLittleEndian(image[offset..]), BinaryPrimitives.ReadSingleLittleEndian(image[(offset + 4)..]),
        BinaryPrimitives.ReadSingleLittleEndian(image[(offset + 8)..]));

    // BG_EvaluateTrajectory at the snapshot time: TR_INTERPOLATE (2, every live player) is its base (the cgame interpolates between snapshots, as the
    // presentation does between two lane values); a gravity type without a gravity source and a type the evaluator does not know keep the base.
    Vector3 Evaluate(T6MissilePresentation.Trajectory trajectory, int time)
    {
        if (trajectory.Type == 2) return trajectory.Base;
        if (trajectory.Type is 6 or 7 or 13 or 15 && gravity is null) return trajectory.Base;
        try
        {
            return T6MissilePresentation.Evaluate(trajectory, time, gravity ?? (_ => 0f));
        }
        catch (T6WeaponTrap)
        {
            Report("trajectory type " + trajectory.Type + " is not evaluated; the base is used");
            return trajectory.Base;
        }
    }

    static readonly int PosOffset = GL.entityState_s.lerp + GL.LerpEntityState.pos, AposOffset = GL.entityState_s.lerp + GL.LerpEntityState.apos;
    const int UnionOffset = GL.entityState_s.lerp + GL.LerpEntityState.u;

    /// <summary>BG_GetPlayerWeaponForDObj 00830830 (source_part11.cpp:1418).</summary>
    uint DObjWeapon(ReadOnlySpan<byte> image, int entityType)
    {
        uint eFlags = BinaryPrimitives.ReadUInt32LittleEndian(image[(GL.entityState_s.lerp + GL.LerpEntityState.eFlags)..]);
        uint eFlags2 = BinaryPrimitives.ReadUInt32LittleEndian(image[(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2)..]);
        uint weapon = BinaryPrimitives.ReadUInt32LittleEndian(image[(UnionOffset + 12)..]);        // u.turret.ownerNum == u.player.primaryWeapon
        if ((eFlags & 0x300) != 0 && (eFlags2 & 0x10000000u) == 0) weapon = 0;
        if ((eFlags & 0x4000) != 0 && disableWeaponsOnVehicle?.Invoke() == true && (eFlags2 & 0x10000000u) == 0)
        {
            byte seat = image[UnionOffset + 32];                                                    // u.player.vehicleSeat (BG_PlayerStateToEntityState: vehiclePos)
            if (seat < 5 || seat > 10) weapon = 0;
        }
        return entityType == 2 ? 0 : weapon;
    }

    // BG_UpdatePlayerDObj 00830ea0 (bg_animation.cpp:2035-2297) as a composition: body, weapons, the six attachments, the hide part bits.
    Composition? Compose(ClientInfo info, ReadOnlySpan<byte> image, int entityType, bool usingKnife, bool usingGrenade, IT6RetailPlayerContent content)
    {
        if (!info.Valid || info.Model.Length == 0) return null;                                     // 00830ee2: no model, no DObj
        if (!content.TryModel(info.Model, out T6RetailModelRef body))
        {
            Report($"body model '{info.Model}' is not in the client's database");
            return null;
        }
        uint eFlags2 = BinaryPrimitives.ReadUInt32LittleEndian(image[(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2)..]);
        var inputs = new T6RetailWeaponInputs(DObjWeapon(image, entityType),
            BinaryPrimitives.ReadUInt32LittleEndian(image[GL.entityState_s.weapon..]),
            BinaryPrimitives.ReadUInt32LittleEndian(image[(UnionOffset + 16)..]),                  // u.player.stowedWeapon (the freeCameraLockOnAllowed / heatVal alias)
            BinaryPrimitives.ReadUInt32LittleEndian(image[(UnionOffset + 24)..]),                  // u.player.meleeWeapon (pivotOffset / data[6])
            BinaryPrimitives.ReadUInt32LittleEndian(image[(UnionOffset + 20)..]),                  // offhand (turret.overheating)
            image[GL.entityState_s.weaponModel],
            BinaryPrimitives.ReadUInt32LittleEndian(image[(GL.entityState_s.lerp + GL.LerpEntityState.eFlags)..]), eFlags2, entityType,
            usingKnife, usingGrenade, image[UnionOffset + 29], info.LeftHandGun, info.HideClip, info.ShowClip);                                    // ci->usingKnife / usingGrenade; u.player.meleeWeaponModel (BG_PlayerStateToEntityState: s[u+29])
        T6RetailWeaponComposition weapons = content.ComposeWeapons(inputs);

        var specs = new List<T6RetailModelSpec>(weapons.Models);
        for (int i = 0; i < 6 && info.AttachModels[i].Length != 0; ++i)                              // 00831166: the loop stops at the first empty model name
        {
            if (!content.TryModel(info.AttachModels[i], out T6RetailModelRef attached))
            {
                Report($"attachment model '{info.AttachModels[i]}' is not in the client's database");
                continue;
            }
            specs.Add(new(attached, info.AttachTags[i], 0, false, Vector3.Zero, Vector3.Zero));       // parentModel 0, ignoreCollision = (mask & 0) != 0
        }
        if (specs.Count + 1 > MaxDObjModels)
        {
            Report("a player DObj exceeds the 32 model mask; the extra models are dropped");
            specs.RemoveRange(MaxDObjModels - 1, specs.Count - (MaxDObjModels - 1));
        }

        Composition composition = Assemble(body, specs);
        int count = composition.Models.Length;

        // The hide part bits (bg_animation.cpp:2204-2289): the held weapon's tags over the whole DObj, the dual wield weapon's and the stowed weapon's over
        // their own model; es->partBits started from zero (2195).
        var boneNames = new string[count][];
        for (int m = 0; m < count; ++m) boneNames[m] = composition.Models[m].Bones;
        if (!info.HideWeapon)
        {
            T6WeaponPresentation.ComputeHidePartBits(boneNames, weapons.HeldHideTags, -1, composition.Hide);
            if (weapons.Dual >= 0 && weapons.Dual < count)
                T6WeaponPresentation.ComputeHidePartBits(boneNames, weapons.DualHideTags, weapons.Dual, composition.Hide);
        }
        else
        {
            // 2238-2266: ci->hideWeapon hides every bone (by name, the first one of the DObj) of the models AttachWeapon added
            for (int m = 1; m < Math.Min(weapons.WeaponEnd, count); ++m)
                T6WeaponPresentation.ComputeHidePartBits(boneNames, composition.Models[m].Bones, -1, composition.Hide);
        }
        if (weapons.Stowed >= 0 && weapons.Stowed < count)
            T6WeaponPresentation.ComputeHidePartBits(boneNames, weapons.StowedHideTags, weapons.Stowed, composition.Hide);
        return composition;
    }

    // DObjCreate's model table of a composition: the models, each one's parent bone across the models before it (modelParents byte), the explicit
    // attachment transforms. A tag the parent lacks leaves the model unparented (reported once).
    Composition Assemble(T6RetailModelRef first, List<T6RetailModelSpec> specs)
    {
        int count = specs.Count + 1;
        var composition = new Composition
        {
            Models = new T6RetailModelRef[count], Wide = new byte[count], Ignore = new bool[count], Explicit = new bool[count],
            Rotation = new Quaternion[count], Translation = new Vector3[count],
        };
        composition.Models[0] = first;
        composition.Wide[0] = 0xff;
        composition.Rotation[0] = Quaternion.Identity;
        int[] starts = new int[count];
        for (int m = 1; m < count; ++m)
        {
            var spec = specs[m - 1];
            composition.Models[m] = spec.Model;
            starts[m] = starts[m - 1] + composition.Models[m - 1].Bones.Length;
            composition.Ignore[m] = spec.IgnoreCollision;
            composition.Rotation[m] = Quaternion.Identity;
            composition.Wide[m] = 0xff;
            if (!string.IsNullOrEmpty(spec.Tag) && (uint)spec.ParentModel < (uint)m)
            {
                int bone = Array.FindIndex(composition.Models[spec.ParentModel].Bones, b => b.Equals(spec.Tag, StringComparison.OrdinalIgnoreCase));
                if (bone >= 0)
                {
                    composition.Wide[m] = checked((byte)(starts[spec.ParentModel] + bone));
                    T6View.AngleVectors(spec.Angles, out var f, out var r, out var up);
                    var matrix = new Matrix4x4(f.X, f.Y, f.Z, 0, -r.X, -r.Y, -r.Z, 0, up.X, up.Y, up.Z, 0, 0, 0, 0, 1);
                    composition.Rotation[m] = Quaternion.CreateFromRotationMatrix(matrix);
                    composition.Translation[m] = spec.Translation;
                    composition.Explicit[m] = composition.Rotation[m] != Quaternion.Identity || spec.Translation != Vector3.Zero;
                }
                else
                    Report($"tag '{spec.Tag}' is absent from model '{composition.Models[spec.ParentModel].Name}'; '{spec.Model.Name}' hangs unparented");
            }
        }
        return composition;
    }

    public byte[]? Build(T6RetailClSnapshot snapshot, int clientNum)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        content ??= provider();
        if (content is null) return null;                                                           // the weapon registry / database is not loaded yet
        AdmitClients(snapshot);

        rows.Clear();
        present.Clear();
        for (int i = 0; i < snapshot.EntityCount; ++i)
        {
            int number = snapshot.EntityNumbers[i];
            short type = BinaryPrimitives.ReadInt16LittleEndian(snapshot.Entity(i)[GL.entityState_s.eType..]);
            if ((uint)number >= T6GameMemory.MAX_GENTITIES) continue;
            if (type == 1 && number == clientNum) continue;                                         // the recipient's own body is not in the lane (Ferrite parity)
            if (type is 1 or 2 or 3 or 4) { rows.Add(i); present.Add(number); }
        }
        foreach (int number in entries.Keys.Where(number => !present.Contains(number)).ToArray()) entries.Remove(number);

        int recipient = (uint)clientNum < (uint)T6GameMemory.MAX_CLIENTS ? clientNum : 0;
        BinaryWriter body = writer.Begin(recipient, levelGeneration, this, content, snapshot.ServerTime);
        body.Write(rows.Count);
        foreach (int row in rows)
        {
            ReadOnlySpan<byte> image = snapshot.Entity(row);
            int number = snapshot.EntityNumbers[row];
            int type = BinaryPrimitives.ReadInt16LittleEndian(image[GL.entityState_s.eType..]);
            Vector3 origin = Evaluate(ReadTrajectory(image, PosOffset), snapshot.ServerTime);
            Vector3 angles = Evaluate(ReadTrajectory(image, AposOffset), snapshot.ServerTime);
            Vector3 velocity = ReadVector(image, PosOffset + 24);
            body.Write(number);
            body.Write(0);                                                                          // retail entities carry no generation (the movement lane's is 0 too)
            body.Write(origin.X); body.Write(origin.Y); body.Write(origin.Z);
            T6View.AngleVectors(angles, out var forward, out var right, out var up);
            var basis = new Matrix4x4(forward.X, forward.Y, forward.Z, 0, -right.X, -right.Y, -right.Z, 0, up.X, up.Y, up.Z, 0, 0, 0, 0, 1);
            var rotation = Quaternion.CreateFromRotationMatrix(basis);
            body.Write(rotation.X); body.Write(rotation.Y); body.Write(rotation.Z); body.Write(rotation.W);
            body.Write(velocity.X); body.Write(velocity.Y); body.Write(velocity.Z);
            body.Write(BinaryPrimitives.ReadUInt32LittleEndian(image[(GL.entityState_s.lerp + GL.LerpEntityState.eFlags)..]));
            body.Write(type);
            Composition? composition = type == 4 ? null : type == 3 ? ResolveItem(number, image, content) : Resolve(number, type, image, snapshot.ServerTime, content);
            for (int w = 0; w < 5; ++w) body.Write(composition?.Hide[w] ?? 0u);
            if (composition is null) { body.Write(0); continue; }
            WriteModels(body, composition, image);
        }
        output ??= new BinaryWriter(stream);
        stream.SetLength(0);
        writer.Finish(output);
        return stream.ToArray();
    }

    // The entity's composition: the clientinfo of es->clientNum (a corpse: the record copied from it when the entity became a corpse,
    // ResetEntity_Internal), rebuilt only when what BG_UpdatePlayerDObj reads changed (its dobjDirty / weapon comparison at 00830f3a).
    Composition? Resolve(int number, int type, ReadOnlySpan<byte> image, int time, IT6RetailPlayerContent content)
    {
        if (!entries.TryGetValue(number, out Entry? entry)) entries[number] = entry = new Entry();
        int clientNum = image[GL.entityState_s.clientNum];
        if ((uint)clientNum >= ClientInfoCount) return null;
        ClientInfo info = infos[clientNum];
        if (type == 2)
        {
            if (entry.EntityType != 2 || entry.Corpse is null) entry.Corpse = info.Copy();
            info = entry.Corpse;
        }
        else
            entry.Corpse = null;
        entry.EntityType = type;
        uint primary = DObjWeapon(image, type);
        if (type == 1)
        {
            entry.HasPlayerInputs = true;
            entry.Primary = primary;
            entry.Info = info;
            entry.PrimaryWeapon = BinaryPrimitives.ReadUInt32LittleEndian(image[(UnionOffset + 12)..]);
            entry.WeaponModel = image[GL.entityState_s.weaponModel];
            // BG_UpdatePlayerDObj 2111-2115: a new DObj weapon forgets the clip state
            if (info.DObjWeapon != primary)
            {
                if (info.ShowClip || info.HideClip) { info.ShowClip = info.HideClip = false; info.DropWeaponClipTime = 0; info.Dirty(); }   // 2111-2115: also dropWeaponClipTime
                info.DObjWeapon = primary;
            }
            Notetracks(entry, info, image, time, content);
        }
        // CG_UpdateWeaponVisibilityInternal runs for live players only (CG_Player 0046aad0: CG_UpdateWeaponVisibilityInternal before the DObj is added); a corpse keeps the
        // flags of its copy (false).
        bool usingKnife = false, usingGrenade = false;
        if (type == 1)
            content.ConditionState(BinaryPrimitives.ReadInt32LittleEndian(image[(GL.entityState_s.un2 + 4)..]),
                BinaryPrimitives.ReadUInt32LittleEndian(image[(UnionOffset + 20)..]), info.OffhandVisible != 0, out usingKnife, out usingGrenade);
        var key = new Key(info, info.Version, primary, BinaryPrimitives.ReadUInt32LittleEndian(image[GL.entityState_s.weapon..]),
            BinaryPrimitives.ReadUInt32LittleEndian(image[(UnionOffset + 16)..]), image[GL.entityState_s.weaponModel],
            BinaryPrimitives.ReadUInt32LittleEndian(image[(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2)..]) & 0x10000C00u, type,
            content.Revision, (usingKnife ? 1 : 0) | (usingGrenade ? 2 : 0) | image[UnionOffset + 29] << 8 | (int)(BinaryPrimitives.ReadUInt32LittleEndian(image[(UnionOffset + 24)..]) << 16));
        if (!entry.HasKey || !entry.LastKey.Equals(key))
        {
            try
            {
                entry.Composition = Compose(info, image, type, usingKnife, usingGrenade, content);
            }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException or KeyNotFoundException or ArgumentException or OverflowException)
            {
                // Not cached: the next snapshot asks again (a zone that is not complete yet, a model that streams in).
                Report($"entity {number}: {e.Message}");
                entry.Composition = null;
                entry.HasKey = false;
                return null;
            }
            entry.LastKey = key;
            entry.HasKey = true;
        }
        return entry.Composition;
    }

    // CG_ProcessClientNote 00435ef0 (source_part23.cpp:2098-2160) for the players' unflagged notetracks, read by name (I_strnicmp over the whole string):
    //   anim_gunhand = "left" / "right"  leftHandGun = 1 / 0, dobjDirty
    //   drop clip                        hideWeaponClipModel = 1, showReloadClipInHand = 0, dropWeaponClipTime = cg.time (not for a rocket launcher; CG_DropWeaponClip reads it)
    //   attach clip left                 hideWeaponClipModel = 1, showReloadClipInHand = 1
    //   detach clip left                 hideWeaponClipModel = 0, showReloadClipInHand = 0
    // and BG_PlayerAnimation 0083077a: leftHandGun is cleared while the torso animation is 0.
    // The notes come from the clips the derived pose plays (T6DerivedPlayerPoses samples the same numbers on the same snapshot clock: an animation number
    // restarts its clock when first seen), crossed between two snapshots.
    readonly List<string> noteNames = [];

    void Notetracks(Entry entry, ClientInfo info, ReadOnlySpan<byte> image, int time, IT6RetailPlayerContent content)
    {
        int legs = BinaryPrimitives.ReadInt32LittleEndian(image[GL.entityState_s.un2..]);
        int torso = BinaryPrimitives.ReadInt32LittleEndian(image[(GL.entityState_s.un2 + 4)..]);
        if (info.LeftHandGun && (torso & ~0x400) == 0) { info.LeftHandGun = false; info.Dirty(); }
        if (!info.Valid || info.Model.Length == 0 || !content.TryModel(info.Model, out T6RetailModelRef body)) return;
        uint noteWeapon = BinaryPrimitives.ReadUInt32LittleEndian(image[GL.entityState_s.weapon..]) & 0xff;   // (cent->nextState).weapon.weaponData & 0xff
        int clock = ClientTime?.Invoke() ?? time;                                                   // cgameGlob->time
        StepTrack(entry.Legs, legs, time, body.Header, info, content, noteWeapon, clock);
        StepTrack(entry.Torso, torso, time, body.Header, info, content, noteWeapon, clock);
    }

    void StepTrack(AnimTrack track, int animation, int time, uint bodyHeader, ClientInfo info, IT6RetailPlayerContent content, uint noteWeapon, int clock)
    {
        bool restarted = track.Animation != animation;
        if (restarted) { track.Animation = animation; track.Start = time; track.Last = 0; }
        int now = time - track.Start;
        if ((animation & ~0x400) != 0)
        {
            noteNames.Clear();
            content.CrossedNotetracks(bodyHeader, animation, track.Last, now, restarted, noteNames);
            foreach (string name in noteNames) ApplyNote(info, name, noteWeapon, clock, content);
        }
        track.Last = now;
    }

    static void ApplyNote(ClientInfo info, string name, uint weapon, int clock, IT6RetailPlayerContent content)
    {
        if (name.Equals("anim_gunhand = \"left\"", StringComparison.OrdinalIgnoreCase)) { info.LeftHandGun = true; info.Dirty(); }
        else if (name.Equals("anim_gunhand = \"right\"", StringComparison.OrdinalIgnoreCase)) { info.LeftHandGun = false; info.Dirty(); }
        else if (name.Equals("drop clip", StringComparison.OrdinalIgnoreCase))
        {
            // source_part23.cpp:2131-2140: dropWeaponClipTime = cgameGlob->time unless the weapon is a rocket launcher
            if (!content.IsRocketLauncher(weapon)) info.DropWeaponClipTime = clock;
            info.HideClip = true; info.ShowClip = false; info.Dirty();
        }
        else if (name.Equals("attach clip left", StringComparison.OrdinalIgnoreCase)) { info.HideClip = true; info.ShowClip = true; info.Dirty(); }
        else if (name.Equals("detach clip left", StringComparison.OrdinalIgnoreCase)) { info.HideClip = false; info.ShowClip = false; info.Dirty(); }
    }

    // CG_UpdateWeaponVisibilityInternal 0046c020: the weapon's attach tag world pose through T6RetailWeaponVisibility (rate limited, ci->hideWeapon).
    public void UpdateWeaponVisibility(int clientNum, int time, Func<string, (Vector3 Origin, Vector3 Forward)?> tagWorld, Vector3 viewOrigin,
        T6RetailWeaponVisibility.Trace trace)
    {
        if (content is null || (uint)clientNum >= ClientInfoCount || !entries.TryGetValue(clientNum, out Entry? entry) || !entry.HasPlayerInputs) return;
        ClientInfo info = infos[clientNum];
        if (!info.Valid || !content.WeaponGeometry(entry.Primary, entry.WeaponModel, info.LeftHandGun, out float minsX, out float maxsX, out float baseTransX, out string tag))
            return;
        bool hidden = T6RetailWeaponVisibility.Update(info.HideWeapon, ref info.NextHideWeaponTime, time, random, () =>
            tagWorld(tag) is { } pose
                ? T6RetailWeaponVisibility.IsWeaponVisible(pose.Origin, pose.Forward, minsX, maxsX, baseTransX, viewOrigin, trace)
                : !info.HideWeapon);   // no bone matrix: the state stays
        if (hidden != info.HideWeapon) { info.HideWeapon = hidden; info.Dirty(); }
    }

    // CG_DropWeaponClip 00469ee0 (source_part21.cpp:1302-1385), called by CG_Player (cg_players_mp.cpp:469) for each drawn player with the DObj it posed.
    // dropWeaponClipTime != 0 and cg.time - 100 < dropWeaponClipTime: BG_GetClipWorldModel(primaryWeapon) (none: nothing), the tag_clip matrix of the DObj
    // (none: nothing), the first axis a unit vector, then CG_GetPlayerVelocity and DynEntCl_CreateEntityModel (the caller's part, from the request).
    // dropWeaponClipTime is cleared whenever it was set (1382), thrown or not.
    public T6RetailClipDrop? DropWeaponClip(int entityNumber, int time, Func<string, (Vector3 Origin, Vector3 X, Vector3 Y, Vector3 Z)?> tagMatrix, Func<Vector3> playerVelocity)
    {
        // ci = clientinfo[es->clientNum]: the record the entity was last resolved with
        if (content is null || !entries.TryGetValue(entityNumber, out Entry? entry) || !entry.HasPlayerInputs || entry.Info is not { } info) return null;
        if (info.DropWeaponClipTime == 0) return null;
        T6RetailClipDrop? drop = null;
        if (time - T6ClientDropWeaponClip.WindowMilliseconds < info.DropWeaponClipTime
            && content.ClipWorldModel(entry.PrimaryWeapon) is uint clipModel and not 0
            && info.Valid && content.TryModel(info.Model, out T6RetailModelRef body)
            && tagMatrix("tag_clip") is { } tag
            && T6ClientDropWeaponClip.TryBuild(tag.X, tag.Y, tag.Z, tag.Origin, playerVelocity(), out Matrix4x4 transform, out Vector3 hitPoint, out Vector3 force))
            drop = new T6RetailClipDrop(clipModel, body.Header, transform, hitPoint, force);
        info.DropWeaponClipTime = 0;
        return drop;
    }

    // CG_Item 00432b20 (CIL_library/source_part22.cpp:1463-1538): nothing is drawn with eFlags 0x20, nor (eFlags2 0x800000) without perk 0x35 (the client's own
    // predicted perks: not known here, the item is left out); the DObj is the dropped weapon's world model and its world attachments. An item has no animation:
    // its models go out with their bind poses, as the Ferrite server writes an unanimated DObj.
    Composition? ResolveItem(int number, ReadOnlySpan<byte> image, IT6RetailPlayerContent content)
    {
        if (!entries.TryGetValue(number, out Entry? entry)) entries[number] = entry = new Entry();
        entry.EntityType = 3;
        uint eFlags = BinaryPrimitives.ReadUInt32LittleEndian(image[(GL.entityState_s.lerp + GL.LerpEntityState.eFlags)..]);
        uint eFlags2 = BinaryPrimitives.ReadUInt32LittleEndian(image[(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2)..]);
        uint weapon = BinaryPrimitives.ReadUInt32LittleEndian(image[GL.entityState_s.weapon..]);
        var key = new Key(null, 0, weapon, 0, 0, 0, eFlags2 & 0x800000u | eFlags & 0x20u, 3, content.Revision, 0);
        if (entry.HasKey && entry.LastKey.Equals(key)) return entry.Composition;
        try
        {
            entry.Composition = null;
            if ((eFlags & 0x20) == 0 && (eFlags2 & 0x800000u) == 0)
            {
                var attachments = new List<T6RetailModelSpec>();
                if (content.ComposeItem(weapon, out T6RetailModelRef model, attachments))
                {
                    if (attachments.Count + 1 > MaxDObjModels) attachments.RemoveRange(MaxDObjModels - 1, attachments.Count - (MaxDObjModels - 1));
                    Composition composition = Assemble(model, attachments);
                    composition.Bind = composition.Models.Select(m => content.BindPose(m)).ToArray();
                    for (int m = 0; m < composition.Models.Length; ++m)
                        if (composition.Bind[m].Length != composition.Models[m].Bones.Length)
                            throw new InvalidDataException($"bind pose of '{composition.Models[m].Name}' has {composition.Bind[m].Length} bones, the model {composition.Models[m].Bones.Length}");
                    entry.Composition = composition;
                }
            }
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or KeyNotFoundException or ArgumentException or OverflowException)
        {
            Report($"item {number}: {e.Message}");
            entry.HasKey = false;
            return null;
        }
        entry.LastKey = key;
        entry.HasKey = true;
        return entry.Composition;
    }

    // The derived model records of GPlayerPresentation.BuildPlayerPresentationCore: the animation numbers (entityState un2.anim) and no poses. Record 0 carries
    // no elapsed clip time (ElapsedInfo): this client's clocks start when it first sees a number, as retail's lerpFrame does.
    void WriteModels(BinaryWriter body, Composition composition, ReadOnlySpan<byte> image)
    {
        int count = composition.Models.Length;
        body.Write(count);
        short legs = (short)BinaryPrimitives.ReadInt32LittleEndian(image[GL.entityState_s.un2..]);
        short torso = (short)BinaryPrimitives.ReadInt32LittleEndian(image[(GL.entityState_s.un2 + 4)..]);
        for (int m = 0; m < count; ++m)
        {
            T6RetailModelRef model = composition.Models[m];
            if (!writer.TryModel(model.Header, model.Bones.Length, out int id))
                id = writer.Define(model.Header, model.Name, model.Bones);
            body.Write(id);
            body.Write(composition.Wide[m]);
            body.Write(composition.Ignore[m]);
            if (composition.Bind is { } bind)
            {
                // an item: the v9 record (no flags) with the model's bind pose per bone (translation, rotation)
                body.Write(model.Bones.Length);
                foreach (var (translation, rotation) in bind[m])
                {
                    body.Write(translation.X); body.Write(translation.Y); body.Write(translation.Z);
                    body.Write(rotation.X); body.Write(rotation.Y); body.Write(rotation.Z); body.Write(rotation.W);
                }                continue;
            }
            body.Write(model.Bones.Length | T6PresentationWire.DerivedInfo | T6PresentationWire.PoseOmitted |
                (composition.Explicit[m] ? T6PresentationWire.ExplicitAttach : 0));
            body.Write(legs); body.Write(torso);
            if (composition.Explicit[m])
            {
                Quaternion q = composition.Rotation[m]; Vector3 t = composition.Translation[m];
                body.Write(q.X); body.Write(q.Y); body.Write(q.Z); body.Write(q.W);
                body.Write(t.X); body.Write(t.Y); body.Write(t.Z);
            }
        }
    }
}
