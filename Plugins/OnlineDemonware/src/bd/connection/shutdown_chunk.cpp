// bdShutdownChunk (recomp bdConnection_bdShutdownChunk.cpp 009cf110, shared deserialize 009cf170).
#include "bd/connection/shutdown_chunk.hpp"

namespace online_demonware::bd
{
uint ShutdownChunk::serialize(uchar* data, uint size) const { return serialize_flags_only(data, size, m_flags); }

bool ShutdownChunk::deserialize(const uchar* data, uint size, uint* offset) { return deserialize_flags_only(data, size, offset, &m_flags); }
} // namespace online_demonware::bd
