// bdAntiCheatChallengeParam (chunk C4; recomp bdLobby/bdLobby_bdAntiCheatChallengeParam.cpp: 00942230 ctor, 00942250 copy ctor, 00942290 dtor,
// 00942310 deserialize, 009422b0 operator=). One opaque parameter of a challenge: a blob (wire: typed blob). The recomp's bdMemory block
// is a std::vector here.
#pragma once

#include "bd/core/byte_buffer.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"

#include <vector>

namespace online_demonware::bd
{
class AntiCheatChallengeParam
{
public:
    AntiCheatChallengeParam() = default;
    AntiCheatChallengeParam(const AntiCheatChallengeParam&) = default;
    AntiCheatChallengeParam& operator=(const AntiCheatChallengeParam&) = default;
    virtual ~AntiCheatChallengeParam() = default;

    // Replaces the parameter by the next blob of the buffer (readAndAllocateBlob). False on a mistyped/short buffer.
    bool deserialize(Reference<ByteBuffer> buffer);

    const uchar* get_data() const { return m_data.data(); }
    uint get_size() const { return static_cast<uint>(m_data.size()); }
    void set_data(const void* data, uint size);

private:
    std::vector<uchar> m_data;
};
} // namespace online_demonware::bd
