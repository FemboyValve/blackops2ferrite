namespace T6.Content;

// Notetrack delivery. The client half queues ClientNotifyData records on g_clientList, sorted by the fraction of the
// frame at which the notetrack was crossed (XAnimProcessClientNotify); the server half names the entity and either
// queues on g_currList or notifies the script at once (XAnimProcessServerNotify, NotifyServerNotetrack). The tree
// reaches neither the VM nor the cgame: the owner installs the lists on the pool and drains them.

/// <summary>XAnimClientNotify (0x14): the notetrack, the instance's notify type or notify name, and the frame fraction.</summary>
internal readonly record struct T6XAnimClientNotify(uint NotetrackName, uint NotifyType, uint NotifyName, float TimeFrac);

/// <summary>
/// XAnimClientNotifyList: at most 0x40 records, kept in ascending timeFrac order (a new record goes behind the equal
/// ones). A record with a notify name owns one reference on it until the list is cleared.
/// </summary>
internal sealed class T6XAnimClientNotifyList(IT6XAnimStrings strings)
{
    public const int Capacity = 0x40;
    readonly List<T6XAnimClientNotify> notifies = new(Capacity);

    public IReadOnlyList<T6XAnimClientNotify> Notifies => notifies;

    // ===== XAnimClientNotifyList::AddNotify (00721890) =====
    public void AddNotify(T6XAnimClientNotify notify)
    {
        if (notifies.Count >= Capacity)
            return;
        int at = notifies.Count;
        while (at > 0 && !(notifies[at - 1].TimeFrac <= notify.TimeFrac))
            --at;
        notifies.Insert(at, notify);
        if (notify.NotifyName != 0)
            strings.AddRef(notify.NotifyName);
    }

    // ===== XAnimClientNotifyList::~XAnimClientNotifyList (00721810) =====
    public void Clear()
    {
        foreach (T6XAnimClientNotify notify in notifies)
            if (notify.NotifyName != 0)
                strings.Release(notify.NotifyName);
        notifies.Clear();
    }
}

/// <summary>XAnimServerNotify (0xc): the entity number, the two script strings (each owning a reference) and the percent time.</summary>
internal readonly record struct T6XAnimServerNotify(int EntNum, uint NotifyName, uint NotetrackName, float PercentTime);

/// <summary>XAnimServerNotifyList: G_DObjUpdateServerTime's 0x40-element list (g_currList while the update runs).</summary>
internal sealed class T6XAnimServerNotifyList(IT6XAnimStrings strings, int capacity = 0x40)
{
    readonly List<T6XAnimServerNotify> notifies = new(capacity);

    public int Capacity { get; } = capacity;
    public IReadOnlyList<T6XAnimServerNotify> Notifies => notifies;

    internal void Add(T6XAnimServerNotify notify)
    {
        // A full list drops the notetrack, as the client does.
        if (notifies.Count >= Capacity)
            return;
        // Scr_SetString on both members: a reference each.
        if (notify.NotetrackName != 0)
            strings.AddRef(notify.NotetrackName);
        if (notify.NotifyName != 0)
            strings.AddRef(notify.NotifyName);
        notifies.Add(notify);
    }

    // ===== DObjClearServerNotifies (0071b040), the list half: both strings of every element are released =====
    public void Clear()
    {
        foreach (T6XAnimServerNotify notify in notifies)
        {
            if (notify.NotetrackName != 0)
                strings.Release(notify.NotetrackName);
            if (notify.NotifyName != 0)
                strings.Release(notify.NotifyName);
        }
        notifies.Clear();
    }
}

internal sealed partial class T6XAnimTree
{
    static T6XAnimError NoNotetrack(T6XAnimParts parts) =>
        new($"XAnim notify: '{parts.Name}' has no notetrack behind the time the client scans from (every XAnimParts ends with one at time 1)");

    // ===== XAnimGetNextNotifyIndex (00719620; t6mp 008dcfb0) =====
    // The notetrack with the least time above `time` (below the literal 2.0); time 0 is index 0. Without one the client
    // returns the low 16 bits of a pointer difference from null, which no caller can use: a loud error here.
    static int GetNextNotifyIndex(T6XAnimParts parts, float time)
    {
        if (time == 0.0f)
            return 0;
        int found = -1;
        float least = 2.0f;
        for (int i = 0; i < parts.Notify.Length; ++i)
        {
            float notifyTime = parts.Notify[i].Time;
            if (time < notifyTime && notifyTime < least)
            {
                found = i;
                least = notifyTime;
            }
        }
        if (found < 0)
            throw NoNotetrack(parts);
        return found;
    }

    // ===== XAnimGetNotifyFracLeaf (007196f0; t6mp 008dd080) =====
    // The fraction of the frame's time step at which the instance crossed `time`; 1 when it did not this frame.
    static float GetNotifyFracLeaf(T6XAnimInfo state, T6XAnimInfo nextState, float time, float dtime)
    {
        if (nextState.OldTime == 1.0f)
            return 1.0f;
        if (nextState.OldTime > nextState.CurrentAnimTime)
        {
            if (nextState.CurrentAnimTime > time)
            {
                int cycles = nextState.OldCycleCount - state.OldCycleCount + 1;
                return ((float)cycles + (time - state.OldTime)) / dtime;
            }
        }
        else if (!(nextState.CurrentAnimTime > time) && nextState.CurrentAnimTime != 1.0f)
        {
            return 1.0f;
        }
        if (!(time >= nextState.OldTime))
            return 1.0f;
        int delta = nextState.OldCycleCount - state.OldCycleCount;
        return ((float)delta + (time - state.OldTime)) / dtime;
    }

    // ===== XAnimAddClientNotify (00719760) / XAnimAddClientNotifyNamed (007197d0) =====
    // An instance without a notify name reports its notify type, one with a name reports the name. The client also
    // requires the calling thread to be the main thread; the port's update runs there.
    void AddClientNotify(T6XAnimInfo info, uint notetrackName, float timeFrac)
    {
        if (Pool.ClientNotifyList is not { } list)
            return;
        list.AddNotify(info.NotifyName == 0
            ? new T6XAnimClientNotify(notetrackName, info.NotifyType, 0, timeFrac)
            : new T6XAnimClientNotify(notetrackName, 0, info.NotifyName, timeFrac));
    }

    static T6XAnimNotifyInfo NotifyAt(T6XAnimParts parts, int index)
    {
        // The client walks parts->notify without a bound in three loops; every asset stops them with its last
        // notetrack at time 1. Running off the array is a broken asset, not a state to continue from.
        if ((uint)index >= (uint)parts.Notify.Length)
            throw NoNotetrack(parts);
        return parts.Notify[index];
    }

    // ===== XAnimProcessClientNotify (00719840; t6mp 008dd0f0) =====
    // Called after currentAnimTime moved from oldTime: queues every notetrack the instance crossed, in the order the
    // client scans them. A blend node reports only "end".
    void XAnimProcessClientNotify(T6XAnimInfo info, float dtime)
    {
        float oldTime = info.OldTime;
        uint end = Pool.Strings.EndNotetrackName;
        if (oldTime == 1.0f)
        {
            AddClientNotify(info, end, 1.0f);
            return;
        }
        if (info.AnimToModel == 0)
        {
            if (info.CurrentAnimTime < oldTime || info.CurrentAnimTime == 1.0f)
                AddClientNotify(info, end, GetNotifyFracLeaf(info, info, 1.0f, dtime));
            return;
        }
        T6XAnimParts parts = info.Parts!;
        int count = parts.Notify.Length;
        int index = GetNextNotifyIndex(parts, oldTime);
        float current = info.CurrentAnimTime;
        if (oldTime <= current)
        {
            if (current == 1.0f)
            {
                if (oldTime < NotifyAt(parts, index).Time)
                {
                    do
                    {
                        T6XAnimNotifyInfo notify = NotifyAt(parts, index);
                        AddClientNotify(info, notify.Name, GetNotifyFracLeaf(info, info, notify.Time, dtime));
                        ++index;
                    }
                    while ((ushort)index < (ushort)count);
                }
            }
            else
            {
                while (NotifyAt(parts, index).Time <= oldTime && oldTime != 0.0f)
                    ++index;
                if (NotifyAt(parts, index).Time <= current)
                {
                    do
                    {
                        T6XAnimNotifyInfo notify = NotifyAt(parts, index);
                        AddClientNotify(info, notify.Name, GetNotifyFracLeaf(info, info, notify.Time, dtime));
                        ++index;
                    }
                    while ((ushort)index < (ushort)count && NotifyAt(parts, index).Time <= info.CurrentAnimTime);
                }
            }
            return;
        }
        // The time wrapped (a looping animation passed its end).
        if (NotifyAt(parts, index).Time <= current)
        {
            while (true)
            {
                T6XAnimNotifyInfo notify = NotifyAt(parts, index);
                AddClientNotify(info, notify.Name, GetNotifyFracLeaf(info, info, notify.Time, dtime));
                ++index;
                if ((ushort)count <= (ushort)index)
                    return;
                if (info.CurrentAnimTime < NotifyAt(parts, index).Time)
                    return;
            }
        }
        if (oldTime < NotifyAt(parts, index).Time)
        {
            do
            {
                T6XAnimNotifyInfo notify = NotifyAt(parts, index);
                AddClientNotify(info, notify.Name, GetNotifyFracLeaf(info, info, notify.Time, dtime));
                ++index;
            }
            while ((ushort)index < (ushort)count);
            index = 0;
            while (NotifyAt(parts, index).Time <= info.CurrentAnimTime)
            {
                T6XAnimNotifyInfo notify = NotifyAt(parts, index);
                AddClientNotify(info, notify.Name, GetNotifyFracLeaf(info, info, notify.Time, dtime));
                ++index;
            }
        }
    }

    // ===== NotifyServerNotetrack (0071a5a0; t6mp 008dd8a0) =====
    // The percent time is 0 at every call site (t6mp 008dd972 / 008dd9c0 / 008dd9ff / 008dda4e: xorps xmm0, xmm0).
    void NotifyServerNotetrack(T6XAnimDObj obj, uint notifyName, uint notetrackName)
    {
        if (Pool.ServerNotifyList is { } list)
        {
            list.Add(new T6XAnimServerNotify(obj.EntNum - 1, notifyName, notetrackName, 0.0f));
            return;
        }
        (Pool.ServerNotify ?? throw new T6XAnimError("NotifyServerNotetrack: no server notify list and no script notify owner"))
            (obj.EntNum - 1, notifyName, notetrackName);
    }

    // ===== XAnimProcessServerNotify (0071a630; t6mp 008dd920) =====
    // Called BEFORE currentAnimTime moves to `time`: an entity's flagged animation reports every notetrack between the
    // two (a blend node through its notify child, the leaf the setter picked), or "end" when it has no parts.
    void XAnimProcessServerNotify(T6XAnimDObj obj, T6XAnimInfo info, float time)
    {
        if (obj.EntNum == 0)
            return;
        if (info.NotifyName == 0)
            return;
        float current = info.CurrentAnimTime;
        if (current == time)
            return;
        if (current != 1.0f)
        {
            T6XAnimParts? parts = null;
            if (info.AnimToModel == 0)
            {
                if (info.NotifyChild != 0)
                    parts = Anims.Entries[info.NotifyChild].Parts;
            }
            else
            {
                parts = info.Parts;
            }
            if (parts is not null)
            {
                int count = parts.Notify.Length;
                if (current > time)
                {
                    for (int i = GetNextNotifyIndex(parts, current); i < count; ++i)
                        NotifyServerNotetrack(obj, info.NotifyName, parts.Notify[i].Name);
                    current = 0.0f;
                }
                int index = GetNextNotifyIndex(parts, current);
                while (index < count)
                {
                    if (time < parts.Notify[index].Time)
                        return;
                    NotifyServerNotetrack(obj, info.NotifyName, parts.Notify[index].Name);
                    ++index;
                }
                return;
            }
            if (!(current > time) && time != 1.0f)
                return;
        }
        NotifyServerNotetrack(obj, info.NotifyName, Pool.Strings.EndNotetrackName);
    }
}
