namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Complete ZM00475690. The optional retail sight view/visitor are explicit
    // inputs. They are separate from CallThink's GJK proximity visitor. An
    // absent sight global uses the actual actor eye and ordinary world trace.
    bool Actor_CanSeePointEx(uint actor, ReadOnlySpan<float> point, float fovDot,
        float maxDistanceSquared, int ignoreEntityNumber,
        ReadOnlySpan<float> activeView = default, IReadOnlyList<T6ColPrim>? activePrimitives = null)
    {
        if (point.Length < 3) throw new ArgumentException("A sight point requires three coordinates", nameof(point));
        if (!activeView.IsEmpty && activeView.Length < 3)
            throw new ArgumentException("An active actor view requires three coordinates", nameof(activeView));
        if (activeView.IsEmpty && activePrimitives != null)
            throw new ArgumentException("Active actor primitives require their owning view", nameof(activeView));
        if (activePrimitives != null)
            ValidateSightPrimitives(new SightContext(0, Primitives: activePrimitives));
        Span<float> eye = stackalloc float[3];
        if (activeView.IsEmpty)
        {
            Actor_UpdateEyeInformation(actor);
            for (uint k = 0; k < 3; ++k) eye[(int)k] = mem.F32(actor + 0x244 + k * 4);
        }
        else activeView[..3].CopyTo(eye);
        float x = point[0] - eye[0], y = point[1] - eye[1], z = point[2] - eye[2];
        float squared = x * x + y * y;
        squared += z * z;
        if (!Actor_PointVisibilityPolicy(actor, x, y, z, squared, fovDot, maxDistanceSquared))
            return false;
        return Actor_SightTrace(actor, eye, point, ignoreEntityNumber, activePrimitives);
    }

    bool Actor_PointVisibilityPolicy(uint actor, float x, float y, float z,
        float squared, float fovDot, float maxDistanceSquared)
    {
        // UCOMISS/LAHF tests enable these branches for nonzero OR unordered
        // inputs. COMISS/JA rejects ordered greater values only.
        if (maxDistanceSquared != 0f &&
            (squared > maxDistanceSquared || squared > LevelF32(GL.level_locals_t.fFogOpaqueDistSqrd)))
            return false;
        if (fovDot != 0f)
        {
            Actor_UpdateEyeInformation(actor);
            float dot = mem.F32(actor + 0x250) * x + mem.F32(actor + 0x254) * y;
            dot += mem.F32(actor + 0x258) * z;
            if (dot < 0f) return false;
            // Native multiplies distance*fov*fov, not distance*(fov*fov).
            if (squared * fovDot * fovDot > dot * dot) return false;
        }
        return true;
    }
}
