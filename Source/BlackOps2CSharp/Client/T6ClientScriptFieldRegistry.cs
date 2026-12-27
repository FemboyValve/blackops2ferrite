using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// Values carried by the admitted game-state message, not copied from the
// mutable server registration table while client scripts execute.
internal readonly record struct T6ClientFieldProtocol(uint Hash, uint HighestVersion,
    bool LocalClientUiActive, bool DemoPlaying);

internal sealed class T6ClientScriptFieldRegistry
{
    readonly GscInstance instance;
    internal BgClientFields Fields { get; }

    internal T6ClientScriptFieldRegistry(GscInstance instance, Func<T6ClientFieldProtocol> protocol)
    {
        this.instance = instance;
        if (instance.inst != ScriptInstance.SCRIPTINSTANCE_CLIENT)
            throw new ArgumentException("The client-field registry requires script instance 1.", nameof(instance));
        ArgumentNullException.ThrowIfNull(protocol);
        var api = new ClientApi(protocol);
        Fields = new BgClientFields(instance.sl, api) { IsLevelBgs = false };
        api.Owner = Fields;
    }

    // CG_Init 00506c3b..00506c59 installs these four actual paired-client
    // callbacks. In particular client registration accepts a higher replacement
    // version; the server's LevelBgsClientFieldApi rejects every replacement.
    internal sealed class ClientApi(Func<T6ClientFieldProtocol> protocol) : IBgClientFieldApi
    {
        // NOT RETAIL, diagnostics: the registry this API serves (set by the constructor), so a hash mismatch can list its fields.
        public BgClientFields? Owner { get; set; }

        public bool AllowVersionReRegistration() => true; // 00684540
        public bool FieldVersionAllowsRegistration(ClientField field, uint version) => field.version < version; // 0053c650
        public bool ServerVersionAllowsRegistration(uint version) => protocol().HighestVersion >= version; // 006e02c0
        public void CompareHashToGameState(uint hash) // 0056d000
        {
            var state = protocol();
            if (!state.DemoPlaying && state.LocalClientUiActive && state.Hash != hash)
            {
                // NOT RETAIL, diagnostics: which fields differ (the lines only one of the two registries has).
                var client = Owner?.Describe() ?? [];
                var server = T6ServerGame.LastFinalizedClientFields ?? [];
                string onlyClient = string.Join("; ", client.Except(server).Take(12)), onlyServer = string.Join("; ", server.Except(client).Take(12));
                throw new GscTrapException(0x0056d000, $"EXE_CLIENT_FIELD_MISMATCH (client hash {hash:x8}, game state {state.Hash:x8}; {client.Count} client fields, {server.Count} server fields; only on the client: [{onlyClient}]; only on the server: [{onlyServer}])");
            }
        }
    }

    // CScr_RegisterClientField 007cdc80..007cde32 (source 00491220).
    // The function parameter is mandatory, but undefined means no callback.
    // Optional booleans are true only for integer 1, and the two optional
    // floating bounds participate in the same layout hash as server fields.
    internal void Register()
    {
        string setName = System.Text.Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(GscVm.Scr_GetConstString(instance, 0)));
        string name = System.Text.Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(GscVm.Scr_GetConstString(instance, 1)));
        int version = GscVm.Scr_GetInt(instance, 2);
        uint bits = unchecked((uint)GscVm.Scr_GetInt(instance, 3));
        uint typeName = GscVm.Scr_GetConstString(instance, 4);
        uint callback = GscVm.Scr_GetType(instance, 5) == 0 ? 0 : GscVm.Scr_GetFunc(instance, 5);
        int set = Fields.GetClientFieldSetFromSetName(setName);
        if (set == -1)
        {
            GscVm.Scr_ParamError(instance, 0, $"{setName} not a valid name for a clientfield set.");
            return;
        }
        if (bits - 1 > 0x1f)
        {
            GscVm.Scr_ParamError(instance, 1, $"RegisterClientField can only accept bit ranges between 1 and 32.  {bits} requested.");
            return;
        }
        uint type;
        if (typeName == instance.scr_const!["cf_int"]) type = ClientFieldType.Int;
        else if (typeName == instance.scr_const!["cf_float"]) type = ClientFieldType.Float;
        else
        {
            GscSys.Com_Error(GscSys.ERR_DROP, "Unknown type passed to BG_GetClientFieldTypeFromTypeName");
            return;
        }
        uint count = instance.gScrVmPub.outparamcount;
        int hostOnly = count > 6 && GscVm.Scr_GetInt(instance, 6) == 1 ? 1 : 0;
        int zeroWhenNew = count > 7 && GscVm.Scr_GetInt(instance, 7) == 1 ? 1 : 0;
        float minimum = count > 8 ? (float)GscVm.Scr_GetFloat(instance, 8) : 0;
        float maximum = count > 9 ? (float)GscVm.Scr_GetFloat(instance, 9) : 1;
        var field = Fields.RegisterClientFieldInternal(set, name, version, bits, type,
            unchecked((int)callback), hostOnly, zeroWhenNew);
        if (field != null)
        {
            field.floatMin = minimum;
            field.floatMax = maximum;
        }
    }

    internal void FinalizeRegistration() => Fields.FinalizeRegistration();
}
