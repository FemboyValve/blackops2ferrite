// bdHeartbeatAckChunk (recomp bdConnection_bdHeartbeatAckChunk.cpp 009cf040; shared bodies 009cf0a0 / 009cf170).
#include "bd/connection/heartbeat_ack_chunk.hpp"

namespace online_demonware::bd
{
uint HeartbeatAckChunk::serialize(uchar* data, uint size) const { return serialize_flags_only(data, size, m_flags); }

bool HeartbeatAckChunk::deserialize(const uchar* data, uint size, uint* offset) { return deserialize_flags_only(data, size, offset, &m_flags); }
} // namespace online_demonware::bd
