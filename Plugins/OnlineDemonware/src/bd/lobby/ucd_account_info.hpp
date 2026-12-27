// bdUCDAccountInfo (chunk C5b; recomp bdLobby/bdLobby_bdUCDAccountInfo.cpp: 0093b620 ctor, 0093b6f0 serialize, 0093b7a0 sizeOf, 0093b870 deserialize).
//
// A publisher account record. Wire of the REPLY (typed): blob iv (16 bytes), blob ciphertext (allocated); the ciphertext is AES-CBC decrypted in place with
// the 24 byte key `m_aesKey` (set by the caller before the read, never embedded), the last plaintext byte is the padding length (<= 16), and the rest is a
// typed buffer: u64 ucdID, string accountName (0x100), string firstName (0x100), string lastName (0x100), string emailAddress (0x80), bool marketingOptIn,
// string dateOfBirth (0xc), string countryCode (4), string zipCode (0x40). The plain `serialize` is the same field list (the upload of an account update:
// a refused write).
// Errors logged (error): "Payload size error - Decryption failed" (the decryption failed), "Error decrypting the padding of the bdUCDAccountInfo
// response" (padding byte > 16), "Deserialization failed" (any failure).
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class UCDAccountInfo : public TaskResult
{
public:
    UCDAccountInfo();

    bool deserialize(Reference<ByteBuffer> buffer) override;
    uint size_of() const override { return static_cast<uint>(sizeof(UCDAccountInfo)); }
    bool serialize(ByteBuffer* buffer) const;

    ulong64 m_ucdID = 0;
    char m_accountName[0x100];
    char m_firstName[0x100];
    char m_lastName[0x100];
    char m_emailAddress[0x80];
    bool m_marketingOptIn = false;
    char m_dateOfBirth[12];
    char m_countryCode[4];
    char m_zipCode[0x40];
    uchar m_aesKey[24];
};
} // namespace online_demonware::bd
