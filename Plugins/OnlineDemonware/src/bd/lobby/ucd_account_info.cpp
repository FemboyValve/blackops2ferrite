// bdUCDAccountInfo. Recomp: bdLobby/bdLobby_bdUCDAccountInfo.cpp (0093b620 ctor, 0093b6f0 serialize, 0093b870 deserialize).
#include "bd/lobby/ucd_account_info.hpp"

#include "bd/core/crypto_utils.hpp"
#include "bd/core/memory.hpp"
#include "bd/platform/platform_log.hpp"

#include <cstring>

namespace online_demonware::bd
{
UCDAccountInfo::UCDAccountInfo()
{
    std::memset(m_accountName, 0, sizeof(m_accountName));
    std::memset(m_firstName, 0, sizeof(m_firstName));
    std::memset(m_lastName, 0, sizeof(m_lastName));
    std::memset(m_emailAddress, 0, sizeof(m_emailAddress));
    std::memset(m_dateOfBirth, 0, sizeof(m_dateOfBirth));
    std::memset(m_countryCode, 0, sizeof(m_countryCode));
    std::memset(m_zipCode, 0, sizeof(m_zipCode));
    std::memset(m_aesKey, 0, sizeof(m_aesKey));
}

bool UCDAccountInfo::deserialize(Reference<ByteBuffer> buffer)
{
    uchar iv[16] = {};
    uint iv_size = sizeof(iv);
    uchar* cipher = nullptr;
    uint cipher_size = 0;
    bool ok = buffer->read_blob(iv, &iv_size) && buffer->read_and_allocate_blob(&cipher, &cipher_size);
    bool parsed = false;
    if (ok)
    {
        if (cipher_size == 0 || !CryptoUtils::decrypt_aes(m_aesKey, iv, cipher, cipher, cipher_size))
        {
            BD_LOG(LogType::Error, "err/", "bdUCDAccountInfo", "Payload size error - Decryption failed");
        }
        else
        {
            const uchar padding = cipher[cipher_size - 1];
            if (padding > 0x10 || padding > cipher_size)
            {
                BD_LOG(LogType::Error, "err/", "bdUCDAccountInfo", "Error decrypting the padding of the bdUCDAccountInfo response");
            }
            else
            {
                Reference<ByteBuffer> plain = make_reference<ByteBuffer>(cipher, cipher_size - padding, true);
                parsed = plain->read_uint64(&m_ucdID) && plain->read_string(m_accountName, sizeof(m_accountName)) &&
                         plain->read_string(m_firstName, sizeof(m_firstName)) && plain->read_string(m_lastName, sizeof(m_lastName)) &&
                         plain->read_string(m_emailAddress, sizeof(m_emailAddress)) && plain->read_bool(&m_marketingOptIn) &&
                         plain->read_string(m_dateOfBirth, sizeof(m_dateOfBirth)) && plain->read_string(m_countryCode, sizeof(m_countryCode)) &&
                         plain->read_string(m_zipCode, sizeof(m_zipCode));
            }
        }
    }
    if (cipher != nullptr) Memory::deallocate(cipher);
    if (!parsed) BD_LOG(LogType::Error, "err/", "bdUCDAccountInfo", "Deserialization failed");
    return parsed;
}

bool UCDAccountInfo::serialize(ByteBuffer* buffer) const
{
    return buffer->write_uint64(m_ucdID) && buffer->write_string(m_accountName, sizeof(m_accountName)) &&
           buffer->write_string(m_firstName, sizeof(m_firstName)) && buffer->write_string(m_lastName, sizeof(m_lastName)) &&
           buffer->write_string(m_emailAddress, sizeof(m_emailAddress)) && buffer->write_bool(m_marketingOptIn) &&
           buffer->write_string(m_dateOfBirth, sizeof(m_dateOfBirth)) && buffer->write_string(m_countryCode, sizeof(m_countryCode)) &&
           buffer->write_string(m_zipCode, sizeof(m_zipCode));
}
} // namespace online_demonware::bd
