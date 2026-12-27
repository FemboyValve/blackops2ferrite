// bdCookieAckChunk (recomp bdConnection_bdCookieAckChunk.cpp 009ceee0 / 009cef40; serialize 009cf0a0).
#include "bd/connection/cookie_ack_chunk.hpp"

namespace online_demonware::bd
{
uint CookieAckChunk::serialize(uchar* data, uint size) const { return serialize_flags_only(data, size, m_flags); }

bool CookieAckChunk::deserialize(const uchar* data, uint size, uint* offset) { return deserialize_flags_only(data, size, offset, &m_flags); }
} // namespace online_demonware::bd
