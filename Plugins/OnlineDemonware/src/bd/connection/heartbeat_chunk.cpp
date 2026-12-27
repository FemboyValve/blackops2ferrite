// bdHeartbeatChunk (recomp bdConnection_bdHeartbeatChunk.cpp 009cefe0).
#include "bd/connection/heartbeat_chunk.hpp"

namespace online_demonware::bd
{
uint HeartbeatChunk::serialize(uchar* data, uint size) const { return serialize_flags_only(data, size, m_flags); }

bool HeartbeatChunk::deserialize(const uchar* data, uint size, uint* offset) { return deserialize_flags_only(data, size, offset, &m_flags); }
} // namespace online_demonware::bd
