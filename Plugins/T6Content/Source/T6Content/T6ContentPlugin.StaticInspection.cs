using T6.Content.Loader;

namespace T6.Content;

public sealed partial class T6ContentPlugin
{
    static T6ContentPlugin? staticInspection_;

    /// <summary>
    /// Reads the static inspection map's GfxWorld (the developer viewer has no T6 client session to ask): the database
    /// memory and the GfxWorld header of the current inspection zone, under the provider gate so no capture or release
    /// runs meanwhile. Null when this process is not a static inspection or no inspection zone is loaded.
    /// </summary>
    internal static T? ReadStaticInspectionWorld<T>(Func<XMemory, uint, T> read) where T : class
    {
        ArgumentNullException.ThrowIfNull(read);
        if (staticInspection_ is not { } plugin) return null;
        lock (plugin.gate_)
        {
            if (plugin.zone_ is not { IsLoaded: true } zone || plugin.database_ is not { } database) return null;
            return read(database.Memory, T6WorldSky.GfxWorldOf(zone));
        }
    }
}
