// bdStatsInfo / bdStatsInfoEx. Recomp: bdLobby/bdLobby_bdStatsInfo.cpp. No task is started here (RemoteTaskDispatcher rows: stats.cpp).
#include "bd/lobby/stats_info.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
bool StatsInfo::deserialize(Reference<ByteBuffer> buffer)
{
    if (buffer->read_uint64(&m_entityID) && buffer->read_int64(&m_rating) && buffer->read_uint64(&m_rank) &&
        buffer->read_string(m_entityName, 0x40) && buffer->read_uint32(&m_secondsSinceUpdate))
        return true;
    BD_LOG(LogType::Error, "err/", "statsInfo", "Deserialization failed");
    return false;
}

void StatsInfo::serialize(ByteBuffer* buffer) const
{
    buffer->write_uint32(m_leaderboardID);
    buffer->write_uint64(m_entityID);
    buffer->write_ubyte8(static_cast<uchar>(m_writeType));
    buffer->write_int64(m_rating);
}

bool StatsInfoEx::deserialize(Reference<ByteBuffer> buffer)
{
    if (m_statsInfo == nullptr) return false;
    if (!buffer->read_uint32(&m_leaderboardID) || !buffer->read_uint32(&m_error)) return false;
    if (m_error != 0) return buffer->read_uint64(&m_entityID);
    m_statsInfo->m_leaderboardID = m_leaderboardID;
    const bool ok = m_statsInfo->deserialize(buffer);
    if (ok) m_entityID = m_statsInfo->m_entityID;
    return ok;
}
} // namespace online_demonware::bd
