// bdDTLSCookieAck (chunk C2, recomp bdSocket_bdDTLSCookieAck.cpp: 00957710 default ctor, 00957780 (vtag, key, secID) ctor, 00957770 dtor,
// 00957870 deserialize, 009578e0 getSecID, 00957800 serialize). Server -> client: wire = header (type 4) | the server's ECC public key (100 bytes) |
// security id (8).
#pragma once

#include "bd/core/ecc_key.hpp"
#include "bd/core/security_id.hpp"
#include "bd/dtls/dtls_header.hpp"

namespace online_demonware::bd
{
class DTLSCookieAck : public DTLSHeader
{
public:
    static constexpr uint kSerializedSize = DTLSHeader::kSerializedSize + ECCKey::kExportedSize + 8;

    DTLSCookieAck();
    // `key` = the 100 exported public key bytes.
    DTLSCookieAck(ushort vtag, const uchar* key, const SecurityID& sec_id);
    ~DTLSCookieAck() override = default;

    SecurityID get_sec_id() const { return m_secID; }
    const uchar* get_ecc_key() const { return m_ECCKey; }

    bool serialize(void* data, uint size, uint offset, uint* new_offset) const override;
    bool deserialize(const void* data, uint size, uint offset, uint* new_offset) override;

private:
    uchar m_ECCKey[ECCKey::kExportedSize];
    SecurityID m_secID;
};
} // namespace online_demonware::bd
