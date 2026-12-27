// bdUCDPublicKeyInfo (chunk C5b; recomp bdLobby/bdLobby_bdUCDPublicKeyInfo.cpp: 009418b0 dtor, 009418c0 sizeOf (0x94 on x86), 00941900 deserialize).
//
// The result row of the UCD "get public key" reply. Wire (typed): blob publicKey (capacity 0x8c, set before the read). A successful read hands the key to
// the requesting UCD service (UCD::set_public_key) and returns that call's result; a missing service fails. A short read logs "Key Deserialization
// failed" (error).
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class UCD;

class UCDPublicKeyInfo : public TaskResult
{
public:
    static constexpr uint kPublicKeyCapacity = 0x8c;

    bool deserialize(Reference<ByteBuffer> buffer) override;
    uint size_of() const override { return static_cast<uint>(sizeof(UCDPublicKeyInfo)); }

    UCD* m_requestingUCDService = nullptr;
    uchar m_publicKey[kPublicKeyCapacity] = {};
};
} // namespace online_demonware::bd
