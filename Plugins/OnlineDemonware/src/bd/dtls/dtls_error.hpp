// bdDTLSError (chunk C2, recomp bdSocket_bdDTLSError.cpp: 00958000 default ctor, 00958060 (vtag, etype, secID) ctor, 009580d0 dtor, 009581c0 deserialize,
// 009580f0 getSecID, 00958140 serialize). Wire (15 bytes): header (type 5) | error type (1) | security id (8).
#pragma once

#include "bd/core/security_id.hpp"
#include "bd/dtls/dtls_header.hpp"

namespace online_demonware::bd
{
class DTLSError : public DTLSHeader
{
public:
    DTLSError() : m_etype(DTLSErrorType::InvalidState) {}
    DTLSError(ushort vtag, DTLSErrorType etype, const SecurityID& sec_id) : DTLSHeader(DTLSPacketType::Error, vtag, 0), m_etype(etype), m_secID(sec_id) {}
    ~DTLSError() override = default;

    DTLSErrorType get_error_type() const { return m_etype; }
    SecurityID get_sec_id() const { return m_secID; }

    bool serialize(void* data, uint size, uint offset, uint* new_offset) const override;
    bool deserialize(const void* data, uint size, uint offset, uint* new_offset) override;

private:
    DTLSErrorType m_etype;
    SecurityID m_secID;
};
} // namespace online_demonware::bd
