// bdMatchMakingInfo (chunk C5a; recomp bdLobby/bdLobby_bdMatchMakingInfo.cpp: 00929770 ctor, 009297f0 dtor, 00929a80 deserialize, 00929930
// getHostAddrAsCommonAddr, 00929800 serialize, 00929880 setHostAddr) and the retail title class that extends it (recomp Misc/MatchMakingInfo.cpp:
// 00536f20 ctor, 00537130 deserialize, 00537010 serialize, 00537300 sizeOf = 0x180): RetailMatchMakingInfo. The retail class is the row type of the
// public matchmaking search (findSessions results) and of createSession; it is ported here (not in dw/) because the search result path depends on it.
//
// Wire (typed byte buffer, byte exact):
//   base serialize   : blob hostAddr[hostAddrSize] ; u32 gameType ; u32 maxPlayers                      (createSession / updateSessionPlayers)
//   base deserialize : blob hostAddr (<= 255) ; blob sessionID (8) ; u32 gameType ; u32 maxPlayers ; u32 numPlayers   (search result row start)
//   retail extension : u64 GAME_SECURITY_ID ; blob GAME_SECURITY_KEY (16) ; i32 SERVER_TYPE, SHOW_IN_MATCHMAKING, NETCODE_VERSION, MAP_PACKS,
//                      PLAYLIST_VERSION, PLAYLIST_NUMBER, IS_EMPTY, TEAM_SIZE_MAX ; f32 SKILL ; i32 GEO_1 .. GEO_4
// The host address is the 37 byte serialized bdCommonAddr (m_hostAddrSize == 0x25) of the session host.
//
// x64 notes: the retail struct stride (0x180) is not the x64 sizeof; size_of() (the stride of a result ARRAY, see TaskResult) is sizeof(this class) and
// serialized_capacity() is the retail sizeOf() the buffer capacity of createSession / updateSessionPlayers is computed from. The PS3/Xenon byte swap of
// the 64 bit session id (retail serialize, platform check) is not ported: this client is a PC client. HARDENING (not retail): serialize clamps
// m_hostAddrSize to the 255 byte array, because deserialize keeps the (untrusted) wire size even when the blob did not fit.
#pragma once

#include "bd/core/common_addr.hpp"
#include "bd/core/security_id.hpp"
#include "bd/lobby/task_result.hpp"

#include <cstring>

namespace online_demonware::bd
{
class MatchMakingInfo : public TaskResult
{
public:
    static constexpr uint kHostAddrCapacity = 0xff;
    static constexpr uint kBaseSerializedCapacity = 0x11c; // bdMatchMakingInfo's retail object size (the retail class begins at 0x11c)

    MatchMakingInfo();
    bool deserialize(Reference<ByteBuffer> buffer) override;
    uint size_of() const override { return static_cast<uint>(sizeof(MatchMakingInfo)); }
    // Retail vtable slot 3 (writes the createSession / updateSessionPlayers form).
    virtual void serialize(ByteBuffer* buffer) const;
    // Retail vtable slot 2 sizeOf(): the object size the matchmaking buffer capacities are derived from.
    virtual uint serialized_capacity() const { return kBaseSerializedCapacity; }
    // The retail title class keeps a "dirty" flag (m_dirty, retail +0x170) that dwUpdateSession clears after a successful update start; the base has none.
    virtual void clear_dirty() {}

    // setHostAddr: a null address clears the field (size 0); otherwise the 37 serialized bytes are stored (size 0x25).
    void set_host_addr(const Reference<CommonAddr>& local_common_addr);
    // getHostAddrAsCommonAddr (see the recomp client search path): null unless m_hostAddrSize == 37 (an error is logged); `local_common_addr` is the
    // local node's address (loopback detection, may be null: a warning is logged and the address is still returned).
    Reference<CommonAddr> get_host_addr_as_common_addr(const Reference<CommonAddr>& local_common_addr) const;

    uchar m_hostAddr[kHostAddrCapacity];
    uint m_hostAddrSize;
    SecurityID m_sessionID;
    uint m_gameType;
    uint m_maxPlayers;
    uint m_numPlayers;
};

class RetailMatchMakingInfo : public MatchMakingInfo
{
public:
    static constexpr uint kRetailSizeOf = 0x180;
    static constexpr int kNetcodeVersionDefault = 0x82b;
    static constexpr int kServerTypeDefault = 2000; // retail: 2000, or 1001 while a session mode flag of the title is set (title state, caller's choice)

    RetailMatchMakingInfo();
    bool deserialize(Reference<ByteBuffer> buffer) override;
    uint size_of() const override { return static_cast<uint>(sizeof(RetailMatchMakingInfo)); }
    void serialize(ByteBuffer* buffer) const override;
    uint serialized_capacity() const override { return kRetailSizeOf; }
    void clear_dirty() override { m_dirty = 0; }

    ulong64 m_GAME_SECURITY_ID;
    uchar m_GAME_SECURITY_KEY[17];
    int m_SERVER_TYPE;
    int m_SHOW_IN_MATCHMAKING;
    int m_NETCODE_VERSION;
    int m_MAP_PACKS;
    int m_PLAYLIST_VERSION;
    int m_PLAYLIST_NUMBER;
    int m_IS_EMPTY;
    int m_TEAM_SIZE_MAX;
    float m_SKILL;
    int m_GEO_1;
    int m_GEO_2;
    int m_GEO_3;
    int m_GEO_4;
    int m_dirty;
    int m_active;
    int m_timeSinceLastUpdate;
    int m_recreateSession;
};
} // namespace online_demonware::bd
