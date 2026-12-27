// bdAntiCheatChallenges (chunk C4; recomp bdLobby/bdLobby_bdAntiCheatChallenges.cpp: 0093ad80 ctor, 0093afb0 dtor, 0093ae30 deserialize,
// 0093af90 getChallengeByIndex, 0093ae20 getNumChallenges). The challenge list of a push message (lobby push type 0x13). Wire (typed): u16
// count, then the challenges.
// RECOVERY FIX (retail 009e6a10 case 19): the push handler passes the list to onChallengesReceived by bdReference (the recomp passed a raw
// pointer and lost the user id).
#pragma once

#include "bd/core/referencable.hpp"
#include "bd/lobby/anti_cheat_challenge.hpp"

#include <vector>

namespace online_demonware::bd
{
class AntiCheatChallenges : public Referencable
{
public:
    AntiCheatChallenges() = default;
    ~AntiCheatChallenges() override = default;

    // Reads the count and the challenges (the list is replaced). False when a read fails.
    bool deserialize(Reference<ByteBuffer> buffer);
    uint get_num_challenges() const { return static_cast<uint>(m_challenges.size()); }
    // Null for an out of range index (retail indexed without a check).
    const AntiCheatChallenge* get_challenge_by_index(uint index) const { return index < m_challenges.size() ? &m_challenges[index] : nullptr; }

private:
    std::vector<AntiCheatChallenge> m_challenges;
};
} // namespace online_demonware::bd
