// bdAntiCheatChallenge (chunk C4; recomp bdLobby/bdLobby_bdAntiCheatChallenge.cpp: 00941ff0 ctor, 00942010 copy ctor, 00942080 dtor,
// 009420c0 deserialize). One server challenge. Wire (typed): u16 functionID, u64 challengeID, u16 parameter count, then the parameters
// (blobs). Demonware sends no challenges today; the class is ported so answer_challenges can respond if it ever does (owner decision).
#pragma once

#include "bd/core/byte_buffer.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"
#include "bd/lobby/anti_cheat_challenge_param.hpp"

#include <vector>

namespace online_demonware::bd
{
class AntiCheatChallenge
{
public:
    AntiCheatChallenge() = default;
    AntiCheatChallenge(const AntiCheatChallenge&) = default;
    AntiCheatChallenge& operator=(const AntiCheatChallenge&) = default;
    virtual ~AntiCheatChallenge() = default;

    // Reads functionID, challengeID, count and the parameters. False as soon as a read fails (the parameters read so far are kept).
    bool deserialize(Reference<ByteBuffer> buffer);

    ushort m_functionID = 0;
    ulong64 m_challengeID = 0;
    std::vector<AntiCheatChallengeParam> m_parameters;
};
} // namespace online_demonware::bd
