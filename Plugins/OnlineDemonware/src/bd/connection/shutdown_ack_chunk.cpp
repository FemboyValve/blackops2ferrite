// bdShutdownAckChunk (recomp bdConnection_bdShutdownAckChunk.cpp 009cf210).
#include "bd/connection/shutdown_ack_chunk.hpp"

namespace online_demonware::bd
{
uint ShutdownAckChunk::serialize(uchar* data, uint size) const { return serialize_flags_only(data, size, m_flags); }

bool ShutdownAckChunk::deserialize(const uchar* data, uint size, uint* offset) { return deserialize_flags_only(data, size, offset, &m_flags); }
} // namespace online_demonware::bd
