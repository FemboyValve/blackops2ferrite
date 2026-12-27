using System.Text.Json;

namespace T6.Content;

/// <summary>
/// Selects which world rendering pipeline publishes BSP surfaces and static world models.
/// </summary>
public enum T6WorldProgramsMode
{
    /// <summary>Converted neutral WJ01/SJ01/MJ01 world path (diagnostic/fallback mode).</summary>
    Converted = 0,
    /// <summary>Default original retail DXBC indexed scene programs for BSP and static world models.</summary>
    Original = 1,
}

/// <summary>
/// Resolves <see cref="T6WorldProgramsMode"/> from the <c>T6_WORLD_PROGRAMS</c> diagnostic environment
/// override first, falling back to the project descriptor's <c>T6Rendering.WorldPrograms</c> property,
/// and defaulting to <see cref="T6WorldProgramsMode.Original"/>.
/// </summary>
public static class T6WorldProgramsConfig
{
    public const string EnvironmentVariable = "T6_WORLD_PROGRAMS";

    static volatile string? defaultDescriptorPath_;

    /// <summary>
    /// Records the active <c>.femproj</c> path observed by <see cref="T6ContentPlugin"/> so runtime callers
    /// that do not pass an explicit path resolve the same project setting.
    /// </summary>
    public static void SetDefaultDescriptorPath(string? femprojPath)
    {
        defaultDescriptorPath_ = string.IsNullOrWhiteSpace(femprojPath) ? null : femprojPath.Trim();
    }

    /// <summary>Returns whether the resolved world programs mode is <see cref="T6WorldProgramsMode.Original"/>.</summary>
    public static bool IsOriginal => Resolve() == T6WorldProgramsMode.Original;

    /// <summary>
    /// Resolves the active <see cref="T6WorldProgramsMode"/>.
    /// Precedence: <c>T6_WORLD_PROGRAMS</c> environment variable &gt; <c>T6Rendering.WorldPrograms</c> in
    /// <paramref name="femprojPath"/> (or the active project descriptor) &gt; <see cref="T6WorldProgramsMode.Original"/>.
    /// </summary>
    public static T6WorldProgramsMode Resolve(string? femprojPath = null)
    {
        string? envValue = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(envValue))
        {
            if (TryParseMode(envValue, out T6WorldProgramsMode envMode))
                return envMode;
            throw new ArgumentException(
                $"Invalid {EnvironmentVariable} value '{envValue}'. Expected 'Converted' or 'Original'.");
        }

        string? descriptorPath = !string.IsNullOrWhiteSpace(femprojPath) ? femprojPath : defaultDescriptorPath_;
        if (!string.IsNullOrWhiteSpace(descriptorPath) && File.Exists(descriptorPath))
        {
            if (TryReadFromFemproj(descriptorPath, out T6WorldProgramsMode fileMode))
                return fileMode;
        }

        return T6WorldProgramsMode.Original;
    }

    /// <summary>Parses a case-insensitive mode name (<c>Converted</c> or <c>Original</c>).</summary>
    public static bool TryParseMode(string? text, out T6WorldProgramsMode mode)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            mode = T6WorldProgramsMode.Converted;
            return false;
        }

        ReadOnlySpan<char> trimmed = text.AsSpan().Trim();
        if (trimmed.Equals("Converted", StringComparison.OrdinalIgnoreCase))
        {
            mode = T6WorldProgramsMode.Converted;
            return true;
        }
        if (trimmed.Equals("Original", StringComparison.OrdinalIgnoreCase))
        {
            mode = T6WorldProgramsMode.Original;
            return true;
        }

        mode = T6WorldProgramsMode.Converted;
        return false;
    }

    static bool TryReadFromFemproj(string femprojPath, out T6WorldProgramsMode mode)
    {
        mode = T6WorldProgramsMode.Converted;
        try
        {
            using FileStream stream = File.OpenRead(femprojPath);
            using JsonDocument document = JsonDocument.Parse(stream);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;
            if (!root.TryGetProperty("T6Rendering", out JsonElement rendering) ||
                rendering.ValueKind != JsonValueKind.Object)
                return false;
            if (!rendering.TryGetProperty("WorldPrograms", out JsonElement worldPrograms) ||
                worldPrograms.ValueKind != JsonValueKind.String)
                return false;
            return TryParseMode(worldPrograms.GetString(), out mode);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }
}
