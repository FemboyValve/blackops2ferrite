namespace T6.Content;

// The per-frame XAnim update: weights blend toward their goals and unadvancing instances snap to their parent's time
// (XAnimUpdateOldTime), then time advances and notetracks fire (XAnimUpdateTimeAndNotetrack), a sync node advancing one
// shared time for its whole subtree. See T6XAnimTree.cs for the authorities.
internal sealed partial class T6XAnimTree
{
    // XAnimUpdateOldTime's literal 0x358637be and the leaf / sync updates' 0x3f7ffffe.
    const float WeightFloor = 1.0000001e-6f;
    const float AlmostOne = 0.99999988f;

    /// <summary>notifyFlags bit 1: XAnimProcessServerNotify; bit 2: XAnimProcessClientNotify.</summary>
    public const int NotifyServer = 1, NotifyClient = 2;

    // ===== DObjUpdateClientInfo (0071afc0; t6mp 0043a6c0) =====
    public void DObjUpdateClientInfo(T6XAnimDObj obj, float dtime, int notifyFlags)
    {
        CheckObject(obj);
        if (Children == 0)
            return;
        bool advancing = false;
        UpdateOldTime(Children, null, dtime, true, ref advancing);
        if (Children != 0)
            UpdateTimeAndNotetrack(obj, Children, dtime, notifyFlags);
    }

    // ===== The server's two halves: G_RunFrame runs XAnimUpdateOldTime on every entity's tree before the frame's script
    // (g_main_mp.cpp, DObjInitServerTime), G_DObjUpdateServerTime (00601840) runs XAnimUpdateTimeAndNotetrack with
    // notify flag 1 when the entity wants notifies. The caller owns g_currList (T6XAnimInfoPool.ServerNotifyList). =====
    public void DObjInitServerTime(T6XAnimDObj obj, float dtime)
    {
        CheckObject(obj);
        if (Children == 0)
            return;
        bool advancing = false;
        UpdateOldTime(Children, null, dtime, true, ref advancing);
    }

    public void DObjUpdateServerTime(T6XAnimDObj obj, float dtime, bool notify)
    {
        CheckObject(obj);
        if (Children != 0)
            UpdateTimeAndNotetrack(obj, Children, dtime, notify ? NotifyServer : 0);
    }

    // ===== XAnimUpdateOldTime (0071a3b0; t6mp 008ded00) =====
    // `parentState` is the info whose XAnimState is the parent time: the nearest sync root above, read live as the
    // client reads through its pointer, or null for the caller's zeroed state. `parentBlending` is the parent's "still
    // has weight" flag; `advancing` is set when this instance keeps its own time.
    void UpdateOldTime(uint infoIndex, T6XAnimInfo? parentState, float dtime, bool parentBlending, ref bool advancing)
    {
        T6XAnimInfo info = Pool[infoIndex];
        bool blending;
        if (!parentBlending || info.GoalTime <= dtime)
        {
            float goalWeight = info.GoalWeight;
            info.Weight = goalWeight;
            info.GoalTime = 0.0f;
            blending = parentBlending && goalWeight != 0.0f;
        }
        else
        {
            float goalTime = info.GoalTime;
            float goalWeight = info.GoalWeight;
            float weight = ((goalWeight - info.Weight) * dtime) / goalTime + info.Weight;
            info.Weight = weight;
            if (WeightFloor <= weight)
            {
                info.GoalTime = goalTime - dtime;
                blending = parentBlending;
            }
            else
            {
                info.Weight = goalWeight * DeltaMin;
                info.GoalTime = goalTime - dtime;
                blending = goalWeight != 0.0f;
            }
        }
        info.InstantWeightChange = false;

        T6XAnimInfo? ownParent = parentState;
        bool childAdvancing;
        if (info.AnimToModel == 0)
        {
            childAdvancing = false;
            if ((info.Flags & T6XAnimFlags.SyncRoot) != 0)
                ownParent = info;
            T6XAnimInfo? handed = ownParent;
            uint child = info.Children;
            while (child != 0)
            {
                uint next = Pool[child].Next;
                UpdateOldTime(child, handed, dtime, blending, ref childAdvancing);
                child = next;
            }
        }
        else
        {
            childAdvancing = info.Parts!.Frequency != 0.0f;
        }

        if (!blending || !childAdvancing)
        {
            if (info.AnimToModel == 0 && (info.Flags & T6XAnimFlags.SyncRoot) != 0)
            {
                InitTime(infoIndex, 0.0f, -1);
            }
            else
            {
                float parentTime = ownParent?.CurrentAnimTime ?? 0.0f;
                short parentCycle = ownParent?.CycleCount ?? 0;
                if (info.CurrentAnimTime != parentTime || info.CycleCount != parentCycle)
                {
                    info.CurrentAnimTime = parentTime;
                    info.CycleCount = parentCycle;
                    info.NotifyIndex = -1;
                }
            }
        }
        else
        {
            advancing = true;
        }
        info.OldTime = info.CurrentAnimTime;
        info.OldCycleCount = info.CycleCount;
    }

    // ===== XAnimGetAverageRateFrequency (00719530; t6mp 008dcec0) =====
    // The weight-averaged (frequency * rate) of the weighted leaves below a node. Single precision throughout (the
    // client stores each recursive result to a float before it multiplies).
    float GetAverageRateFrequency(uint infoIndex)
    {
        T6XAnimInfo info = Pool[infoIndex];
        if (info.AnimToModel != 0)
            return info.Parts!.Frequency;
        float weightSum = 0.0f;
        float sum = 0.0f;
        for (uint child = info.Children; child != 0; child = Pool[child].Next)
        {
            float weight = Pool[child].Weight;
            if (weight != 0.0f)
            {
                float frequency = GetAverageRateFrequency(child);
                if (frequency != 0.0f)
                {
                    weightSum = weight + weightSum;
                    sum = weight * frequency * Pool[child].Rate + sum;
                }
            }
        }
        if (weightSum != 0.0f)
            return sum / weightSum;
        return 0.0f;
    }

    // ===== XAnimUpdateTimeAndNotetrack (0071a060; t6mp 008dea30) =====
    void UpdateTimeAndNotetrack(T6XAnimDObj obj, uint infoIndex, float dtime, int notifyFlags)
    {
        T6XAnimInfo info = Pool[infoIndex];
        if (info.Weight == 0.0f)
        {
            CheckFreeInfo(infoIndex, 0);
            return;
        }
        if (info.GoalWeight == 0.0f)
            notifyFlags = 0;
        if (info.AnimToModel != 0)
        {
            UpdateTimeAndNotetrackLeaf(obj, info.Parts!, infoIndex, dtime, notifyFlags);
            return;
        }
        if ((info.Flags & 3) == 0)
        {
            float childTime = info.Rate * dtime;
            if (childTime == 0.0f)
            {
                CheckFreeInfo(infoIndex, 1);
                return;
            }
            uint child = info.Children;
            while (child != 0)
            {
                uint next = Pool[child].Next;
                UpdateTimeAndNotetrack(obj, child, childTime, notifyFlags);
                child = next;
            }
            return;
        }
        // t6mp 008deaaf: call 008dcec0; fmul [info.rate]; fmul [dtime]; fst dword: the x87 product of three floats,
        // each step rounded to 53 bits, then stored as a float.
        float syncTime = (float)((double)GetAverageRateFrequency(infoIndex) * (double)info.Rate * (double)dtime);
        if (syncTime == 0.0f)
        {
            CheckFreeInfo(infoIndex, 1);
            return;
        }
        UpdateTimeAndNotetrackSyncSubTree(obj, infoIndex, syncTime, notifyFlags);
    }

    // ===== XAnimUpdateTimeAndNotetrackLeaf (00719e40; t6mp 008de810) =====
    void UpdateTimeAndNotetrackLeaf(T6XAnimDObj obj, T6XAnimParts parts, uint infoIndex, float dtime, int notifyFlags)
    {
        T6XAnimInfo info = Pool[infoIndex];
        float step = info.Rate * parts.Frequency * dtime;
        if (step == 0.0f)
            return;
        float oldTime = info.OldTime;
        short cycle = info.CycleCount;
        float time = oldTime + step;
        short newCycle = cycle;
        if (1.0f <= time)
        {
            if (!parts.Loop)
            {
                time = AlmostOne;
                if (0.0f <= oldTime - AlmostOne)
                    time = 1.0f;
            }
            else
            {
                do
                {
                    time = time - (1.0f - parts.LoopEntryTime);
                    ++newCycle;
                }
                while (1.0f <= time);
            }
        }
        if (info.CurrentAnimTime - time <= (float)(newCycle - cycle))
        {
            if ((notifyFlags & NotifyServer) != 0)
                XAnimProcessServerNotify(obj, info, time);
            info.CurrentAnimTime = time;
            info.CycleCount = newCycle;
            info.NotifyIndex = -1;
            if ((notifyFlags & NotifyClient) != 0)
                XAnimProcessClientNotify(info, step);
        }
    }

    // ===== XAnimUpdateTimeAndNotetrackSyncSubTree (00719f40; t6mp 008de910) =====
    // The sync root's own time advances by dtime (looping wraps by 1, non-looping stops at 1), then every instance
    // below takes the root's old and new time (XAnimUpdateInfoSync).
    void UpdateTimeAndNotetrackSyncSubTree(T6XAnimDObj obj, uint infoIndex, float dtime, int notifyFlags)
    {
        T6XAnimInfo info = Pool[infoIndex];
        float oldTime = info.OldTime;
        short cycle = info.OldCycleCount;
        float time = oldTime + dtime;
        if (1.0f <= time)
        {
            if ((info.Flags & T6XAnimFlags.SyncNonLoop) == 0)
            {
                do
                {
                    time = time - 1.0f;
                    ++cycle;
                }
                while (1.0f <= time);
            }
            else
            {
                time = AlmostOne;
                if (0.0f <= oldTime - AlmostOne)
                    time = 1.0f;
            }
        }
        if (info.CurrentAnimTime - time <= (float)(cycle - info.CycleCount))
        {
            if ((notifyFlags & NotifyServer) != 0)
                XAnimProcessServerNotify(obj, info, time);
            info.CurrentAnimTime = time;
            info.CycleCount = cycle;
            info.NotifyIndex = -1;
            if ((notifyFlags & NotifyClient) != 0)
                XAnimProcessClientNotify(info, dtime);
            uint child = info.Children;
            while (child != 0)
            {
                uint next = Pool[child].Next;
                UpdateInfoSync(obj, child, notifyFlags, info, dtime);
                child = next;
            }
        }
    }

    // ===== XAnimUpdateInfoSync (00719d20; t6mp 008de6f0) =====
    void UpdateInfoSync(T6XAnimDObj obj, uint infoIndex, int notifyFlags, T6XAnimInfo syncState, float dtime)
    {
        T6XAnimInfo info = Pool[infoIndex];
        if (info.Weight == 0.0f)
        {
            CheckFreeInfo(infoIndex, 0);
            return;
        }
        if (info.GoalWeight == 0.0f)
            notifyFlags = 0;
        if (info.OldTime != syncState.OldTime || info.OldCycleCount != syncState.OldCycleCount)
        {
            info.CurrentAnimTime = syncState.OldTime;
            info.CycleCount = syncState.OldCycleCount;
            info.OldTime = syncState.OldTime;
            info.OldCycleCount = syncState.OldCycleCount;
            info.NotifyIndex = -1;
        }
        if ((notifyFlags & NotifyServer) != 0)
            XAnimProcessServerNotify(obj, info, syncState.CurrentAnimTime);
        info.CurrentAnimTime = syncState.CurrentAnimTime;
        info.CycleCount = syncState.CycleCount;
        info.NotifyIndex = -1;
        if ((notifyFlags & NotifyClient) != 0)
            XAnimProcessClientNotify(info, dtime);
        uint child = info.Children;
        while (child != 0)
        {
            uint next = Pool[child].Next;
            UpdateInfoSync(obj, child, notifyFlags, syncState, dtime);
            child = next;
        }
    }
}
