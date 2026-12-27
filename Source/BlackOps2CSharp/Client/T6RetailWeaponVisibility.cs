using System.Numerics;

namespace T6.Game;

// CG_IsWeaponVisible 0046be40 (recomp Engine/src/CIL_library/source_part22.cpp:1398-1461) and the ci->hideWeapon state machine of
// CG_UpdateWeaponVisibilityInternal 0046c020 (source_part26.cpp:1556-1660), as pure functions over a trace delegate.
//
// The weapon model's box along the tag's forward axis, from its mins.x (relative to the model's base pose) for its own length, is traced with a point
// capsule (mask 0x1001, passing the entity itself); when more than 3.0 units of it (DCONSTsnd_playing_priority_boost, retail 0x00aba2bc) are blocked, the
// view origin is traced to the start of the box: any hit there means the weapon is not visible and ci->hideWeapon is set (the weapon's bones are hidden
// in BG_UpdatePlayerDObj's else arm). The state machine re-tests at random intervals of 100..199 ms.
internal static class T6RetailWeaponVisibility
{
    /// <summary>The blocked length that makes the second trace run (DCONSTsnd_playing_priority_boost).</summary>
    internal const float BlockedLengthLimit = 3.0f;

    /// <summary>CG_TraceCapsule of a point from <c>start</c> to <c>end</c> (contents 0x1001, the entity passed): the trace fraction (1 = clear).</summary>
    internal delegate float Trace(Vector3 start, Vector3 end);

    internal static bool IsWeaponVisible(Vector3 origin, Vector3 forward, float minsX, float maxsX, float baseTransX, Vector3 viewOrigin, Trace trace)
    {
        float length = maxsX - minsX;
        float offset = minsX - baseTransX;
        Vector3 start = new(forward.X * offset + origin.X, forward.Y * offset + origin.Y, forward.Z * offset + origin.Z);
        Vector3 end = new(forward.X * length + start.X, forward.Y * length + start.Y, forward.Z * length + start.Z);
        float fraction = trace(start, end);
        if (BlockedLengthLimit < length - fraction * length)
            return trace(viewOrigin, start) == 1.0f;
        return true;
    }

    /// <summary>
    /// The state machine around it (0046c121..): returns the new hideWeapon. <paramref name="nextTest"/> is ci->nextHideWeaponTime: while the weapon is shown the
    /// test runs only outside the window [next - 200, next) and then draws the next time with <paramref name="random"/> (rand() % 100 + 100 + time). A hidden
    /// weapon is tested every call. Changes of the result set the DObj dirty (the caller).
    /// </summary>
    internal static bool Update(bool hidden, ref int nextTest, int time, Func<int> random, Func<bool> visible)
    {
        if (!hidden)
        {
            if (nextTest <= time + 200 && time < nextTest) return hidden;
            nextTest = random() % 100 + 100 + time;
        }
        return !visible();
    }
}
