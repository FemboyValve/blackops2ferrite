// bdCypher3Des (chunk C1): 3DES-CBC (libtomcrypt "3des", 24 byte key, 8 byte block/IV).
#pragma once

#include "bd/core/cypher.hpp"

#include <memory>

namespace online_demonware::bd
{
class Cypher3Des : public Cypher
{
public:
    Cypher3Des();
    ~Cypher3Des() override;
    bool init(const uchar* key, uint key_size) override;
    bool encrypt(const uchar* iv, const uchar* plain, uchar* cipher, uint size) override;
    bool decrypt(const uchar* iv, const uchar* cipher, uchar* plain, uint size) override;

private:
    struct State;
    std::unique_ptr<State> m_state;
};
} // namespace online_demonware::bd
