using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// The server game's globals as retail lays them out: level (level_locals_t, t6mp 02366b80, 0xa000 bytes), g_entities
// (gentity_t[1024], t6mp 021ef7c0, 0x31c each) and g_clients (gclient_t[18], t6mp 02370ba0, 0x57f8 each). The addresses
// are t6mp's (G_InitGame 006a21a0: memset(0x2366b80, 0, 0xa000), memset(0x21ef7c0, 0, 0xc7000), memset(0x2370ba0, 0,
// 0x62f70), level.gentities = 0x21ef7c0, level.clients = 0x2370ba0, the g_entities[i].client loop 006a2691 with stride
// 0x31c / 0x57f8). Pointer members (gentity_t.client, level.gentities, ...) hold these addresses, so the script field
// accessors (GScr_GetGenericField / Scr_GetGenericField) read the same bytes at the same offsets as retail.
//
// Offsets: GameLayout.g.cs (generated from the PDB-exact header, the dedicated server's build). gentity_t and
// level_locals_t are identical in t6mp (the entity field table 00c76de0 carries the server's offsets; level.time
// 02367318 = +0x798, level.currentEntityThink 02367dc8 = +0x1248, level.scriptPrintChannel 02369674 = +0x2af4 in t6mp
// G_InitGame). gclient_t differs: t6mp's is 0x57f8 bytes against the server's 0x5808 (see GC below).
// ============================================================================

internal sealed class T6GameMemory : IDisposable
{
    public const uint LevelAddress = 0x02366b80;
    public const uint EntitiesAddress = 0x021ef7c0;
    public const uint ClientsAddress = 0x02370ba0;
    /// <summary>level_bgs.clientinfo[0] (0x808 each, MAX_CLIENTS of them).</summary>
    public const uint ClientInfoAddress = 0x0234b808;
    /// <summary>g_sentients[72] (0x8c each): level.sentients points here (G_InitGame 006a2653).</summary>
    public const uint SentientsAddress = 0x0235e758;
    /// <summary>level.bots[18] (0x510 each, 0x5b20 bytes at 02360ec8): G_InitGame 006a266f sets level.bots to it,
    /// G_InitBots 0058ea70 clears it and calls Path_Clear 00413aa0 on each record+0xb8.</summary>
    public const uint BotsAddress = 0x02360ec8;
    public const int BOTS_SIZE = 18 * 0x510;

    /// <summary>Scratch the spectator code works in (the retail frames' 0x2a08-byte playerState and 0x120-byte clientState locals,
    /// plus a time slot): not a t6mp global, a reserved range outside the image.</summary>
    public const uint SpectatorScratchAddress = 0x7ff00000;
    public const int SPECTATOR_SCRATCH_SIZE = 0x3000;

    public const int LEVEL_SIZE = 0xa000;
    public const int MAX_GENTITIES = 1024;
    public const int GENTITY_SIZE = 0x31c;
    public const int MAX_CLIENTS = 18;
    public const int GCLIENT_SIZE = 0x57f8;

    /// <summary>ENTITYNUM_NONE (0x3ff) and ENTITYNUM_WORLD (0x3fe).</summary>
    public const int ENTITYNUM_NONE = 0x3ff, ENTITYNUM_WORLD = 0x3fe;

    /// <summary>The game's own 32-bit address space: its globals at their t6mp addresses (the zone database's space
    /// covers the same range with zone blocks, so the two cannot share). A pointer the game will hold to a zone
    /// asset (gameWorldMp's pathnodes, XModels) is a zone address read through the database, never through this space.</summary>
    public readonly XMemory Space;
    readonly List<uint> mapped_ = [];
    readonly Dictionary<uint, int> mappedSizes_ = [];

    public T6GameMemory()
    {
        Space = new XMemory();
        MapGlobal(LevelAddress, LEVEL_SIZE, "level (level_locals_t)");
        MapGlobal(PhysicsSphereCountAddress, 4, "gNumPhysExplosionSpheres");
        MapGlobal(DudEntityAddress, GENTITY_SIZE, "gDudEntity");
        MapGlobal(EntitiesAddress, MAX_GENTITIES * GENTITY_SIZE, "g_entities");
        MapGlobal(ClientsAddress, MAX_CLIENTS * GCLIENT_SIZE, "g_clients");
        MapGlobal(ClientInfoAddress, MAX_CLIENTS * 0x808, "level_bgs.clientinfo");
        MapGlobal(SentientsAddress, 0x48 * 0x8c, "g_sentients");
        MapGlobal(BotsAddress, BOTS_SIZE, "level.bots[18]");
        MapGlobal(SpectatorScratchAddress, SPECTATOR_SCRATCH_SIZE, "spectator scratch");
        MapGlobal(TagInfoAddress, MAX_GENTITIES * TagInfoSize, "entity link records (tagInfo_t)");
        MapGlobal(0x02bb81d0, 0x3460, "destructible enabled labels");
        MapGlobal(0x02bbb630, 0x40 * 0x70, "destructible instances");
        MapGlobal(0x02bcfab0, 0x12000, "destructible pieces pool");
        MapGlobal(0x02be1ab0, 0x10, "destructible pool handle / count / label count");
    }

    /// <summary>Maps a zero-filled server global at its t6mp address.</summary>
    // One game-owned record per entity; keeping the retail layout in mapped game memory also
    // makes link ownership part of the existing snapshot/restore lifecycle.
    internal const uint TagInfoAddress = 0x7fe00000;
    internal const uint PhysicsSphereCountAddress = 0x02370b94;
    internal const uint DudEntityAddress = 0x0247aae0;
    internal const int TagInfoSize = 0x74;

    public void MapGlobal(uint address, int size, string name)
    {
        Space.Map(address, (uint)size, "T6 server game: " + name);
        mapped_.Add(address);
        mappedSizes_[address] = size;
    }

    /// <summary>A copy of every mapped global's bytes (test isolation: <see cref="Restore"/> puts them back).</summary>
    public Dictionary<uint, byte[]> Snapshot()
    {
        var copy = new Dictionary<uint, byte[]>();
        foreach (var (address, size) in mappedSizes_)
            copy[address] = Space.Span(address, size).ToArray();
        return copy;
    }

    /// <summary>Restores a <see cref="Snapshot"/>; a global mapped since then (lazily mapped state) is zeroed.</summary>
    public void Restore(Dictionary<uint, byte[]> snapshot)
    {
        foreach (var (address, size) in mappedSizes_)
        {
            if (snapshot.TryGetValue(address, out byte[]? bytes))
                bytes.CopyTo(Space.Span(address, size));
            else
                Space.Span(address, size).Clear();
        }
    }

    public void Dispose()
    {
        foreach (uint a in mapped_)
            Space.Unmap(a);
        mapped_.Clear();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T R<T>(uint address) where T : unmanaged =>
        ref MemoryMarshal.AsRef<T>(Space.Span(address, Unsafe.SizeOf<T>()));

    public ref int I32(uint a) => ref R<int>(a);
    public ref uint U32(uint a) => ref R<uint>(a);
    public ref short I16(uint a) => ref R<short>(a);
    public ref ushort U16(uint a) => ref R<ushort>(a);
    public ref byte U8(uint a) => ref R<byte>(a);
    public ref float F32(uint a) => ref R<float>(a);

    public Span<byte> Bytes(uint address, int size) => Space.Span(address, size);

    public void Clear(uint address, int size) => Bytes(address, size).Clear();

    // ---- addresses ----

    public static uint Ent(int entnum) => EntitiesAddress + (uint)entnum * GENTITY_SIZE;
    public static uint Client(int clientNum) => ClientsAddress + (uint)clientNum * GCLIENT_SIZE;
    public static int EntNum(uint ent) => (int)((ent - EntitiesAddress) / GENTITY_SIZE);
    public static int ClientNum(uint client) => (int)((client - ClientsAddress) / GCLIENT_SIZE);
    public static uint Level(int offset) => LevelAddress + (uint)offset;
}

/// <summary>An untranscribed server game path reached: a loud trap naming the t6mp (or server) address.</summary>
internal sealed class T6GameTrap(uint address, string message) : Exception($"{message} (t6mp {address:x8})")
{
    public readonly uint Address = address;
}

/// <summary>Com_Error (t6mp 004ecfd0) raised by the server game: ERR_DROP ends the map (the host tears the game down).</summary>
internal sealed class T6ComError(int code, string text) : Exception(text)
{
    public readonly int Code = code;
    public readonly string Text = text;
}

/// <summary>gentity_t offsets (GameLayout.g.cs GL.gentity_t / entityState_s / entityShared_t; identical in t6mp).</summary>
internal static class GE
{
    // entityState_s s (+0)
    public const int s_number = GL.gentity_t.s + GL.entityState_s.number;
    public const int s_lerp = GL.gentity_t.s + GL.entityState_s.lerp;
    public const int s_eFlags = s_lerp + GL.LerpEntityState.eFlags;
    public const int s_pos = s_lerp + GL.LerpEntityState.pos;
    public const int s_apos = s_lerp + GL.LerpEntityState.apos;
    public const int s_eType = GL.gentity_t.s + GL.entityState_s.eType;
    public const int s_groundEntityNum = GL.gentity_t.s + GL.entityState_s.groundEntityNum;
    public const int s_clientNum = GL.gentity_t.s + GL.entityState_s.clientNum;
    public const int s_solid = GL.gentity_t.s + GL.entityState_s.solid;
    // entityShared_t r (+0xf8)
    public const int r_linked = GL.gentity_t.r + GL.entityShared_t.linked;
    public const int r_svFlags = GL.gentity_t.r + GL.entityShared_t.svFlags;
    public const int r_inuse = GL.gentity_t.r + GL.entityShared_t.inuse;
    public const int r_mins = GL.gentity_t.r + GL.entityShared_t.mins;
    public const int r_maxs = GL.gentity_t.r + GL.entityShared_t.maxs;
    public const int r_contents = GL.gentity_t.r + GL.entityShared_t.contents;
    public const int r_currentOrigin = GL.gentity_t.r + GL.entityShared_t.currentOrigin;
    public const int r_currentAngles = GL.gentity_t.r + GL.entityShared_t.currentAngles;
    public const int r_ownerNum = GL.gentity_t.r + GL.entityShared_t.ownerNum;
    // gentity_t
    public const int client = GL.gentity_t.client;
    public const int model = GL.gentity_t.model;
    public const int takedamage = GL.gentity_t.takedamage;
    public const int handler = GL.gentity_t.handler;
    public const int classname = GL.gentity_t.classname;
    public const int target = GL.gentity_t.target;
    public const int targetname = GL.gentity_t.targetname;
    public const int script_noteworthy = GL.gentity_t.script_noteworthy;
    public const int spawnflags = GL.gentity_t.spawnflags;
    public const int flags = GL.gentity_t.flags;
    public const int eventTime = GL.gentity_t.eventTime;
    public const int freeAfterEvent = GL.gentity_t.freeAfterEvent;
    public const int clipmask = GL.gentity_t.clipmask;
    public const int nextthink = GL.gentity_t.nextthink;
    public const int health = GL.gentity_t.health;
    public const int maxHealth = GL.gentity_t.maxHealth;
    public const int count = GL.gentity_t.count;
    public const int useCount = GL.gentity_t.useCount;
    public const int nextFree = GL.gentity_t.nextFree;
    public const int birthTime = GL.gentity_t.birthTime;
}

/// <summary>gclient_t offsets in t6mp. playerState_s ps (+0), lastPlayerPS (+0x2a08) and sess (+0x5410) through
/// sess.cmd (+0x542c) are at the header's offsets (the t6mp client_fields table 00c71c18: spectatorclient 0x5414,
/// killcamentity 0x5418, archivetime 0x5420, pers 0x5424 equal the server's). t6mp's usercmd_s is 0x3c bytes against
/// the server's 0x44 (sess.maxHealth: t6mp 0x54cc, server 0x54dc = sess + 0xcc; sess.psOffsetTime: t6mp 0x5610, server
/// 0x5620), so sess.oldcmd is 8 bytes earlier and every member from sess.localClient on 0x10 earlier.</summary>
internal static class GC
{
    /// <summary>
    /// t6mp usercmd_s (0x3c bytes) member offsets, derived from the server's layout (GL.usercmd_s) with the PC build's
    /// Wii U members removed (gunPitch, gunYaw, wiiumoteAimX / Y, wiiuControllerType: ClientThink_real reads them only
    /// for CLIENT_PLATFORM_WIIU) and the remaining members re-aligned. Pinned against t6mp: forwardmove / rightmove at
    /// +0x24 / +0x25 (ClientInactivityTimer 0069f22e / 0069f23b read client + 0x542c + 0x24), button_bits +4 (0043fabd),
    /// selectedLocation +0x34 / selectedYaw +0x36 (ClientThink_real 0043fb98 / 0043fc33), the size 0x3c (0043fcf4, 0xf dwords).
    /// </summary>
    public static class UserCmd
    {
        public const int Size = 0x3c;
        public const int serverTime = 0x00, button_bits = 0x04, angles = 0x0c, weapon = 0x18, offHandWeapon = 0x1c,
            lastWeaponAltModeSwitch = 0x20, forwardmove = 0x24, rightmove = 0x25, upmove = 0x26, pitchmove = 0x27,
            yawmove = 0x28, meleeChargeEnt = 0x2a, meleeChargeDist = 0x2c, field18 = 0x30, selectedLocation = 0x34,
            selectedYaw = 0x36, airburstMarkDistance = 0x38, lastInput = 0x3a;
    }

    public const int ps = GL.gclient_t.ps;
    public const int sess = GL.gclient_t.sess;
    public const int sess_sessionState = sess + GL.clientSession_t.sessionState;
    public const int sess_forceSpectatorClient = sess + GL.clientSession_t.forceSpectatorClient;
    public const int sess_killCamEntity = sess + GL.clientSession_t.killCamEntity;
    public const int sess_archiveTime = sess + GL.clientSession_t.archiveTime;
    public const int sess_scriptPersId = sess + GL.clientSession_t.scriptPersId;
    public const int sess_connected = sess + GL.clientSession_t.connected;
    public const int sess_cmd = sess + GL.clientSession_t.cmd;
    /// <summary>t6mp usercmd_s size (see the class summary).</summary>
    public const int USERCMD_SIZE = 0x3c;
    public const int sess_oldcmd = sess_cmd + USERCMD_SIZE;
    const int SessShift = -0x10;
    public const int sess_localClient = sess + GL.clientSession_t.localClient + SessShift;
    public const int sess_newnetname = sess + GL.clientSession_t.newnetname + SessShift;
    public const int sess_maxHealth = sess + GL.clientSession_t.maxHealth + SessShift;          // 0x54cc
    public const int sess_enterTime = sess + GL.clientSession_t.enterTime + SessShift;
    public const int sess_moveSpeedScaleMultiplier = sess + GL.clientSession_t.moveSpeedScaleMultiplier + SessShift;
    public const int sess_cs = sess + GL.clientSession_t.cs + SessShift;
    public const int sess_psOffsetTime = sess + GL.clientSession_t.psOffsetTime + SessShift;    // 0x5610
    /// <summary>Members after sess (spectatorClient on): the server's offsets - 0x10.</summary>
    public static int AfterSess(int serverOffset) => serverOffset + SessShift;

    static GC()
    {
        // Evidence pins (the t6mp client_fields table): a regeneration of GameLayout.g.cs that moved these is a loud error.
        if (sess_maxHealth != 0x54cc || sess_psOffsetTime != 0x5610 || sess_killCamEntity != 0x5418 || sess_scriptPersId != 0x5424)
            throw new InvalidOperationException("gclient_t t6mp offsets no longer match the client_fields table");
    }
}
