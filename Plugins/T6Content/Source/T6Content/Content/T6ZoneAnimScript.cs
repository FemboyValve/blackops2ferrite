using System.Text;
using T6.Content.Loader;

namespace T6.Content;

/// <summary>
/// The player animation script data of the loaded zones: BG_AnimScriptLoad's inputs read from the database
/// (rawfile "mp/playeranim.script", the anim tree "animtrees/multiplayer.atr" and the XAnimParts the tree names), resolved by
/// <see cref="T6AnimScriptBuilder"/>. Docs/T6ModelAnimScope.md section 8.
/// </summary>
public static class T6ZoneAnimScript
{
    public const string ScriptFile = "mp/playeranim.script", TreeFile = "animtrees/multiplayer.atr";

    // Paired ZM00936430 selects zm/playeranim.script outside demo playback;
    // BG_FindAnims00938710 resolves main/torso/legs in zombie_player.
    public static string PlayerScriptFile(XAssetDatabase database) => database.ModeProfile.IsZombies ? "zm/playeranim.script" : ScriptFile;
    public static string PlayerTreeFile(XAssetDatabase database) => database.ModeProfile.IsZombies ? "animtrees/zombie_player.atr" : TreeFile;

    /// <summary>
    /// Parses and resolves the script. <paramref name="playerAnimTypes"/> is the bgame's g_playerAnimTypeNames
    /// (BG_LoadPlayerAnimTypes, mp/playeranimtypes.txt order): the weapon's playerAnimType indexes it.
    /// </summary>
    public static T6AnimScriptData Load(XAssetDatabase database, IReadOnlyList<string> playerAnimTypes)
    {
        string scriptFile = PlayerScriptFile(database), treeFile = PlayerTreeFile(database);
        string script = Latin1(database, scriptFile);
        var tree = T6AnimTree.Parse(T6AnimTree.DecodeAtr(Bytes(database, treeFile)), Path.GetFileName(treeFile));
        return T6AnimScriptBuilder.Build(T6PlayerAnimScript.Parse(script), new ZoneInputs(database, tree, playerAnimTypes));
    }

    static byte[] Bytes(XAssetDatabase database, string name)
    {
        var entry = database.Find(XAssetType.RawFile, name) ?? throw new InvalidDataException($"no rawfile {name}");
        XMemory memory = database.Memory;
        int length = memory.I32(entry.Header + L.RawFile.len);
        return length <= 0 ? [] : memory.Span(memory.U32(entry.Header + L.RawFile.buffer), length).ToArray();
    }

    static string Latin1(XAssetDatabase database, string name) => Encoding.Latin1.GetString(Bytes(database, name));

    sealed class ZoneInputs(XAssetDatabase database, T6AnimTree tree, IReadOnlyList<string> types) : IT6AnimScriptInputs
    {
        public IReadOnlyList<string> PlayerAnimTypes { get; } = types;
        public int StanceAllowMovementInterruptTime => 200;   // bg_playerAnimStanceAllowMovementInteruptTime default
        public float AnimationMoveSpeed(string animation) => 0f;   // ledger A-6

        // XAnimParts length: numframes / framerate seconds (ledger A-4 for the exact rounding). A name the tree lacks is
        // Scr_FindAnim's failure; a tree name whose XAnimParts no loaded zone holds has no length yet.
        public int? AnimationDuration(string animation)
        {
            if (tree.FindAnimation(animation) is null)
                return null;
            if (database.Find(XAssetType.XAnimParts, animation) is not { IsDefault: false } entry)
                return null;
            XMemory memory = database.Memory;
            float frames = memory.U16(entry.Header + L.XAnimParts.numframes);
            float rate = memory.F32(entry.Header + L.XAnimParts.framerate);
            return rate > 0 ? Math.Max(1, (int)(frames / rate * 1000f)) : 1;
        }
    }
}
