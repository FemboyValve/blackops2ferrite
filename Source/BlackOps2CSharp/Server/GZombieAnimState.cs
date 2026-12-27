using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    internal sealed record ZombieAnimSubState(ushort Animation, ushort Alias);
    internal sealed record ZombieAnimState(ushort Name, ushort Notify, byte Flags, ZombieAnimSubState[] SubStates);
    sealed class ZombieAnimStateDef(uint treeIndex, ushort name)
    {
        internal readonly uint TreeIndex = treeIndex;
        internal readonly ushort Name = name;
        internal ZombieAnimState[]? States;
    }
    readonly List<ZombieAnimStateDef> zombieAnimStateDefs = [];
    readonly Dictionary<int, ZombieAnimStateDef> zombieAiAnimDefs = [];
    readonly List<ushort> zombieAnimStateStrings = [];
    internal object[] DiagnosticZombieAnimStateDefs => zombieAnimStateDefs.Select(def => (object)new
    {
        name = S(sl.SL_ConvertToString(def.Name)), treeIndex = def.TreeIndex,
        loaded = def.States != null, states = def.States?.Length ?? 0,
        substates = def.States?.Sum(state => state.SubStates.Length) ?? 0,
    }).ToArray();

    // Actual ZM wrapper00857060 and BG_AnimStateDef_Precache004efbc0:
    // deduplicate by tree identity and string, retain one name reference per
    // unique definition, and map each authored AI type to that definition.
    void GScr_PrecacheZombieAnimStateDef()
    {
        int type = GscVm.Scr_GetInt(inst, 0);
        uint tree = GscVm.Scr_GetAnimTreeIndex(inst, 1, 1, zombieScriptAnims_.ContainsKey);
        ushort name = (ushort)GscVm.Scr_GetConstString(inst, 2);
        var definition = zombieAnimStateDefs.FirstOrDefault(def => def.TreeIndex == tree && def.Name == name);
        if (definition == null)
        {
            if (zombieAnimStateDefs.Count == 8)
                throw Com_Error(1, "BG_PrecacheAnimStateDef: Exceeded max number of animStateDefs (8)\n");
            sl.SL_AddRefToString(name);
            definition = new(tree, name);
            zombieAnimStateDefs.Add(definition);
        }
        zombieAiAnimDefs[type] = definition;
    }

    // t6zm 007cd000 (CSC precacheanimstatedef) without a local server: BG_AnimStateDef_Precache into the client's own definitions
    // (t6mp 007cd03b). The remote client's content shell holds the actor anim trees its own zones built (LoadZombieAnimationTrees
    // through ClientLoadServerSideScripts), so the client script's animtree (an index of the client instance) is matched to the shell's
    // tree by name, then deduplicated and mapped per AI type exactly like the server's wrapper. The .asd text is parsed lazily by
    // BG_ActorAnimStateRow (the client's BG_AnimStateDef_Load runs after the client scripts, before any actor is posed).
    internal void ClientPrecacheZombieAnimStateDef(int type, string treeName, string defName)
    {
        uint tree = 0;
        foreach (var candidate in zombieScriptAnims_)
            if (string.Equals(candidate.Value.Name, treeName, StringComparison.OrdinalIgnoreCase)) { tree = candidate.Key; break; }
        if (tree == 0)
            throw Trap(0x007cd03b, $"precacheanimstatedef: the client has no actor animation tree '{treeName}'");
        ushort name = (ushort)sl.SL_GetString(Z(defName), 0, 4);
        var definition = zombieAnimStateDefs.FirstOrDefault(def => def.TreeIndex == tree && def.Name == name);
        if (definition == null)
        {
            if (zombieAnimStateDefs.Count == 8)
                throw Com_Error(1, "BG_PrecacheAnimStateDef: Exceeded max number of animStateDefs (8)\n");
            definition = new(tree, name);
            zombieAnimStateDefs.Add(definition);
        }
        else sl.SL_RemoveRefToString(name);   // the existing definition already owns one reference to this name
        zombieAiAnimDefs[type] = definition;
    }

    internal T6XAnims ResolveActorAnimTree(byte type) => zombieAiAnimDefs.TryGetValue(type, out var definition)
        ? ZombieScriptAnims(definition.TreeIndex)
        : throw Trap(0x005fcfb0, $"AI type {type} has no authored animation state definition.");

    // Actual ZM00564dc0 ->00792be0 ->00792640. Managed records replace
    // hunk pointers, retaining authored order, ushort indices and byte flags.
    void LoadZombieAnimStateDefs()
    {
        foreach (var definition in zombieAnimStateDefs) LoadZombieAnimStateDef(definition);
    }

    void LoadZombieAnimStateDef(ZombieAnimStateDef definition)
    {
        string name = S(sl.SL_ConvertToString(definition.Name));
        string filename = $"animstatedefs/{name}.asd";
        var asset = Database.Find(XAssetType.RawFile, filename)
            ?? throw Com_Error(1, $"Missing animation state definition '{filename}'.");
        Database.FindXAssetHeader(XAssetType.RawFile, filename);
        var memory = Database.Memory;
        // Com_LoadRawTextFile_FastFile returns the raw buffer directly;
        // ASD files use plaintext, unlike compressed script ATR containers.
        string text = memory.CString(memory.U32(asset.Header + L.RawFile.buffer));
        definition.States = ParseZombieAnimStateDef(text, name, ZombieScriptAnims(definition.TreeIndex));
    }

    ZombieAnimState[] ParseZombieAnimStateDef(string text, string name, T6XAnims anims)
    {
        var cursor = BgCharPtr.Of(Encoding.Latin1.GetBytes(text));
        var states = new List<ZombieAnimState>();
        string[] properties = ["restart", "aliased", "notify", "missing_legs"];
        BgParse.Com_BeginParseSession(Z("BG_AnimStateDef_Parse"));
        try
        {
            string Token(bool onLine = false) => Encoding.Latin1.GetString((onLine
                ? BgParse.Com_ParseOnLine(ref cursor) : BgParse.Com_Parse(ref cursor)).Token).ToLowerInvariant();
            InvalidDataException Error(string message) => new($"BG_AnimStateDef_Parse '{name}': {message}");
            ushort String(string value)
            {
                ushort handle = (ushort)sl.SL_GetString(Z(value), 0, 4);
                zombieAnimStateStrings.Add(handle);
                return handle;
            }
            for (string stateName = Token(); stateName.Length != 0; stateName = Token())
            {
                if (stateName is ":" or "{") throw Error("state declaration missing a name");
                if (properties.Contains(stateName)) throw Error($"invalid state name '{stateName}', cannot be the same as a property name");
                if (states.Count == 256) throw Error("MAX_ANIMSTATES exceeded (256)");
                ushort stateString = String(stateName), notify = scr_const["done"];
                byte flags = 0;
                string token = Token();
                if (token.Length == 0) throw Error("unexpected end of file while parsing state declaration");
                if (token == ":")
                {
                    token = Token();
                    if (token == "{") throw Error($"state '{stateName}' flag prefix without flags");
                    while (token != "{")
                    {
                        switch (token)
                        {
                            case "restart": flags |= 1; break;
                            case "aliased": flags |= 2; break;
                            case "missing_legs": flags |= 4; break;
                            case "notify":
                                string notification = Token(true);
                                if (notification.Length == 0 || notification == "{") throw Error($"state '{stateName}' missing notify string");
                                if (properties.Contains(notification)) throw Error($"invalid notify '{notification}', cannot be the same as a property name");
                                if (notification != "done") notify = String(notification);
                                break;
                            default: throw Error($"state '{stateName}' has invalid flag '{token}'");
                        }
                        token = Token();
                        if (token.Length == 0) throw Error("unexpected end of file while parsing state declaration");
                    }
                }
                if (token != "{") throw Error($"state '{stateName}' missing declaration");
                var substates = new List<ZombieAnimSubState>();
                while ((token = Token()) != "}")
                {
                    if (token.Length == 0) throw Error("unexpected end of file while parsing substates");
                    if (substates.Count == 64) throw Error($"MAX_ANIMSUBSTATES exceeded (64) in state '{stateName}'");
                    ushort alias = 0;
                    if ((flags & 2) != 0)
                    {
                        alias = String(token);
                        token = Token(true);
                        if (token.Length == 0 || token == "}") throw Error($"state '{stateName}' has aliased substate with no matching anim");
                    }
                    int animation = anims.GetAnimIndex(token);
                    if (animation < 0) throw Error($"state '{stateName}' has animation '{token}' missing from its animtree");
                    substates.Add(new(checked((ushort)animation), alias));
                }
                if (substates.Count == 0) throw Error($"state '{stateName}' has no substates");
                states.Add(new(stateString, notify, flags, substates.ToArray()));
            }
            return states.ToArray();
        }
        finally { BgParse.Com_EndParseSession(); }
    }

    void RetireZombieAnimStateDefs()
    {
        foreach (var definition in zombieAnimStateDefs) sl.SL_RemoveRefToString(definition.Name);
        foreach (ushort value in zombieAnimStateStrings) sl.SL_RemoveRefToString(value);
        zombieAnimStateDefs.Clear();
        zombieAiAnimDefs.Clear();
        zombieAnimStateStrings.Clear();
    }
}
