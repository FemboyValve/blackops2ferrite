// bdDTLSError (recomp bdSocket_bdDTLSError.cpp: 009581c0 deserialize, 00958140 serialize).
// The recomp's deserialize defaulted the error type to 0xff when the header read failed; the port keeps that (an unknown type is "unrecognized").
#include "bd/dtls/dtls_error.hpp"

#include "bd/core/byte_packer.hpp"

namespace online_demonware::bd
{
bool DTLSError::serialize(void* data, uint size, uint offset, uint* new_offset) const
{
    *new_offset = offset;
    const uchar etype = static_cast<uchar>(m_etype);
    if (DTLSHeader::serialize(data, size, offset, new_offset) && BytePacker::append_buffer(data, size, *new_offset, new_offset, &etype, 1) &&
        BytePacker::append_buffer(data, size, *new_offset, new_offset, m_secID.ab, 8))
    {
        return true;
    }
    *new_offset = offset;
    return false;
}

bool DTLSError::deserialize(const void* data, uint size, uint offset, uint* new_offset)
{
    *new_offset = offset;
    uchar etype = 0xff;
    bool ok = DTLSHeader::deserialize(data, size, offset, new_offset) && BytePacker::remove_buffer(data, size, *new_offset, new_offset, &etype, 1);
    m_etype = static_cast<DTLSErrorType>(ok ? etype : 0xff);
    if (ok && BytePacker::remove_buffer(data, size, *new_offset, new_offset, m_secID.ab, 8)) return true;
    *new_offset = offset;
    return false;
}
} // namespace online_demonware::bd
