// bdShutdownCompleteChunk (recomp bdConnection_bdShutdownCompleteChunk.cpp 009cf270).
#include "bd/connection/shutdown_complete_chunk.hpp"

namespace online_demonware::bd
{
uint ShutdownCompleteChunk::serialize(uchar* data, uint size) const { return serialize_flags_only(data, size, m_flags); }

bool ShutdownCompleteChunk::deserialize(const uchar* data, uint size, uint* offset) { return deserialize_flags_only(data, size, offset, &m_flags); }
} // namespace online_demonware::bd
