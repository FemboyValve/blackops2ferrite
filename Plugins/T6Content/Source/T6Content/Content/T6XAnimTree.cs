namespace T6.Content;

// ============================================================================
// The XAnim tree runtime (retail xanim.obj): the XAnim_s animation list, the XAnimTree_s instances over it and the
// process-wide XAnimInfo pool they allocate from. One runtime for the client and the server, with no dependency on the
// script VM, the zone database or the engine: the owner supplies the script-string table (IT6XAnimStrings), the DObj
// facts the runtime reads (T6XAnimDObj) and the notify consumers.
//
// Transcribed from the recovered dedicated-server source (E:\GitHub\BlackOps2\Engine\src\AnimModel\xanim.cpp and
// CIL_library\source_part136/137/138.cpp). Each function carries its server address and, where it was located, the
// t6mp client address the oracles run (Tests/XAnimOracle). Float arithmetic is single precision in the retail
// operation order except where a comment names an x87 sequence.
//
// Derived from codex/weapon-viewmodel's Source/BlackOps2CSharp/T6XAnimViewTree.cs (the first-person viewmodel tree,
// flat root over 0x57 leaves): T6XAnimClipInfo, the T6XAnimInfo state fields (Id, PoolIndex, AnimIndex, the XAnimState
// members and CopyStateFrom), T6XAnimInfoPool's free-list discipline (Allocate / Release / Claim / FreeCount /
// NextFree, ExhaustedMessage) and the flat-tree bodies of XAnimSetGoalWeightNode, XAnimClearGoalWeightInternal,
// XAnimInitTime, XAnimCloneInitTime, XAnimUpdateOldTime and XAnimUpdateTimeAndNotetrackLeaf. This file generalises
// them to an arbitrary XAnim_s (nested parents, sync nodes, additive / knob flags, notifies); the viewmodel tree is the
// special case of a root blend with flags 0, and that branch's three retail corpora replay on this runtime unchanged.
//
// The files: T6XAnimTree.cs (data, pool, strings, XAnim_s construction, allocation and lookup),
// T6XAnimTree.Setters.cs (goal weights, knobs, clears, restart, time), T6XAnimTree.Update.cs (the per-frame update,
// sync nodes), T6XAnimTree.Notify.cs (client / server notetrack delivery), T6XAnimCalc.cs (XAnimCalc, DObjCalcAnim),
// T6XAnimDelta.cs (root motion), T6XAnimZoneParts.cs (an XAnimParts of a loaded zone; the only file that needs the
// loader). Docs/T6XAnimTreePort.md has the routine table, the corpora and what a consumer calls.
// ============================================================================

/// <summary>A Com_Error(ERR_DROP) of the XAnim runtime; the message is the client's text.</summary>
internal sealed class T6XAnimError(string message) : InvalidOperationException(message);

/// <summary>The XAnimParts values the tree reads of a leaf animation (the viewmodel branch's clip record).</summary>
/// <param name="Frequency">XAnimParts.frequency: the tree time (0..1) advanced per second at rate 1.</param>
/// <param name="Loop">XAnimParts.bLoop.</param>
/// <param name="LoopEntryTime">XAnimParts.loopEntryTime.</param>
internal readonly record struct T6XAnimClipInfo(float Frequency, bool Loop, float LoopEntryTime);

/// <summary>XAnimNotifyInfo (8 bytes): the notetrack's script string and its time in [0, 1].</summary>
internal readonly record struct T6XAnimNotifyInfo(uint Name, float Time);

/// <summary>
/// XAnimParts as the tree state machine reads it: name, frequency, bLoop, loopEntryTime, the notetracks, the bone name
/// list the animToModel map is built from (names[boneCount[9]]) and, for XAnimCalc, the packed channel data.
/// </summary>
internal sealed class T6XAnimParts
{
    public string Name = "";
    public float Frequency;
    /// <summary>XAnimParts.framerate: frames per second (CScr_GetAnimLength divides numframes by it).</summary>
    public float Framerate;
    public bool Loop;
    public float LoopEntryTime;
    /// <summary>DB_IsXAssetDefault(ASSET_TYPE_XANIMPARTS, name): the default asset stands in for a missing animation.</summary>
    public bool IsDefault;
    /// <summary>XAnimParts.bLeftHandGripIK.</summary>
    public bool LeftHandGripIK;
    /// <summary>XAnimParts.numframes: the index of the last frame (0 for a single pose).</summary>
    public int NumFrames;
    /// <summary>XAnimParts.bDelta / bDelta3D: the clip carries root motion with a 2-component / 4-component rotation.</summary>
    public bool Delta, Delta3D;
    /// <summary>XAnimParts.deltaPart, for a delta clip (T6XAnimDelta.cs).</summary>
    public T6XAnimDeltaPart? DeltaPart;
    /// <summary>XAnimParts.notify[notifyCount], in the asset's order (ascending time).</summary>
    public T6XAnimNotifyInfo[] Notify = [];
    /// <summary>XAnimParts.names: the script string of each animated bone, boneCount[9] of them.</summary>
    public uint[] BoneNames = [];
    /// <summary>The packed channels XAnimCalc decodes (T6XAnimCalc.cs); null for a tree that is only driven.</summary>
    public IT6XAnimPartsData? Data;

    public T6XAnimClipInfo Clip => new(Frequency, Loop, LoopEntryTime);
}

/// <summary>
/// XAnimEntry (0x10): numAnims 0 is a leaf (parts), otherwise a blend node (animParent.flags / animParent.children, the
/// index of its first child entry; the children are consecutive).
/// </summary>
internal struct T6XAnimEntry
{
    public ushort Created;
    public ushort NumAnims;
    public ushort FirstParamIxPlusOne;
    public ushort ParamCount;
    public ushort Parent;
    public T6XAnimParts? Parts;
    public ushort Flags;
    public ushort Children;
}

/// <summary>XAnimParam (0x14): strName[16], fValue.</summary>
internal readonly record struct T6XAnimParam(string Name, float Value);

/// <summary>The animParent.flags bits as the runtime tests them.</summary>
internal static class T6XAnimFlags
{
    /// <summary>The children share one looping time (XAnimUpdateTimeAndNotetrackSyncSubTree wraps it).</summary>
    public const ushort SyncLoop = 1;
    /// <summary>The children share one non-looping time (it stops at 1).</summary>
    public const ushort SyncNonLoop = 2;
    /// <summary>The node that owns the shared time (set by XAnimSetupSyncNodes_r on the node that declares 1 or 2).</summary>
    public const ushort SyncRoot = 4;
    /// <summary>An additive node: XAnimCalc applies it over the blend of its non-additive siblings (XAnimBlend refuses nesting).</summary>
    public const ushort Additive = 0x10;
    /// <summary>The bits a node passes to its descendants in XAnimSetupSyncNodes_r (flags &amp; 99).</summary>
    public const ushort Inherited = 0x63;
    /// <summary>"complete" (0x8) and "client" (0x20): animtree properties the tree state machine itself never tests.</summary>
    public const ushort Complete = 8, Client = 0x20;
    /// <summary>"separate": the knob and tree clears touch only the instances whose owner agrees with the cleared one on this bit.</summary>
    public const ushort Separate = 0x40;
}

/// <summary>
/// XAnim_s: the animation list a tree is an instance of (entries[size], params[paramSize]). The client keeps the list's
/// name and the per-animation names only when g_anim_developer is set (XAnimCreateAnimsWithValues); without them an
/// error names a leaf by its XAnimParts, a blend node by its index and the list as a null string.
/// </summary>
internal sealed class T6XAnims
{
    /// <summary>The list's name, kept for the port's own diagnostics whatever <see cref="Developer"/> says.</summary>
    public readonly string Name;
    public readonly bool Developer;
    public readonly T6XAnimEntry[] Entries;
    public readonly T6XAnimParam[] Params;
    public readonly string?[] AnimNames;
    readonly int logicalSize;

    // ===== XAnimCreateAnimsWithValues (00718b80; t6mp 006fdf60) =====
    public T6XAnims(string name, int size, int paramSize = 0, bool developer = false, int storageEntries = 0)
    {
        if (storageEntries != 0 && storageEntries < size) throw new ArgumentOutOfRangeException(nameof(storageEntries));
        Name = name;
        Developer = developer;
        logicalSize = size;
        // t6zm ZBarrier construction writes a parent into the alignment gap after
        // the three authored entries. A caller may represent that scratch storage
        // explicitly without advertising an additional authored animation.
        Entries = new T6XAnimEntry[storageEntries == 0 ? size : storageEntries];
        Params = new T6XAnimParam[paramSize];
        AnimNames = new string?[size];
    }

    /// <summary>XAnim_s.debugName as an error prints it ("%s" of a null pointer without g_anim_developer).</summary>
    string DebugName => Developer ? Name : "(null)";

    public int Size => logicalSize;

    // ===== XAnimCreate (00718a10; t6mp 006d0600) =====
    public void Create(uint animIndex, T6XAnimParts parts)
    {
        ref T6XAnimEntry entry = ref Entries[animIndex];
        entry.Created = 1;
        entry.NumAnims = 0;
        entry.Parts = parts ?? throw new ArgumentNullException(nameof(parts));
        entry.Flags = 0;
        entry.Children = 0;
        AnimNames[animIndex] = parts.Name;
    }

    // ===== XAnimBlend (00718aa0; t6mp 00458da0) =====
    public void Blend(uint animIndex, string name, uint children, uint num, uint flags)
    {
        ref T6XAnimEntry entry = ref Entries[animIndex];
        entry.Parts = null;
        entry.Flags = (ushort)flags;
        entry.Children = (ushort)children;
        entry.NumAnims = (ushort)num;
        for (uint i = 0; i < num; ++i)
            Entries[entry.Children + i].Parent = (ushort)animIndex;
        if (entry.NumAnims != 0 && (entry.Flags & T6XAnimFlags.Additive) != 0)
        {
            for (uint parent = entry.Parent; parent != 0; parent = Entries[parent].Parent)
                if (Entries[parent].NumAnims != 0 && (Entries[parent].Flags & T6XAnimFlags.Additive) != 0)
                    throw new T6XAnimError("\u0015Do not nest additives");
        }
        AnimNames[animIndex] = name;
    }

    // ===== XAnimSetupSyncNodes_r (0071ca30; t6mp 008de350) from the root: Scr_EndLoadAnimTrees (cscr_animtree.cpp) and
    // the dog animation list call it as (anims, 0, 0) once every entry exists =====
    public void SetupSyncNodes() => SetupSyncNodes_r(0, 0);

    void SetupSyncNodes_r(uint animIndex, int flags)
    {
        uint index = animIndex;
        if ((flags & 3) != 0)
        {
            ref T6XAnimEntry entry = ref Entries[index];
            if (entry.NumAnims == 0)
            {
                T6XAnimParts parts = entry.Parts!;
                if (parts.Loop == ((flags & 1) != 0))
                    return;
                if (parts.IsDefault)
                    return;
                if ((flags & 1) == 0)
                    throw new T6XAnimError($"\u0015animation '{GetAnimDebugName(animIndex)}' in '{DebugName}' cannot be sync nonlooping and looping");
                throw new T6XAnimError($"\u0015animation '{GetAnimDebugName(animIndex)}' in '{DebugName}' cannot be sync looping and nonlooping");
            }
            if ((entry.Flags & 3) != 0)
            {
                int depth = 0;
                do
                {
                    index = Entries[index].Children;
                    ++depth;
                }
                while (Entries[index].NumAnims != 0);
                throw new T6XAnimError($"\u0015duplicate specification of animation sync in '{DebugName}', {depth} nodes above '{GetAnimDebugName(animIndex)}'");
            }
        }
        ushort numAnims = Entries[index].NumAnims;
        if (numAnims == 0)
            return;
        ushort own = Entries[index].Flags;
        int passed = (own & T6XAnimFlags.Inherited) | flags;
        if ((own & 3) != 0)
        {
            if ((own & 3) == 3)
                throw new T6XAnimError("\u0015animation cannot be sync looping and sync nonlooping");
            Entries[index].Flags |= T6XAnimFlags.SyncRoot;
        }
        Entries[index].Flags |= (ushort)flags;
        for (int i = 0; i < numAnims; ++i)
            SetupSyncNodes_r((uint)(Entries[index].Children + i), passed);
    }

    // ===== XAnimGetAnimIndex (00718d60): the first leaf whose parts name is the name, -1 without one =====
    public int GetAnimIndex(string name)
    {
        for (int i = 0; i < Size; ++i)
            if (Entries[i].NumAnims == 0 && Entries[i].Parts is { } parts && string.CompareOrdinal(parts.Name, name) == 0)
                return i;
        return -1;
    }

    // ===== XAnimGetAnimName (0071af40) =====
    public string GetAnimName(uint animIndex) => Entries[animIndex].NumAnims == 0 ? Entries[animIndex].Parts!.Name : "";

    // ===== XAnimGetAnimDebugName (0071af60) =====
    public string GetAnimDebugName(uint animIndex)
    {
        string? name = Developer ? AnimNames[animIndex] : null;
        if (name is not null)
        {
            if (Entries[animIndex].NumAnims == 0 && Entries[animIndex].Parts!.IsDefault)
                return $"^3{name} (missing)";
            return name;
        }
        return Entries[animIndex].NumAnims == 0 ? Entries[animIndex].Parts!.Name : animIndex.ToString();
    }

    // ===== XAnimIsLooped (0071ce30) =====
    public bool IsLooped(uint animIndex) =>
        Entries[animIndex].NumAnims != 0 ? (Entries[animIndex].Flags & 1) != 0 : Entries[animIndex].Parts!.Loop;

    // ===== XAnimGetParamValue (0071d120): strncmp over 16 characters =====
    public bool GetParamValue(uint animIndex, string paramName, out float value)
    {
        ref T6XAnimEntry entry = ref Entries[animIndex];
        string wanted = paramName.Length > 16 ? paramName[..16] : paramName;
        for (int i = 0; i < entry.ParamCount; ++i)
        {
            T6XAnimParam param = Params[(ushort)(entry.FirstParamIxPlusOne - 1) + i];
            string have = param.Name.Length > 16 ? param.Name[..16] : param.Name;
            if (string.CompareOrdinal(have, wanted) == 0)
            {
                value = param.Value;
                return true;
            }
        }
        value = 0.0f;
        return false;
    }

    // ===== XAnimGetParamValueTree (0071d190): asks the animation and then each parent; the retail routine returns
    // false whether or not a value was written =====
    public bool GetParamValueTree(uint animIndex, string paramName, ref float value)
    {
        while (animIndex != 0)
        {
            if (GetParamValue(animIndex, paramName, out float found))
            {
                value = found;
                break;
            }
            animIndex = Entries[animIndex].Parent;
        }
        return false;
    }
}

/// <summary>
/// The script strings the runtime owns references on: the animToModel map of every leaf instance (a binary string,
/// SL_GetStringOfSize) and the notify name of an instance. The client's table is process wide, as the pool is.
/// </summary>
internal interface IT6XAnimStrings
{
    /// <summary>SL_GetStringOfSize(map, 0, map.Length): the string of these bytes, with one reference taken.</summary>
    uint GetStringOfSize(ReadOnlySpan<byte> bytes);
    /// <summary>The bytes of a binary string.</summary>
    ReadOnlySpan<byte> Bytes(uint handle);
    /// <summary>The LOCK-incremented reference a clone takes (RefString.data + 1).</summary>
    void AddRef(uint handle);
    /// <summary>The decrement, with SL_FreeString when it reaches zero.</summary>
    void Release(uint handle);
    /// <summary>g_endNotetrackName: SL_GetStringOfSize("end", 0, 4), taken by XAnimInit.</summary>
    uint EndNotetrackName { get; }
    /// <summary>scr_const.jumpcut (t6mp 024e57a6): the notetrack XAnimCalcParts stops interpolating at.</summary>
    uint JumpcutName { get; }
}

/// <summary>
/// A script-string table for the runtime's own strings, by content with reference counts: what a tree needs when no
/// script VM owns the strings (the oracle tests, a tool). Handles are never reused.
/// </summary>
internal sealed class T6XAnimStringTable : IT6XAnimStrings
{
    sealed class Entry(byte[] bytes)
    {
        public readonly byte[] Bytes = bytes;
        public int References;
    }

    readonly Dictionary<string, uint> byContent = new(StringComparer.Ordinal);
    readonly Dictionary<uint, Entry> entries = [];
    uint next = 1;

    public T6XAnimStringTable()
    {
        EndNotetrackName = GetStringOfSize("end\0"u8);
        JumpcutName = GetStringOfSize("jumpcut\0"u8);
    }

    public uint EndNotetrackName { get; }
    public uint JumpcutName { get; }

    static string Key(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes);

    public uint GetStringOfSize(ReadOnlySpan<byte> bytes)
    {
        string key = Key(bytes);
        if (!byContent.TryGetValue(key, out uint handle))
        {
            handle = next++;
            byContent.Add(key, handle);
            entries.Add(handle, new Entry(bytes.ToArray()));
        }
        ++entries[handle].References;
        return handle;
    }

    public ReadOnlySpan<byte> Bytes(uint handle) => entries[handle].Bytes;

    public void AddRef(uint handle) => ++entries[handle].References;

    public void Release(uint handle)
    {
        Entry entry = entries[handle];
        if (--entry.References == 0)
        {
            entries.Remove(handle);
            byContent.Remove(Key(entry.Bytes));
        }
    }

    /// <summary>The references held on a string (0 once it was freed).</summary>
    public int References(uint handle) => entries.TryGetValue(handle, out Entry? entry) ? entry.References : 0;

    /// <summary>The references held on the string of these bytes, without taking one.</summary>
    public int References(ReadOnlySpan<byte> bytes) => byContent.TryGetValue(Key(bytes), out uint handle) ? entries[handle].References : 0;

    /// <summary>Every reference the table holds, its own on the two constant names excluded.</summary>
    public int TotalReferences => entries.Values.Sum(e => e.References) - 2;
}

/// <summary>One XAnimInfo (0x40): an instance of an animation in a tree, with its links, its notify and its XAnimState.</summary>
internal sealed class T6XAnimInfo
{
    /// <summary>A number unique for the life of the pool (a pool node is reused, an Id is not).</summary>
    public int Id;
    /// <summary>The instance's node in the pool (g_xAnimInfo index, 1..4095).</summary>
    public int PoolIndex;

    // XAnimInfo +0x00 .. +0x13
    public ushort NotifyChild;
    public short NotifyIndex;
    public uint NotifyName;
    public ushort NotifyType;
    public ushort Prev;
    public ushort Next;
    public ushort Children;
    public ushort Parent;
    public ushort AnimIndex;
    /// <summary>The animToModel string of a leaf instance; 0 for a blend node.</summary>
    public uint AnimToModel;
    // XAnimInfo +0x14: the entry's union, copied by XAnimAllocInfoWithParent (parts for a leaf, flags / children for a blend node).
    public T6XAnimParts? Parts;
    public ushort Flags;
    public ushort FirstChildAnim;

    // XAnimState +0x18
    public float CurrentAnimTime;
    public float OldTime;
    public short CycleCount;
    public short OldCycleCount;
    public float GoalTime;
    public float GoalWeight;
    public float Weight;
    public float Rate;
    public bool InstantWeightChange;

    /// <summary>The XAnimState assignment of XAnimCloneAnimInfo (the notify members are copied by the caller).</summary>
    internal void CopyStateFrom(T6XAnimInfo from)
    {
        CurrentAnimTime = from.CurrentAnimTime;
        OldTime = from.OldTime;
        CycleCount = from.CycleCount;
        OldCycleCount = from.OldCycleCount;
        GoalTime = from.GoalTime;
        GoalWeight = from.GoalWeight;
        Weight = from.Weight;
        Rate = from.Rate;
        InstantWeightChange = from.InstantWeightChange;
    }

    /// <summary>The zeroed XAnimState every allocation site writes.</summary>
    internal void ClearState()
    {
        CurrentAnimTime = 0.0f;
        OldTime = 0.0f;
        CycleCount = 0;
        OldCycleCount = 0;
        GoalTime = 0.0f;
        GoalWeight = 0.0f;
        Weight = 0.0f;
        Rate = 0.0f;
        InstantWeightChange = false;
    }
}

/// <summary>
/// The thread's XAnim command recorder (the two callbacks at +0x84 / +0x88 of the block the setters reach through
/// thread local storage). Its installer is not identified, so nothing in the port supplies one: the client's own is
/// null in every oracle run. The call sites are kept so an owner can be attached without touching the setters.
/// </summary>
internal interface IT6XAnimCommandRecorder
{
    /// <summary>The recorder's clock (+0x10 of the block), in milliseconds.</summary>
    int Time { get; }
    /// <summary>+0x84: (cmdIndex, infoIndex, time).</summary>
    void GoalWeightChanged(int cmdIndex, int infoIndex, int time);
    /// <summary>+0x88: (cmdIndex, infoIndex).</summary>
    void TimeChanged(int cmdIndex, int infoIndex);
}

/// <summary>
/// The process-wide XAnim state: g_xAnimInfo (4096 nodes of 0x40 bytes, node 0 the head of the free list and never
/// allocated), the script strings, g_endNotetrackName, and the notify lists the update writes to (g_clientList,
/// g_currList). XAnimInit (00718780; t6mp 00410770) chains node k to k + 1 and back; XAnimAllocInfoWithParent takes the
/// node after the head and XAnimFreeInfo pushes the freed node in front, so allocation is last freed, first reused.
/// Every tree of a process shares one pool.
/// </summary>
internal sealed class T6XAnimInfoPool
{
    public const int Capacity = 0x1000;
    /// <summary>The Com_Error text (its first byte, 0x15, is part of the string).</summary>
    public const string ExhaustedMessage = "\u0015exceeded maximum number of anim info";

    readonly T6XAnimInfo[] nodes = new T6XAnimInfo[Capacity];
    readonly bool[] live = new bool[Capacity];
    int nextId = 1;

    public T6XAnimInfoPool(IT6XAnimStrings? strings = null)
    {
        Strings = strings ?? new T6XAnimStringTable();
        for (int k = 0; k < Capacity; ++k)
            nodes[k] = new T6XAnimInfo { PoolIndex = k, Prev = (ushort)((k + Capacity - 1) % Capacity), Next = (ushort)((k + 1) % Capacity) };
        live[0] = true;
    }

    public IT6XAnimStrings Strings { get; }

    /// <summary>g_clientList: where XAnimAddClientNotify puts a notetrack; null drops it, as the client does outside the callers that set one.</summary>
    public T6XAnimClientNotifyList? ClientNotifyList { get; set; }

    /// <summary>g_currList: the server notify list of the update in progress; null delivers through <see cref="ServerNotify"/> at once.</summary>
    public T6XAnimServerNotifyList? ServerNotifyList { get; set; }

    /// <summary>NotifyServerNotetrack's direct delivery (Scr_AddConstString(notetrackName), Scr_NotifyNum(entnum - 1, 0, notifyName, 1)).</summary>
    public Action<int, uint, uint>? ServerNotify { get; set; }

    /// <summary>demo.state == DEMO_STATE_PLAYING, which XAnimSetTime reads.</summary>
    public Func<bool>? DemoPlaying { get; set; }

    public IT6XAnimCommandRecorder? CommandRecorder { get; set; }

    /// <summary>Com_PrintWarning(0x12, ...): XAnimCalc's "max calculation buffer exceeded", after which it returns.</summary>
    public Action<string>? Warning { get; set; }

    /// <summary>The leaf animToModel references the trees of this pool hold (one per leaf instance, plus what a failed allocation left).</summary>
    public int StringReferences { get; private set; }

    internal void TakeStringReference() => ++StringReferences;

    internal void ReleaseStringReference() => --StringReferences;

    public T6XAnimInfo this[uint index] => nodes[index];

    public T6XAnimInfo this[int index] => nodes[index];

    /// <summary>XAnimAllocInfoWithParent's allocation: the node after the head; the client's error when the pool is empty.</summary>
    public int Allocate()
    {
        int index = nodes[0].Next;
        if (index == 0)
            throw new T6XAnimError(ExhaustedMessage);
        nodes[0].Next = nodes[index].Next;
        nodes[nodes[0].Next].Prev = 0;
        live[index] = true;
        nodes[index].Id = nextId++;
        return index;
    }

    /// <summary>XAnimFreeInfo's tail: the node goes in front of the free list.</summary>
    public void Release(int index)
    {
        if (index <= 0 || index >= Capacity || !live[index])
            throw new InvalidOperationException($"XAnimInfo {index} is not allocated");
        live[index] = false;
        nodes[index].Prev = 0;
        nodes[index].Next = nodes[0].Next;
        int head = nodes[0].Next;
        nodes[0].Next = (ushort)index;
        nodes[head].Prev = nodes[0].Next;
    }

    /// <summary>
    /// Takes a specific free node (unlinks it from the free list): the seam that lets a differential start a tree from
    /// the client's own node indices instead of reaching them through the allocator.
    /// </summary>
    public void Claim(int index)
    {
        if (index <= 0 || index >= Capacity || live[index])
            throw new InvalidOperationException($"XAnimInfo {index} is not free");
        int after = nodes[index].Next;
        int before = nodes[index].Prev;
        nodes[before].Next = (ushort)after;
        nodes[after].Prev = (ushort)before;
        live[index] = true;
        nodes[index].Id = nextId++;
    }

    public bool IsLive(int index) => index > 0 && index < Capacity && live[index];

    /// <summary>The nodes still free (the client's array has Capacity - 1 allocatable ones).</summary>
    public int FreeCount
    {
        get
        {
            int count = 0;
            for (int i = nodes[0].Next; i != 0; i = nodes[i].Next)
                ++count;
            return count;
        }
    }

    /// <summary>The next <paramref name="depth"/> nodes the allocator will hand out, in order.</summary>
    public int[] NextFree(int depth)
    {
        var result = new List<int>();
        for (int i = nodes[0].Next; i != 0 && result.Count < depth; i = nodes[i].Next)
            result.Add(i);
        return [.. result];
    }
}

/// <summary>
/// The DObj members the XAnim runtime reads: the tree, the models' bone names (XAnimInitModelMap), the entity number the
/// server notifies name (DObj.entnum, the entity number + 1; 0 for an object without an entity) and, for DObjCalcAnim,
/// the models' bone counts and base rotations, the skeleton's computed-part bits and the flags byte.
/// </summary>
internal sealed class T6XAnimDObj
{
    public T6XAnimTree? Tree;
    /// <summary>models[i]->boneNames: the script string of every bone, model by model in DObj order.</summary>
    public uint[][] ModelBoneNames = [];
    /// <summary>The models as DObjCalcAnim reads them, parallel to <see cref="ModelBoneNames"/>; only pose evaluation needs them.</summary>
    public T6XAnimModel[] Models = [];
    public int EntNum;
    /// <summary>DObj.skel.partBits.anim: the bones whose locals this skeleton already holds.</summary>
    public readonly uint[] SkelAnimPartBits = new uint[5];
    /// <summary>DObj.flags; DObjCalcAnim keeps bit 0x10 (a weighted clip has bLeftHandGripIK).</summary>
    public byte Flags;

    public int NumBones => ModelBoneNames.Sum(m => m.Length);
}

/// <summary>XAnimTree_s (8 bytes): the animation list, the root info (children) and the script instance.</summary>
internal sealed partial class T6XAnimTree
{
    // ===== XAnimCreateTree (00718d10; t6mp 00423e10) =====
    public T6XAnimTree(T6XAnims anims, T6XAnimInfoPool pool)
    {
        Anims = anims ?? throw new ArgumentNullException(nameof(anims));
        Pool = pool ?? throw new ArgumentNullException(nameof(pool));
    }

    public T6XAnims Anims { get; }
    public T6XAnimInfoPool Pool { get; }
    /// <summary>tree->children: the pool node of the root info, 0 for an empty tree.</summary>
    public ushort Children;
    public short Inst;

    /// <summary>delta_min (t6mp 00c5693c).</summary>
    public const float DeltaMin = 0.001f;

    /// <summary>The root's info, or null for an empty tree.</summary>
    public T6XAnimInfo? Root => Children == 0 ? null : Pool[Children];

    /// <summary>The child instances of an info in list order.</summary>
    public IEnumerable<T6XAnimInfo> ChildrenOf(T6XAnimInfo info)
    {
        for (uint i = info.Children; i != 0; i = Pool[i].Next)
            yield return Pool[i];
    }

    /// <summary>Every instance of the tree, depth first in list order.</summary>
    public IEnumerable<T6XAnimInfo> Infos()
    {
        if (Children == 0)
            yield break;
        var stack = new Stack<uint>();
        stack.Push(Children);
        while (stack.Count > 0)
        {
            T6XAnimInfo info = Pool[stack.Pop()];
            yield return info;
            var children = new List<uint>();
            for (uint i = info.Children; i != 0; i = Pool[i].Next)
                children.Add(i);
            for (int k = children.Count - 1; k >= 0; --k)
                stack.Push(children[k]);
        }
    }

    // ===== XAnimInitModelMap (00718e00; t6mp 00701620) and XAnimGetAnimMap (00718e90; t6mp 0042ec60) =====
    // The model map is an open-addressed table keyed by the bone's script string (name & 0x1ff, linear probe), filled
    // in DObj bone order: a lookup therefore finds the FIRST bone of that name. The animToModel string is
    // { flags[5] (bit 0x80000000 >> (bone & 31) of word bone >> 5), boneCount, boneToModel[boneCount] }; an animated
    // bone the object lacks maps to 0x9f.
    public static uint XAnimGetAnimMap(T6XAnimInfoPool pool, T6XAnimParts parts, T6XAnimDObj obj) =>
        pool.Strings.GetStringOfSize(BuildAnimMap(parts, obj));

    /// <summary>The bytes of the animToModel string of an animation on an object.</summary>
    public static byte[] BuildAnimMap(T6XAnimParts parts, T6XAnimDObj obj)
    {
        var first = new Dictionary<uint, int>();
        int flat = 0;
        foreach (uint[] model in obj.ModelBoneNames)
            foreach (uint name in model)
            {
                first.TryAdd(name, flat);
                ++flat;
            }
        int boneCount = parts.BoneNames.Length;
        byte[] map = new byte[boneCount + 0x15];
        Span<uint> flags = stackalloc uint[5];
        flags.Clear();
        for (int i = 0; i < boneCount; ++i)
        {
            if (first.TryGetValue(parts.BoneNames[i], out int bone))
            {
                map[0x15 + i] = (byte)bone;
                flags[bone >> 5] |= 0x80000000u >> (bone & 0x1f);
            }
            else
            {
                map[0x15 + i] = 0x9f;
            }
        }
        for (int i = 0; i < 5; ++i)
            BitConverter.TryWriteBytes(map.AsSpan(i * 4), flags[i]);
        map[0x14] = (byte)boneCount;
        return map;
    }

    // ===== XAnimGetInfoIndex_r (0071ad80; t6mp 008dda70) =====
    // An explicit depth-first search with 16 levels of stack. Among the children of a node, a child whose animIndex
    // equals the one visited just before it is skipped: of the instances a restart cloned, only the first is searched.
    internal uint GetInfoIndex_r(uint animIndex, uint infoIndex)
    {
        Span<uint> visitedAnimIndex = stackalloc uint[16];
        Span<uint> resultStack = stackalloc uint[16];
        Span<uint> childStack = stackalloc uint[16];
        int depth = 0;
        resultStack[0] = infoIndex;
        visitedAnimIndex[0] = 0;
        if (Pool[infoIndex].AnimIndex == animIndex)
            return infoIndex;
        while (true)
        {
            uint child = Pool[resultStack[depth]].Children;
            bool descended = false;
            while (true)
            {
                if (depth < 0)
                    return 0;
                for (; child != 0; child = Pool[child].Next)
                {
                    if (Pool[child].AnimIndex != visitedAnimIndex[depth])
                    {
                        visitedAnimIndex[depth] = Pool[child].AnimIndex;
                        if (depth + 1 >= 16)
                            throw new T6XAnimError("XAnimGetInfoIndex_r: the tree is deeper than the client's 16-level search stack");
                        resultStack[depth + 1] = child;
                        childStack[depth] = child;
                        ++depth;
                        visitedAnimIndex[depth] = 0;
                        if (Pool[child].AnimIndex == animIndex)
                            return child;
                        descended = true;
                        break;
                    }
                }
                if (descended)
                    break;
                --depth;
                if (depth >= 0)
                    child = Pool[childStack[depth]].Next;
            }
        }
    }

    // ===== XAnimGetInfoIndex (0071ae60) =====
    public uint XAnimGetInfoIndex(uint animIndex) => Children != 0 ? GetInfoIndex_r(animIndex, Children) : 0;

    /// <summary>The first info of the animation, or null.</summary>
    public T6XAnimInfo? GetInfo(uint animIndex)
    {
        uint index = XAnimGetInfoIndex(animIndex);
        return index != 0 ? Pool[index] : null;
    }

    // ===== XAnimAllocInfoWithParent (0071b9a0; t6mp 008ddb50) =====
    // A pool node, inserted among the parent's children in animIndex order (`after` places it behind equal indices).
    internal uint AllocInfoWithParent(uint animToModel, uint animIndex, uint parentInfoIndex, bool after)
    {
        uint index = (uint)Pool.Allocate();
        uint previous = 0;
        // The client reads g_xAnimInfo[parentInfoIndex].children even for parent 0: node 0 is the free-list head, whose
        // children member is never written, so a root allocation always starts from an empty list.
        uint next = Pool[parentInfoIndex].Children;
        if (!after)
        {
            while (next != 0 && Pool[next].AnimIndex < animIndex)
            {
                previous = next;
                next = Pool[next].Next;
            }
        }
        else
        {
            while (next != 0 && Pool[next].AnimIndex <= animIndex)
            {
                previous = next;
                next = Pool[next].Next;
            }
        }
        T6XAnimInfo info = Pool[index];
        info.AnimIndex = (ushort)animIndex;
        info.Prev = (ushort)previous;
        info.Next = (ushort)next;
        info.Children = 0;
        info.Parent = (ushort)parentInfoIndex;
        info.AnimToModel = animToModel;
        ref T6XAnimEntry entry = ref Anims.Entries[animIndex];
        info.Parts = entry.Parts;
        info.Flags = entry.Flags;
        info.FirstChildAnim = entry.Children;
        if (next != 0)
            Pool[next].Prev = (ushort)index;
        if (previous != 0)
            Pool[previous].Next = (ushort)index;
        else if (parentInfoIndex != 0)
            Pool[parentInfoIndex].Children = (ushort)index;
        else
            Children = (ushort)index;
        return index;
    }

    /// <summary>
    /// The seam of the retail differentials (Tests/XAnimOracle): an instance placed on a SPECIFIC pool node, appended
    /// to its parent's children, so an update can start from the client's own node indices and arbitrary XAnimState
    /// instead of reaching them through the setters. The caller writes the state; a leaf's animToModel reference
    /// (already taken by the caller) becomes the instance's.
    /// </summary>
    internal T6XAnimInfo LoadInfo(int poolIndex, uint animIndex, uint parentInfoIndex, uint animToModel)
    {
        Pool.Claim(poolIndex);
        T6XAnimInfo info = Pool[poolIndex];
        uint last = 0;
        for (uint child = parentInfoIndex != 0 ? Pool[parentInfoIndex].Children : Children; child != 0; child = Pool[child].Next)
            last = child;
        info.AnimIndex = (ushort)animIndex;
        info.Prev = (ushort)last;
        info.Next = 0;
        info.Children = 0;
        info.Parent = (ushort)parentInfoIndex;
        info.AnimToModel = animToModel;
        if (animToModel != 0)
            Pool.TakeStringReference();
        ref T6XAnimEntry entry = ref Anims.Entries[animIndex];
        info.Parts = entry.Parts;
        info.Flags = entry.Flags;
        info.FirstChildAnim = entry.Children;
        info.ClearState();
        ClearNotify(info);
        if (last != 0)
            Pool[last].Next = (ushort)poolIndex;
        else if (parentInfoIndex != 0)
            Pool[parentInfoIndex].Children = (ushort)poolIndex;
        else
            Children = (ushort)poolIndex;
        return info;
    }

    static void ClearNotify(T6XAnimInfo info)
    {
        info.NotifyName = 0;
        info.NotifyIndex = -1;
        info.NotifyChild = 0;
        info.NotifyType = 0;
    }

    // ===== XAnimEnsureGoalWeightParent (0071bb10; t6mp 008ddcb0) =====
    // The info of a blend node, created with every ancestor it lacks. A created root starts at weight 1, rate 1; any
    // other created parent starts cleared (the caller's setter gives it a weight, or the update frees it).
    internal uint EnsureGoalWeightParent(uint animIndex)
    {
        uint index;
        if (animIndex == 0)
        {
            if (Children != 0)
                return Children;
            index = AllocInfoWithParent(0, 0, 0, false);
            T6XAnimInfo root = Pool[index];
            root.ClearState();
            root.GoalWeight = 1.0f;
            root.Weight = 1.0f;
            root.GoalTime = 0.0f;
            root.Rate = 1.0f;
        }
        else
        {
            uint parent = EnsureGoalWeightParent(Anims.Entries[animIndex].Parent);
            for (uint child = Pool[parent].Children; child != 0; child = Pool[child].Next)
                if (Pool[child].AnimIndex == animIndex)
                    return child;
            index = AllocInfoWithParent(0, animIndex, parent, false);
            Pool[index].ClearState();
        }
        ClearNotify(Pool[index]);
        return index;
    }

    // ===== XAnimAllocInfoIndex (0071bc20; t6mp 008dfc10) =====
    // The parents first, then the leaf's animToModel string (one reference, taken BEFORE the allocation: a failed
    // allocation leaves it behind, as the client does), then the node.
    internal uint AllocInfoIndex(T6XAnimDObj obj, uint animIndex, bool after)
    {
        uint animToModel = 0;
        uint parent = 0;
        if (animIndex != 0)
        {
            parent = EnsureGoalWeightParent(Anims.Entries[animIndex].Parent);
            if (Anims.Entries[animIndex].NumAnims == 0)
            {
                animToModel = XAnimGetAnimMap(Pool, Anims.Entries[animIndex].Parts!, obj);
                Pool.TakeStringReference();
            }
        }
        else if (Anims.Entries[0].NumAnims == 0)
        {
            // The client allocates animation 0 with animToModel 0 whatever the entry is, so a leaf at index 0 would be
            // driven as a blend node over the bytes of its parts pointer.
            throw new T6XAnimError("XAnimAllocInfoIndex: animation 0 of an XAnim_s must be a blend node");
        }
        return AllocInfoWithParent(animToModel, animIndex, parent, after);
    }

    // ===== XAnimFreeInfo (00719360; t6mp 008dcce0) =====
    // A blend node frees its children first (the head of the list each time); a leaf releases its animToModel string.
    // The node is unlinked, its notify name released (XAnimClearServerNotify) and pushed on the free list.
    internal void FreeInfo(uint infoIndex)
    {
        T6XAnimInfo info = Pool[infoIndex];
        if (Pool.CommandRecorder is { } recorder)
            recorder.GoalWeightChanged(-1, (int)infoIndex, recorder.Time);
        if (info.AnimToModel == 0)
        {
            while (info.Children != 0)
                FreeInfo(info.Children);
        }
        else
        {
            Pool.Strings.Release(info.AnimToModel);
            Pool.ReleaseStringReference();
            info.AnimToModel = 0;
        }
        ushort previous = info.Prev;
        ushort next = info.Next;
        if (previous == 0)
        {
            if (info.Parent == 0)
                Children = next;
            else
                Pool[info.Parent].Children = next;
        }
        else
        {
            Pool[previous].Next = next;
        }
        if (next != 0)
            Pool[next].Prev = previous;
        XAnimClearServerNotify(info);
        Pool.Release((int)infoIndex);
    }

    // ===== XAnimCheckFreeInfo (007194a0; t6mp 008dce30) =====
    internal void CheckFreeInfo(uint infoIndex, int keep)
    {
        T6XAnimInfo info = Pool[infoIndex];
        if (info.Weight == 0.0f)
            keep = 0;
        uint child = info.Children;
        while (child != 0)
        {
            uint next = Pool[child].Next;
            CheckFreeInfo(child, keep);
            child = next;
        }
        if (info.Children == 0 && keep == 0 && info.GoalWeight == 0.0f)
            FreeInfo(infoIndex);
    }

    // ===== XAnimFreeTree (00718d30; t6mp 006e8910), the Free callback being the owner's =====
    public void XAnimFreeTree()
    {
        if (Children != 0)
            FreeInfo(Children);
    }

    // ===== XAnimClearServerNotify (007192f0) =====
    internal void XAnimClearServerNotify(T6XAnimInfo info)
    {
        if (info.NotifyName != 0)
        {
            Pool.Strings.Release(info.NotifyName);
            info.NotifyName = 0;
        }
        info.NotifyIndex = -1;
    }

    // ===== XAnimCloneAnimInfo (0071cfe0; t6mp 008de490) =====
    void CloneAnimInfo(T6XAnimInfo from, T6XAnimInfo to)
    {
        to.CopyStateFrom(from);
        to.NotifyChild = from.NotifyChild;
        to.NotifyIndex = from.NotifyIndex;
        to.NotifyName = from.NotifyName;
        to.NotifyType = from.NotifyType;
        if (to.NotifyName != 0)
            Pool.Strings.AddRef(to.NotifyName);
    }

    // ===== XAnimCloneAnimTree (0071d0e0) / XAnimCloneAnimTree_r (0071d050; t6mp 008de500) =====
    public static void XAnimCloneAnimTree(T6XAnimTree from, T6XAnimTree to)
    {
        if (!ReferenceEquals(from.Pool, to.Pool))
            throw new ArgumentException("the trees of a clone share the process's pool", nameof(to));
        if (to.Children != 0)
            to.FreeInfo(to.Children);
        to.Inst = from.Inst;
        if (from.Children != 0)
            CloneAnimTree_r(from, to, from.Children, 0);
    }

    static void CloneAnimTree_r(T6XAnimTree from, T6XAnimTree to, uint fromIndex, uint toParent)
    {
        T6XAnimInfoPool pool = from.Pool;
        uint animToModel = pool[fromIndex].AnimToModel;
        if (animToModel != 0)
        {
            pool.Strings.AddRef(animToModel);
            pool.TakeStringReference();
        }
        uint index = to.AllocInfoWithParent(animToModel, pool[fromIndex].AnimIndex, toParent, true);
        to.CloneAnimInfo(pool[fromIndex], pool[index]);
        for (uint child = pool[fromIndex].Children; child != 0; child = pool[child].Next)
            CloneAnimTree_r(from, to, child, index);
    }

    // ===== XAnimResetAnimMap (0071a820; t6mp 006b90c0) / XAnimResetAnimMap_r (0071a7d0; t6mp 008dfb90) / XAnimResetAnimMapLeaf (0071a760) =====
    // The object's models changed: every leaf instance below the info takes the animToModel string of the new model
    // list and releases its old one.
    public void XAnimResetAnimMap(T6XAnimDObj obj, uint infoIndex)
    {
        T6XAnimInfo info = Pool[infoIndex];
        if (info.AnimToModel != 0)
        {
            ResetAnimMapLeaf(obj, info);
            return;
        }
        for (uint child = info.Children; child != 0; child = Pool[child].Next)
            XAnimResetAnimMap(obj, child);
    }

    void ResetAnimMapLeaf(T6XAnimDObj obj, T6XAnimInfo info)
    {
        uint old = info.AnimToModel;
        info.AnimToModel = XAnimGetAnimMap(Pool, info.Parts!, obj);
        Pool.Strings.Release(old);
    }
}
