// bdDTLSCookieEcho (chunk C2, recomp bdSocket_bdDTLSCookieEcho.cpp: 00958250 default ctor, 009585c0 (vtag, cookie, localCommonAddr, ECCKey) ctor,
// 009582e0 dtor, 009583f0 deserialize, 00948610 getCa, 009584b0 getECCKey, 009584a0 getSecID, 00958340 serialize; 009584f0 the embedded InitAck copy).
//
// Client -> server: echoes the stateless cookie (the server's DTLSInitAck, unchanged) together with the client's common address (37 bytes), the
// security id and its public ECC key (100 bytes, exported libtomcrypt form). Wire: header (type 3) | DTLSInitAck (38) | common address (37) |
// security id (8) | ECC public key (100).
// The recomp's [dtlstx] key diagnostic is not ported (recomp-only).
#pragma once

#include "bd/core/common_addr.hpp"
#include "bd/core/ecc_key.hpp"
#include "bd/dtls/dtls_init_ack.hpp"

namespace online_demonware::bd
{
class DTLSCookieEcho : public DTLSHeader
{
public:
    static constexpr uint kSerializedSize = DTLSHeader::kSerializedSize + DTLSInitAck::kSerializedSize + CommonAddr::kSerializedSize + 8 + ECCKey::kExportedSize;

    DTLSCookieEcho();
    // `cookie` is copied (embedded); the local common address and the key are serialized into the packet fields.
    DTLSCookieEcho(ushort vtag, const DTLSInitAck& cookie, const Reference<CommonAddr>& local_common_addr, ECCKey* ecc_key);
    ~DTLSCookieEcho() override = default;

    const DTLSInitAck& get_cookie() const { return m_cookie; }
    const uchar* get_ca() const { return m_ca; }
    const uchar* get_sec_id() const { return m_secID; }
    const uchar* get_ecc_key() const { return m_ECCKey; }

    bool serialize(void* data, uint size, uint offset, uint* new_offset) const override;
    bool deserialize(const void* data, uint size, uint offset, uint* new_offset) override;

private:
    DTLSInitAck m_cookie;
    uchar m_ca[CommonAddr::kSerializedSize];
    uchar m_secID[8];
    uchar m_ECCKey[ECCKey::kExportedSize];
};
} // namespace online_demonware::bd
