using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Gsc;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

// CG_RegisterGrenadeFx + the paired client's CG_RestartSmokeGrenades004b88c0.
// This owns the actual registration list, not a list synthesized from pending
// weapon fire events. All operations use the session's shared client FX pool.
internal sealed class T6ClientSmokeGrenades(IT6WeaponDefs definitions, T6FxRuntime runtime)
{
    readonly uint[] grenadeEffects = new uint[40];
    readonly bool[] registeredWeapons = new bool[256];
    readonly int ownerThread = Environment.CurrentManagedThreadId;
    int count;
    internal int RegisteredEffectCount => count;
    internal readonly record struct Smoke(uint Weapon, int Launch, Vector3 Origin, T6FxEvaluation.Orientation Axis);

    void RequireOwner()
    {
        if (Environment.CurrentManagedThreadId != ownerThread)
            throw new InvalidOperationException("Smoke replay must run on the owning client FX thread.");
    }

    // CG_RegisterItems reads the received CS_ITEMS bitmap, four weapons per
    // hexadecimal character. Index zero is excluded by the original loop.
    internal void RegisterItems(ReadOnlySpan<byte> bitmap)
    {
        RequireOwner();
        for (uint weapon = 1; weapon < 256; ++weapon)
        {
            int character = (int)(weapon >> 2);
            if (character >= bitmap.Length || bitmap[character] == 0) return;
            int value = unchecked((sbyte)bitmap[character]);
            int nibble = value + (value < 0x3a ? -0x30 : -0x57);
            if ((nibble & (1 << ((int)weapon & 3))) == 0) continue;
            if (definitions.LastParsedWeaponIndex + 1 <= weapon) return;
            RegisterWeapon(weapon);
        }
    }

    internal void RegisterWeapon(uint weapon)
    {
        RequireOwner();
        int index = (int)(weapon & 255);
        if (registeredWeapons[index]) return;
        var definition = definitions.Def(weapon);
        // These are exactly the two registrations in CG_RegisterWeapon.
        if (definition.projTrailEffect != 0) RegisterEffect(definition.projTrailEffect);
        if (definition.projExplosionEffect != 0) RegisterEffect(definition.projExplosionEffect);
        registeredWeapons[index] = true;
    }

    void RegisterEffect(uint header)
    {
        for (int i = 0; i < count; ++i) if (grenadeEffects[i] == header) return;
        if (count == grenadeEffects.Length)
            throw new InvalidDataException("CG_RegisterGrenadeFx exceeded its 40 authored definition slots.");
        grenadeEffects[count++] = header;
    }

    internal void ResetRegistration()
    {
        RequireOwner();
        Array.Clear(grenadeEffects); Array.Clear(registeredWeapons); count = 0;
    }

    internal void Restart(ServerSnapshot? snapshot, int clientTime)
    {
        RequireOwner();
        // The source pool is synchronous and single-owner: there are no pending
        // FX worker commands to join. Do not replace its selective kill with Clear.
        T6MovementEntitySnapshot.State[] states = snapshot is null ? [] :
            snapshot.Extensions.TryGetValue(T6ServerGame.MovementEntityStateExtension, out var bytes)
                ? T6MovementEntitySnapshot.Decode(bytes)
                : throw new InvalidDataException("Smoke replay requires the retained complete entity snapshot.");
        foreach (uint effect in grenadeEffects) if (effect != 0) runtime.KillEffectDef(effect);
        runtime.RewindTo(clientTime);
        Span<float> matrix = stackalloc float[9];
        Span<float> quaternion = stackalloc float[4];
        foreach (var state in states)
        {
            if (!TryCapture(state.Image, clientTime, out var smoke)) continue;
            uint explosion = definitions.Def(smoke.Weapon).projExplosionEffect;
            var axis = smoke.Axis;
            matrix[0] = axis.Forward.X; matrix[1] = axis.Forward.Y; matrix[2] = axis.Forward.Z;
            matrix[3] = axis.Right.X; matrix[4] = axis.Right.Y; matrix[5] = axis.Right.Z;
            matrix[6] = axis.Up.X; matrix[7] = axis.Up.Y; matrix[8] = axis.Up.Z;
            GscBuiltinsCommon.AxisToQuat(matrix, quaternion);
            var frame = new Frame(smoke.Origin, new(quaternion[0], quaternion[1], quaternion[2], quaternion[3]));
            // The original scans all forty slots, including duplicates if an
            // invalid external producer supplied them. Our real registry deduplicates.
            foreach (uint effect in grenadeEffects)
            {
                if (effect != explosion) continue;
                int handle = runtime.Play(effect, smoke.Launch, frame);
                runtime.ReleaseCallerReference(handle); // FX_PlayOrientedEffect's status8000/DelRef.
            }
        }
    }

    internal static bool TryCapture(ReadOnlySpan<byte> image, int clientTime, out Smoke smoke)
    {
        if (image.Length != GL.entityState_s.Size) throw new InvalidDataException("Invalid retained smoke entity image.");
        smoke = default;
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(image.Slice(4, 4));
        int expiry = BinaryPrimitives.ReadInt32LittleEndian(image.Slice(128, 4));
        int launch = BinaryPrimitives.ReadInt32LittleEndian(image.Slice(84, 4));
        if ((flags & 0x4000) == 0 || clientTime > expiry || launch > clientTime ||
            BinaryPrimitives.ReadInt16LittleEndian(image.Slice(216, 2)) != 0) return false;
        int sequence = BinaryPrimitives.ReadInt16LittleEndian(image.Slice(240, 2));
        uint direction = BinaryPrimitives.ReadUInt32LittleEndian(image.Slice(196 + ((sequence - 1) & 3) * 4, 4));
        uint weapon = BinaryPrimitives.ReadUInt32LittleEndian(image.Slice(228, 4));
        var origin = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(image.Slice(24, 4)),
            BinaryPrimitives.ReadSingleLittleEndian(image.Slice(28, 4)),
            BinaryPrimitives.ReadSingleLittleEndian(image.Slice(32, 4)));
        smoke = new(weapon, launch, origin, Axis(direction));
        return true;
    }

    // Actual ByteToDir004ba5c0 then SIMD axis constructor00684720. Keep
    // strict component comparisons, float product/add order and cross handedness.
    internal static T6FxEvaluation.Orientation Axis(uint direction)
    {
        Vector3 forward = direction < 162
            ? new(T6BulletTables.ByteDirs[direction * 3], T6BulletTables.ByteDirs[direction * 3 + 1],
                  T6BulletTables.ByteDirs[direction * 3 + 2]) : Vector3.Zero;
        float x2 = forward.X * forward.X, y2 = forward.Y * forward.Y, z2 = forward.Z * forward.Z;
        int selected = y2 < x2 ? 1 : 0;
        if (z2 < (selected == 0 ? x2 : y2)) selected = 2;
        float component = selected == 0 ? forward.X : selected == 1 ? forward.Y : forward.Z;
        float negative = -component;
        var up = new Vector3(forward.X * negative, forward.Y * negative, forward.Z * negative);
        if (selected == 0) up.X += 1; else if (selected == 1) up.Y += 1; else up.Z += 1;
        float length = MathF.Sqrt(up.X * up.X + up.Y * up.Y + up.Z * up.Z);
        if (0 <= -length) length = 1;
        float inverse = 1 / length;
        up = new(up.X * inverse, inverse * up.Y, up.Z * inverse);
        var right = new Vector3(forward.Z * up.Y - forward.Y * up.Z,
            forward.X * up.Z - forward.Z * up.X, forward.Y * up.X - forward.X * up.Y);
        return new(Vector3.Zero, forward, right, up);
    }
}
