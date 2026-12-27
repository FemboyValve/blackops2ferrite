namespace T6.Content;

// The XAnim setters: goal weights (plain, complete, knob, knob-all), the clears, restart / clone, time and rate, and
// the read accessors. See T6XAnimTree.cs for the authorities; the public entries take the DObj as the client's do
// (the tree is obj.Tree), the rest the tree alone.
internal sealed partial class T6XAnimTree
{
    void Record(int cmdIndex, uint infoIndex, float blendTime)
    {
        // (*(block + 0x84))(cmdIndex, infoIndex, *(block + 0x10) - (int)(blendTime * -1000.0f))
        if (Pool.CommandRecorder is { } recorder)
            recorder.GoalWeightChanged(cmdIndex, (int)infoIndex, recorder.Time - (int)(blendTime * -1000.0f));
    }

    void InitNewInfo(uint infoIndex)
    {
        T6XAnimInfo info = Pool[infoIndex];
        info.ClearState();
        ClearNotify(info);
    }

    // ===== XAnimGetDescendantWithGreatestWeight (0071c800; t6mp 008de0d0) =====
    // The leaf animation reached by following, at each level, the child with the greatest goal weight above 0 that
    // itself has such a descendant; 0 without one.
    internal uint GetDescendantWithGreatestWeight(uint infoIndex)
    {
        T6XAnimInfo info = Pool[infoIndex];
        if (info.AnimToModel != 0)
            return info.AnimIndex;
        uint result = 0;
        float greatest = 0.0f;
        for (uint child = info.Children; child != 0; child = Pool[child].Next)
        {
            float goalWeight = Pool[child].GoalWeight;
            if (greatest < goalWeight)
            {
                uint descendant = GetDescendantWithGreatestWeight(child);
                if (descendant != 0)
                {
                    result = descendant;
                    greatest = goalWeight;
                }
            }
        }
        return result;
    }

    // ===== XAnimSetGoalWeightNode (0071c880; t6mp 008de150) =====
    // Returns 2 when a notify was asked of a sync node that has no weighted leaf below it, else 0.
    internal int SetGoalWeightNode(uint infoIndex, float goalWeight, float goalTime, float rate, uint notifyName, uint notifyType, int cmdIndex)
    {
        T6XAnimInfo info = Pool[infoIndex];
        XAnimClearServerNotify(info);
        if (info.AnimIndex == 0)
        {
            goalWeight = 1.0f;
            goalTime = 0.0f;
            rate = 1.0f;
        }
        if (goalTime == 0.0f)
        {
            info.Weight = goalWeight;
            info.GoalTime = 0.0f;
            info.InstantWeightChange = true;
        }
        else
        {
            if (info.Weight == 0.0f)
                info.Weight = goalWeight * DeltaMin;
            float weight = info.Weight;
            float delta = weight - goalWeight;
            if (delta == 0.0f || 0.0f < (info.GoalWeight - goalWeight) * delta)
            {
                info.GoalTime = goalTime;
            }
            else
            {
                float current = info.GoalTime;
                if (goalTime - current < 0.0f)
                    current = goalTime;
                info.GoalTime = current;
            }
            if (goalWeight != 0.0f)
            {
                float fraction = goalWeight < weight ? delta / weight : (goalWeight - weight) / goalWeight;
                goalTime = fraction * goalTime;
                float current = info.GoalTime;
                if (current - goalTime < 0.0f)
                    current = goalTime;
                info.GoalTime = current;
            }
        }
        Record(cmdIndex, infoIndex, goalTime);
        info.GoalWeight = goalWeight;
        info.Rate = rate;
        info.NotifyName = notifyName;
        if (notifyName != 0)
            Pool.Strings.AddRef(notifyName);
        info.NotifyType = (ushort)notifyType;
        if (notifyName == 0 || info.AnimToModel != 0 || (info.Flags & 3) == 0)
        {
            info.NotifyChild = 0;
        }
        else
        {
            uint child = GetDescendantWithGreatestWeight(infoIndex);
            info.NotifyChild = (ushort)child;
            if ((ushort)child == 0)
                return 2;
        }
        return 0;
    }

    // ===== XAnimSetCompleteGoalWeightNode (0071c1a0; t6mp 008df880) =====
    // The node, then every ancestor whose goal weight is exactly 1 or 0 is driven to weight 1, rate 1 over the same
    // time (an ancestor blending toward another weight is left alone).
    internal int SetCompleteGoalWeightNode(uint infoIndex, float goalWeight, float goalTime, float rate, uint notifyName, uint notifyType, int cmdIndex)
    {
        int result = SetGoalWeightNode(infoIndex, goalWeight, goalTime, rate, notifyName, notifyType, cmdIndex);
        for (uint index = Pool[infoIndex].Parent; index != 0; index = Pool[index].Parent)
        {
            T6XAnimInfo info = Pool[index];
            if (info.GoalWeight == 1.0f || info.GoalWeight == 0.0f)
            {
                XAnimClearServerNotify(info);
                float time = goalTime;
                if (info.AnimIndex == 0)
                    time = 0.0f;
                if (time == 0.0f)
                {
                    info.Weight = 1.0f;
                    info.GoalTime = 0.0f;
                    info.InstantWeightChange = true;
                }
                else
                {
                    if (info.Weight == 0.0f)
                        info.Weight = DeltaMin;
                    float weight = info.Weight;
                    float delta = weight - 1.0f;
                    if (delta == 0.0f || 0.0f < (info.GoalWeight - 1.0f) * delta)
                    {
                        info.GoalTime = time;
                    }
                    else
                    {
                        float current = info.GoalTime;
                        if (time - current < 0.0f)
                            current = time;
                        info.GoalTime = current;
                    }
                    float fraction = 1.0f < weight ? delta / weight : 1.0f - weight;
                    time = fraction * time;
                    float held = info.GoalTime;
                    if (held - time < 0.0f)
                        held = time;
                    info.GoalTime = held;
                }
                Record(cmdIndex, index, time);
                info.GoalWeight = 1.0f;
                info.Rate = 1.0f;
                info.NotifyName = 0;
                info.NotifyType = 0;
                info.NotifyChild = 0;
            }
        }
        return result;
    }

    // ===== XAnimClearGoalWeightInternal (0071bcb0; t6mp 008dddc0) =====
    internal void ClearGoalWeightInternal(uint infoIndex, float blendTime, bool forceBlendTime, int cmdIndex)
    {
        T6XAnimInfo info = Pool[infoIndex];
        if (info.GoalWeight == 0.0f && !forceBlendTime)
        {
            float current = info.GoalTime;
            if (blendTime - current < 0.0f)
                current = blendTime;
            info.GoalTime = current;
        }
        else
        {
            info.GoalTime = blendTime;
        }
        info.GoalWeight = 0.0f;
        Record(cmdIndex, infoIndex, blendTime);
        if (blendTime == 0.0f)
        {
            info.OldTime = 0.0f;
            info.CurrentAnimTime = 0.0f;
            info.CycleCount = 0;
            info.OldCycleCount = 0;
            info.Weight = 0.0f;
            info.InstantWeightChange = true;
        }
        XAnimClearServerNotify(info);
    }

    // ===== XAnimClearGoalWeight (0071bd70; t6mp 0040aed0): the animation's first info only, never forced =====
    public void XAnimClearGoalWeight(uint animIndex, float blendTime)
    {
        uint infoIndex = XAnimGetInfoIndex(animIndex);
        if (infoIndex != 0)
            ClearGoalWeightInternal(infoIndex, blendTime, false, -1);
    }

    // ===== XAnimClearTreeGoalWeightsInternal (0071be40; t6mp 008dded0) =====
    // The info, then its children of the same knob group (flags 0x40 of the child, or of its parent for a leaf, against
    // the info's own). The first child of each run of equal animIndex is forced; a clone behind it is not.
    internal void ClearTreeGoalWeightsInternal(uint infoIndex, float blendTime, bool forceBlendTime, int cmdIndex)
    {
        ClearGoalWeightInternal(infoIndex, blendTime, forceBlendTime, cmdIndex);
        T6XAnimInfo info = Pool[infoIndex];
        ushort flags = info.AnimToModel == 0 ? info.Flags : Pool[info.Parent].Flags;
        ushort previousAnim = 0;
        uint child = info.Children;
        while (child != 0)
        {
            uint owner = child;
            if (Pool[child].AnimToModel != 0)
                owner = Pool[child].Parent;
            if ((Pool[owner].Flags & T6XAnimFlags.Separate) == (flags & T6XAnimFlags.Separate))
            {
                bool force = forceBlendTime && previousAnim != Pool[child].AnimIndex;
                ClearTreeGoalWeightsInternal(child, blendTime, force, cmdIndex);
            }
            previousAnim = Pool[child].AnimIndex;
            child = Pool[child].Next;
        }
    }

    // ===== XAnimClearTreeGoalWeights (0071bf30; t6mp 00606370) =====
    public void XAnimClearTreeGoalWeights(uint animIndex, float blendTime, int cmdIndex = -1)
    {
        uint infoIndex = XAnimGetInfoIndex(animIndex);
        if (infoIndex != 0)
            ClearTreeGoalWeightsInternal(infoIndex, blendTime, true, cmdIndex);
    }

    // ===== XAnimClearTreeGoalWeightsStrict (0071bf70; t6mp 0043f840): every child entry of the animation, not the animation itself =====
    public void XAnimClearTreeGoalWeightsStrict(uint animIndex, float blendTime)
    {
        ref T6XAnimEntry entry = ref Anims.Entries[animIndex];
        uint count = entry.NumAnims;
        for (uint i = 0; i < count; ++i)
        {
            uint infoIndex = XAnimGetInfoIndex(Anims.Entries[animIndex].Children + i);
            if (infoIndex != 0)
                ClearTreeGoalWeightsInternal(infoIndex, blendTime, true, -1);
        }
    }

    // ===== XAnimClearGoalWeightKnobInternal (0071bfd0; t6mp 008ddfc0) =====
    // The siblings of the info that are in its knob group are cleared over the goal time scaled by the greatest weight
    // change among the siblings (the info's own counts as |goalWeight - weight|).
    internal void ClearGoalWeightKnobInternal(uint infoIndex, float goalWeight, float goalTime, int cmdIndex)
    {
        T6XAnimInfo info = Pool[infoIndex];
        uint parent = info.Parent;
        uint first = parent == 0 ? Children : Pool[parent].Children;
        float greatest = 0.0f;
        for (uint sibling = first; sibling != 0; sibling = Pool[sibling].Next)
        {
            float weight = Pool[sibling].Weight;
            if (sibling == infoIndex)
                weight = MathF.Abs(goalWeight - weight);
            if (greatest - weight < 0.0f)
                greatest = weight;
        }
        float blendTime = greatest * goalTime;
        ushort flags = info.AnimToModel == 0 ? info.Flags : Pool[parent].Flags;
        for (uint sibling = first; sibling != 0; sibling = Pool[sibling].Next)
        {
            if (sibling == infoIndex)
                continue;
            T6XAnimInfo other = Pool[sibling];
            T6XAnimInfo owner = other.AnimToModel != 0 ? Pool[other.Parent] : other;
            if ((owner.Flags & T6XAnimFlags.Separate) != (flags & T6XAnimFlags.Separate))
                continue;
            if (other.GoalWeight == 0.0f)
            {
                float current = other.GoalTime;
                if (blendTime - current < 0.0f)
                    current = blendTime;
                other.GoalTime = current;
            }
            else
            {
                other.GoalTime = blendTime;
            }
            other.GoalWeight = 0.0f;
            Record(cmdIndex, sibling, blendTime);
            if (blendTime == 0.0f)
            {
                other.OldTime = 0.0f;
                other.CurrentAnimTime = 0.0f;
                other.CycleCount = 0;
                other.OldCycleCount = 0;
                other.Weight = 0.0f;
                other.InstantWeightChange = true;
            }
            XAnimClearServerNotify(other);
        }
    }

    // ===== XAnimResetTime (0071a1a0; t6mp 008dd840) =====
    void ResetTime(uint infoIndex)
    {
        T6XAnimInfo info = Pool[infoIndex];
        info.CycleCount = 0;
        info.OldCycleCount = 0;
        info.CurrentAnimTime = 0.0f;
        info.OldTime = 0.0f;
        info.NotifyIndex = -1;
        for (uint child = info.Children; child != 0; child = Pool[child].Next)
            ResetTime(child);
    }

    // ===== XAnimCloneInitTime (0071a200; t6mp 008deb50) =====
    // A second instance of the info (and of its whole subtree) in front of it, at time 0 and weight 0. Each leaf's
    // animToModel reference is taken before its node is allocated.
    uint CloneInitTime(uint infoIndex, uint parentIndex, int cmdIndex)
    {
        T6XAnimInfo info = Pool[infoIndex];
        uint animToModel = info.AnimToModel;
        if (animToModel != 0)
        {
            Pool.Strings.AddRef(animToModel);
            Pool.TakeStringReference();
        }
        uint cloneIndex = AllocInfoWithParent(animToModel, info.AnimIndex, parentIndex, false);
        T6XAnimInfo clone = Pool[cloneIndex];
        CloneAnimInfo(info, clone);
        clone.CurrentAnimTime = 0.0f;
        clone.OldTime = 0.0f;
        clone.CycleCount = 0;
        clone.OldCycleCount = 0;
        clone.NotifyIndex = -1;
        clone.Weight = 0.0f;
        clone.InstantWeightChange = true;
        for (uint child = info.Children; child != 0; child = Pool[child].Next)
            CloneInitTime(child, cloneIndex, cmdIndex);
        return cloneIndex;
    }

    // ===== XAnimInitTime (0071a2c0; t6mp 008dec10) =====
    // An instance that is mid-play restarts: with a blend time and a weight it is cloned (the clone starts at 0 and the
    // old instance fades out over goalTime), otherwise it is rewound in place with its subtree.
    internal uint InitTime(uint infoIndex, float goalTime, int cmdIndex)
    {
        T6XAnimInfo info = Pool[infoIndex];
        if ((info.CurrentAnimTime != 0.0f || info.CycleCount != 0) && info.CycleCount == info.OldCycleCount)
        {
            if (goalTime != 0.0f && info.Weight != 0.0f)
            {
                uint clone = CloneInitTime(infoIndex, info.Parent, cmdIndex);
                ClearTreeGoalWeightsInternal(infoIndex, goalTime, true, cmdIndex);
                return clone;
            }
            info.CycleCount = 0;
            info.OldCycleCount = 0;
            info.CurrentAnimTime = 0.0f;
            info.OldTime = 0.0f;
            info.NotifyIndex = -1;
            for (uint child = info.Children; child != 0; child = Pool[child].Next)
                ResetTime(child);
        }
        return infoIndex;
    }

    // ===== XAnimRestart (0071cc30; t6mp 008dfad0) =====
    // The nearest sync root at or above the info restarts as a whole (the info is then looked up again, a clone may
    // have taken its place); without one a leaf restarts itself and a blend node is left as it is.
    internal uint Restart(uint infoIndex, float goalTime, int cmdIndex)
    {
        for (uint index = infoIndex; index != 0; index = Pool[index].Parent)
        {
            ref T6XAnimEntry entry = ref Anims.Entries[Pool[index].AnimIndex];
            if (entry.NumAnims != 0 && (entry.Flags & T6XAnimFlags.SyncRoot) != 0)
            {
                InitTime(index, goalTime, cmdIndex);
                return Children != 0 ? GetInfoIndex_r(Pool[infoIndex].AnimIndex, Children) : 0;
            }
        }
        if (Pool[infoIndex].AnimToModel == 0)
            return infoIndex;
        return InitTime(infoIndex, goalTime, cmdIndex);
    }

    void CheckObject(T6XAnimDObj obj)
    {
        if (!ReferenceEquals(obj.Tree, this))
            throw new ArgumentException("the DObj's tree is another tree", nameof(obj));
    }

    // The lookup-or-allocate prologue the six goal-weight setters share. `allocateAtZero` is false only for
    // XAnimSetGoalWeight, which returns before allocating when the goal weight is 0.
    bool FindOrAlloc(T6XAnimDObj obj, uint animIndex, float goalWeight, float goalTime, bool restart, int cmdIndex, bool allocateAtZero, out uint infoIndex)
    {
        CheckObject(obj);
        infoIndex = XAnimGetInfoIndex(animIndex);
        if (infoIndex != 0)
        {
            if (restart)
                infoIndex = Restart(infoIndex, goalTime, cmdIndex);
            return true;
        }
        if (!allocateAtZero && goalWeight == 0.0f)
            return false;
        infoIndex = AllocInfoIndex(obj, animIndex, false);
        InitNewInfo(infoIndex);
        return true;
    }

    // ===== XAnimSetGoalWeight (0071ccf0; t6mp 005e27c0) =====
    public int XAnimSetGoalWeight(T6XAnimDObj obj, uint animIndex, float goalWeight, float goalTime, float rate,
        uint notifyName = 0, uint notifyType = 0, bool restart = false, int cmdIndex = -1)
    {
        if (goalWeight < DeltaMin)
            goalWeight = 0.0f;
        if (!FindOrAlloc(obj, animIndex, goalWeight, goalTime, restart, cmdIndex, false, out uint infoIndex))
            return 0;
        return SetGoalWeightNode(infoIndex, goalWeight, goalTime, rate, notifyName, notifyType, cmdIndex);
    }

    // ===== XAnimSetCompleteGoalWeight (0071cf00; t6mp 0047a150) =====
    public int XAnimSetCompleteGoalWeight(T6XAnimDObj obj, uint animIndex, float goalWeight, float goalTime, float rate,
        uint notifyName = 0, uint notifyType = 0, bool restart = false, int cmdIndex = -1)
    {
        if (goalWeight < DeltaMin)
            goalWeight = 0.0f;
        FindOrAlloc(obj, animIndex, goalWeight, goalTime, restart, cmdIndex, true, out uint infoIndex);
        return SetCompleteGoalWeightNode(infoIndex, goalWeight, goalTime, rate, notifyName, notifyType, cmdIndex);
    }

    // ===== XAnimSetGoalWeightKnob (0071c6e0; t6mp 006a97d0) =====
    // The client's knob setters carry a cmdIndex the dedicated server's lack (it passes -1 throughout).
    public int XAnimSetGoalWeightKnob(T6XAnimDObj obj, uint animIndex, float goalWeight, float goalTime, float rate,
        uint notifyName = 0, uint notifyType = 0, bool restart = false, int cmdIndex = -1)
    {
        if (goalWeight < DeltaMin)
            goalWeight = 0.0f;
        FindOrAlloc(obj, animIndex, goalWeight, goalTime, restart, cmdIndex, true, out uint infoIndex);
        ClearGoalWeightKnobInternal(infoIndex, goalWeight, goalTime, cmdIndex);
        return SetGoalWeightNode(infoIndex, goalWeight, goalTime, rate, notifyName, notifyType, cmdIndex);
    }

    // ===== XAnimSetCompleteGoalWeightKnob (0071c380; t6mp 00458c10) =====
    public int XAnimSetCompleteGoalWeightKnob(T6XAnimDObj obj, uint animIndex, float goalWeight, float goalTime, float rate,
        uint notifyName = 0, uint notifyType = 0, bool restart = false, int cmdIndex = -1)
    {
        if (goalWeight < DeltaMin)
            goalWeight = 0.0f;
        FindOrAlloc(obj, animIndex, goalWeight, goalTime, restart, cmdIndex, true, out uint infoIndex);
        ClearGoalWeightKnobInternal(infoIndex, goalWeight, goalTime, cmdIndex);
        return SetCompleteGoalWeightNode(infoIndex, goalWeight, goalTime, rate, notifyName, notifyType, cmdIndex);
    }

    // ===== XAnimSetGoalWeightKnobAll (0071c490; t6mp 00605520) =====
    // The knob on the animation, then on every ancestor below rootIndex at weight 1, rate 1. Reaching the tree's root
    // without meeting rootIndex returns 1. The client's version takes the notify name the knob call receives (the
    // dedicated server's passes 0 there) and a cmdIndex.
    public int XAnimSetGoalWeightKnobAll(T6XAnimDObj obj, uint animIndex, uint rootIndex, float goalWeight, float goalTime, float rate,
        uint notifyName = 0, uint notifyType = 0, bool restart = false, int cmdIndex = -1)
    {
        int result = XAnimSetGoalWeightKnob(obj, animIndex, goalWeight, goalTime, rate, notifyName, notifyType, restart, cmdIndex);
        uint index = Pool[XAnimGetInfoIndex(animIndex)].Parent;
        while (true)
        {
            if (index == 0)
                return 1;
            if (Pool[index].AnimIndex == rootIndex)
                break;
            if (restart)
                index = Restart(index, goalTime, cmdIndex);
            ClearGoalWeightKnobInternal(index, 1.0f, goalTime, cmdIndex);
            SetGoalWeightNode(index, 1.0f, goalTime, 1.0f, 0, 0, cmdIndex);
            index = Pool[index].Parent;
        }
        return result;
    }

    // ===== XAnimSetCompleteGoalWeightKnobAll (0071c5b0; t6mp 00703aa0) =====
    // The first call is the plain knob setter, as in the client; the ancestors take the complete node setter.
    public int XAnimSetCompleteGoalWeightKnobAll(T6XAnimDObj obj, uint animIndex, uint rootIndex, float goalWeight, float goalTime, float rate,
        uint notifyName = 0, uint notifyType = 0, bool restart = false, int cmdIndex = -1)
    {
        int result = XAnimSetGoalWeightKnob(obj, animIndex, goalWeight, goalTime, rate, notifyName, notifyType, restart, cmdIndex);
        uint index = Pool[XAnimGetInfoIndex(animIndex)].Parent;
        while (true)
        {
            if (index == 0)
                return 1;
            if (Pool[index].AnimIndex == rootIndex)
                break;
            if (restart)
                index = Restart(index, goalTime, cmdIndex);
            ClearGoalWeightKnobInternal(index, 1.0f, goalTime, cmdIndex);
            SetCompleteGoalWeightNode(index, 1.0f, goalTime, 1.0f, 0, 0, cmdIndex);
            index = Pool[index].Parent;
        }
        return result;
    }

    // ===== XAnimSetTime (0071cb80; t6mp 00464bc0) =====
    // During demo playback the time is clamped into [0, 1] (a NaN stays). The client's takes a cmdIndex for the recorder.
    public void XAnimSetTime(uint animIndex, float time, int cmdIndex = -1)
    {
        uint infoIndex = XAnimGetInfoIndex(animIndex);
        if (infoIndex == 0)
            return;
        if (Pool.DemoPlaying?.Invoke() == true)
        {
            float clamped = 1.0f;
            if (!(time - 1.0f >= 0.0f))
                clamped = time;
            float negated = -time;
            time = clamped;
            if (0.0f <= negated)
                time = 0.0f;
        }
        Pool.CommandRecorder?.TimeChanged(cmdIndex, (int)infoIndex);
        T6XAnimInfo info = Pool[infoIndex];
        info.CurrentAnimTime = time;
        info.OldTime = time;
        info.CycleCount = 0;
        info.OldCycleCount = 0;
        info.NotifyIndex = -1;
    }

    // ===== XAnimSetAnimRate (0071ce00; t6mp 0042f0b0) =====
    public void XAnimSetAnimRate(uint animIndex, float rate)
    {
        uint infoIndex = XAnimGetInfoIndex(animIndex);
        if (infoIndex != 0)
            Pool[infoIndex].Rate = rate;
    }

    // ===== XAnimGetTime (0071ae80; t6mp 006be0e0) =====
    public float XAnimGetTime(uint animIndex)
    {
        uint infoIndex = XAnimGetInfoIndex(animIndex);
        return infoIndex != 0 ? Pool[infoIndex].CurrentAnimTime : 0.0f;
    }

    // ===== XAnimGetWeight (0071aeb0; t6mp 004535c0) =====
    public float XAnimGetWeight(uint animIndex)
    {
        uint infoIndex = XAnimGetInfoIndex(animIndex);
        return infoIndex != 0 ? Pool[infoIndex].Weight : 0.0f;
    }

    // ===== XAnimHasFinished (0071aee0; t6mp 00480d50) =====
    public bool XAnimHasFinished(uint animIndex)
    {
        uint infoIndex = XAnimGetInfoIndex(animIndex);
        if (infoIndex == 0)
            return true;
        T6XAnimInfo info = Pool[infoIndex];
        float time = info.CurrentAnimTime;
        if (info.OldTime <= time && time != 1.0f && info.CycleCount <= info.OldCycleCount)
            return false;
        return true;
    }
}
