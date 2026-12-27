using System.Numerics;
using Ferrite.Managed;

namespace T6.Game;

// G-B7a: the scriptable shader constant sets (T6ClientShaderConstantSet, written by mapshaderconstant) as the custom primitive
// data of the components that draw the entity (docs/custom_primitive_data.md, owner ABI V51).
//
// Retail: R_ScriptableConstantSet (t6zm 00735900..00735a8a) copies each used entry (value[i], constantSource[i]) of the
// entity's pose.constantSet into the scene entity, and RB_ApplyShaderConstantSet (008a5b70) writes each into the code
// constant its source names (g_scriptableConstantArray[23], T6ScriptableConstantSources) before the model's draw. Ferrite has
// no per-draw code constant file, so the per-primitive register file is the component's custom primitive data. The
// slot layout is fixed here once and the lit-model programs read it (T6ScriptVector0() = FerriteCustomPrimitiveData(0)):
//
//   data[4 * k .. 4 * k + 3]  = code constant 0xa9 + k = scriptVector<k>, k = 0..6   (the value's x y z w, unconverted)
//   data[28]                  = code constant 0x6a _characterCharredAmount (.x; slot 7 is (charred, infrared, 0, 0))
//   data[29]                  = the infrared flag: NOT published here (G-B8f, CG_GetInfraredRenderFlags 00432620)
//
// PORT-OMITTED (logged once each, never invented):
//   scriptVector7 (0xb0): slot 7 is the charred / infrared register of the plan, so scriptVector7 has no slot. No transcribed
//       program reads it (the cloth, skin, gore and eye programs read scriptVector0 / scriptVector2 only).
//   _characterDissolveColor (0xa4), heroLighting* (0x97..0x99), weaponParam* (0xb3..0xbc): not custom data. Hero lighting is the
//       T6View collection (R_SetHeroLighting); weaponParam* is G-B7c; dissolve has no transcribed reader.
//   destructibleBurnAmount -> 0x6a (the destructible DObjs' own burn state): G-B10a mounts the destructible presentation.
internal static class T6ClientShaderConstantPublication
{
    internal const int FloatCount = 32;
    const byte ScriptVector0Source = 0xa9, ScriptVector6Source = 0xaf, CharredAmountSource = 0x6a, WeaponParam0Source = 0xb3;
    internal const int WeaponParam0Float = 24;
    internal const int CharredAmountFloat = 28;
    static readonly HashSet<byte> reported = [];

    /// <summary>The 32 custom primitive floats a constant set stands for (all zero for no set / no used entry).</summary>
    internal static void Pack(T6ClientShaderConstantSet? set, Span<float> data, T6ClientShaderConstantSet? weaponSet = null)
    {
        if (data.Length != FloatCount) throw new ArgumentException("custom primitive data is 32 floats", nameof(data));
        data.Clear();
        if (set is not null)
        {
            for (int index = 0; index < T6ClientShaderConstantSet.Count; ++index)
            {
                if ((set.Used & (1 << index)) == 0) continue;                           // R_ScriptableConstantSet copies used bits only
                byte source = set.ConstantSource[index];
                Vector4 value = set.Value[index];
                if (source >= ScriptVector0Source && source <= ScriptVector6Source)
                {
                    int first = (source - ScriptVector0Source) * 4;
                    data[first] = Finite(value.X); data[first + 1] = Finite(value.Y);
                    data[first + 2] = Finite(value.Z); data[first + 3] = Finite(value.W);
                }
                else if (source == WeaponParam0Source)
                {
                    data[WeaponParam0Float] = Finite(value.X); data[WeaponParam0Float + 1] = Finite(value.Y);
                    data[WeaponParam0Float + 2] = Finite(value.Z); data[WeaponParam0Float + 3] = Finite(value.W);
                }
                else if (source == CharredAmountSource) data[CharredAmountFloat] = Finite(value.X);
                else Omitted(source);
            }
        }
        if (weaponSet is not null)
        {
            for (int index = 0; index < T6ClientShaderConstantSet.Count; ++index)
            {
                if ((weaponSet.Used & (1 << index)) == 0) continue;
                if (weaponSet.ConstantSource[index] != WeaponParam0Source) continue;
                Vector4 value = weaponSet.Value[index];
                data[WeaponParam0Float] = Finite(value.X); data[WeaponParam0Float + 1] = Finite(value.Y);
                data[WeaponParam0Float + 2] = Finite(value.Z); data[WeaponParam0Float + 3] = Finite(value.W);
            }
        }
    }

    // Custom primitive data must be finite (the engine rejects a write otherwise); a script float is not guaranteed to be.
    static float Finite(float value) => float.IsFinite(value) ? value : 0.0f;

    static void Omitted(byte source)
    {
        lock (reported)
            if (!reported.Add(source)) return;
        Console.Error.WriteLine(source == 0xb0
            ? "PORT-OMITTED G-B7a: scriptVector7 (code constant 0xb0) has no custom primitive data slot (slot 7 is the charred / infrared register); t6zm 008a5b70."
            : $"PORT-OMITTED G-B7a: scriptable constant source 0x{source:x2} is not custom primitive data (hero lighting: T6View, weaponParam*: G-B7c); t6zm 008a5b70.");
    }

    /// <summary>Writes the set's custom data to the component; the SDK sends only a change (it compares with its copy).</summary>
    internal static void Publish(CSkeletalMeshComponent component, T6ClientShaderConstantSet? set,
        T6ClientShaderConstantSet? weaponSet = null)
    {
        Span<float> data = stackalloc float[FloatCount];
        Pack(set, data, weaponSet);
        component.SetCustomPrimitiveDataFloatArray(0, data);
    }
}
