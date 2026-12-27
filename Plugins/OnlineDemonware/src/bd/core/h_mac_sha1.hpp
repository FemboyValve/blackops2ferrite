// bdHMacSHA1 (chunk C1): HMAC-SHA1 (libtomcrypt hmac_*; 20 byte MAC).
#pragma once

#include "bd/core/h_mac.hpp"

#include <memory>

namespace online_demonware::bd
{
class HMacSHA1 : public HMac
{
public:
    HMacSHA1(const uchar* key, uint key_size);
    ~HMacSHA1() override;
    bool process(const uchar* data, uint length) override;
    bool get_data(uchar* destination, uint* length) override;

private:
    struct State;
    std::unique_ptr<State> m_state;
};
} // namespace online_demonware::bd
