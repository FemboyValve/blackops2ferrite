// bdMatchMakingInfo + the retail MatchMakingInfo. Recomp: bdLobby/bdLobby_bdMatchMakingInfo.cpp and Misc/MatchMakingInfo.cpp (see the header).
// No task is started here; the RemoteTaskDispatcher-guarded matchmaking tasks live in match_making.cpp.
#include "bd/lobby/match_making_info.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
MatchMakingInfo::MatchMakingInfo()
    : m_hostAddrSize(0), m_gameType(0), m_maxPlayers(0), m_numPlayers(0)
{
    std::memset(m_hostAddr, 0, sizeof(m_hostAddr));
}

bool MatchMakingInfo::deserialize(Reference<ByteBuffer> buffer)
{
    uint length = kHostAddrCapacity;
    bool ok = buffer->read_blob(m_hostAddr, &length);
    m_hostAddrSize = length;
    length = 8;
    if (ok) ok = buffer->read_blob(m_sessionID.ab, &length);
    uint value = 0;
    if (ok) ok = buffer->read_uint32(&value);
    m_gameType = value;
    uint players = 0;
    if (ok) ok = buffer->read_uint32(&players);
    m_maxPlayers = players;
    if (ok) ok = buffer->read_uint32(&players);
    m_numPlayers = players;
    if (!ok) BD_LOG(LogType::Error, "err/", "match making info", "Deserialization failed");
    return ok;
}

void MatchMakingInfo::serialize(ByteBuffer* buffer) const
{
    const uint size = m_hostAddrSize < kHostAddrCapacity ? m_hostAddrSize : kHostAddrCapacity;
    buffer->write_blob(m_hostAddr, size);
    buffer->write_uint32(m_gameType);
    buffer->write_uint32(m_maxPlayers);
}

void MatchMakingInfo::set_host_addr(const Reference<CommonAddr>& local_common_addr)
{
    if (local_common_addr.is_null())
    {
        std::memset(m_hostAddr, 0, sizeof(m_hostAddr));
        m_hostAddrSize = 0;
        return;
    }
    local_common_addr->serialize(m_hostAddr);
    m_hostAddrSize = CommonAddr::kSerializedSize;
}

Reference<CommonAddr> MatchMakingInfo::get_host_addr_as_common_addr(const Reference<CommonAddr>& local_common_addr) const
{
    if (m_hostAddrSize != CommonAddr::kSerializedSize)
    {
        BD_LOG(LogType::Error, "err/", "match making info", "m_hostAddrSize != BD_COMMON_ADDR_SERIALIZED_SIZE, ");
        return Reference<CommonAddr>();
    }
    Reference<CommonAddr> address = make_reference<CommonAddr>();
    if (!address->deserialize(local_common_addr, m_hostAddr)) return Reference<CommonAddr>();
    if (local_common_addr.is_null()) BD_LOG(LogType::Warning, "warn/", "match making info", "localCommonAddr not set. ");
    return address;
}

RetailMatchMakingInfo::RetailMatchMakingInfo()
    : m_GAME_SECURITY_ID(0), m_SERVER_TYPE(kServerTypeDefault), m_SHOW_IN_MATCHMAKING(0), m_NETCODE_VERSION(kNetcodeVersionDefault), m_MAP_PACKS(0),
      m_PLAYLIST_VERSION(0), m_PLAYLIST_NUMBER(0), m_IS_EMPTY(0), m_TEAM_SIZE_MAX(0), m_SKILL(0.0f), m_GEO_1(0), m_GEO_2(0), m_GEO_3(0), m_GEO_4(0),
      m_dirty(0), m_active(0), m_timeSinceLastUpdate(0), m_recreateSession(0)
{
    std::memset(m_GAME_SECURITY_KEY, 0, sizeof(m_GAME_SECURITY_KEY));
}

bool RetailMatchMakingInfo::deserialize(Reference<ByteBuffer> buffer)
{
    if (!MatchMakingInfo::deserialize(buffer)) return false;
    uint key_length = 0x10;
    return buffer->read_uint64(&m_GAME_SECURITY_ID) && buffer->read_blob(m_GAME_SECURITY_KEY, &key_length) && buffer->read_int32(&m_SERVER_TYPE) &&
           buffer->read_int32(&m_SHOW_IN_MATCHMAKING) && buffer->read_int32(&m_NETCODE_VERSION) && buffer->read_int32(&m_MAP_PACKS) &&
           buffer->read_int32(&m_PLAYLIST_VERSION) && buffer->read_int32(&m_PLAYLIST_NUMBER) && buffer->read_int32(&m_IS_EMPTY) &&
           buffer->read_int32(&m_TEAM_SIZE_MAX) && buffer->read_float32(&m_SKILL) && buffer->read_int32(&m_GEO_1) && buffer->read_int32(&m_GEO_2) &&
           buffer->read_int32(&m_GEO_3) && buffer->read_int32(&m_GEO_4);
}

void RetailMatchMakingInfo::serialize(ByteBuffer* buffer) const
{
    MatchMakingInfo::serialize(buffer);
    buffer->write_uint64(m_GAME_SECURITY_ID);
    buffer->write_blob(m_GAME_SECURITY_KEY, 0x10);
    buffer->write_int32(m_SERVER_TYPE);
    buffer->write_int32(m_SHOW_IN_MATCHMAKING);
    buffer->write_int32(m_NETCODE_VERSION);
    buffer->write_int32(m_MAP_PACKS);
    buffer->write_int32(m_PLAYLIST_VERSION);
    buffer->write_int32(m_PLAYLIST_NUMBER);
    buffer->write_int32(m_IS_EMPTY);
    buffer->write_int32(m_TEAM_SIZE_MAX);
    buffer->write_float32(m_SKILL);
    buffer->write_int32(m_GEO_1);
    buffer->write_int32(m_GEO_2);
    buffer->write_int32(m_GEO_3);
    buffer->write_int32(m_GEO_4);
}
} // namespace online_demonware::bd
