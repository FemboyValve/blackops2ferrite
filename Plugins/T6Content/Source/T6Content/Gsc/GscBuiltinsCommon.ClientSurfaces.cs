namespace T6.Content.Gsc;

internal static partial class GscBuiltinsCommon
{
    static void RegisterClientSurfaces() =>
        GscNatives.Register(0x005579b0, CScr_GetSurfaceStrings);

    // Paired client005579b0 calls0064e8f0 for every index0..31, then adds
    // each string to its client VM array. Use the authenticated provider table
    // already shared by collision/physical-surface publication.
    static void CScr_GetSurfaceStrings(GscInstance instance)
    {
        GscVm.Scr_MakeArray(instance);
        for (int surface = 0; surface < 32; ++surface)
        {
            GscVm.Scr_AddString(instance, System.Text.Encoding.Latin1.GetBytes(
                T6SurfaceTypes.SurfaceTypeName(surface)));
            GscVm.Scr_AddArray(instance);
        }
    }
}
