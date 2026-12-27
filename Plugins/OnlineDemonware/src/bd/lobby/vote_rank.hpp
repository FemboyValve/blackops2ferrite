// bdVoteRank (chunk C5b; recomp bdLobby/bdLobby_bdVoteRank.cpp: 00937000 getLikeDislikeRatioFromRating, 00937090 submitRating, 009371c0
// submitCategorizedRating). Service 0x37 (file vote ranking).
//   task 1 submitRating(RatingInfo[]), task 2 submitCategorizedRating(CategorizedRatingInfo[]): each rating serialises itself into the buffer.
// Both submit votes (a write): classified Refused / Social in rules_lobby_extra.inc. A call returns an empty task and logs the refusal.
//
// get_like_dislike_ratio_from_rating: RECOVERY NOTE. The decompile of 00937000 lost the x87 operand of `floor` (the expression feeding st0 was
// dropped). The port computes likes = floor(totalVotes * avgVoteValue / 100 + 0.5) clamped to totalVotes (avgVoteValue is the percentage of positive
// votes, 0..100) and dislikes = totalVotes - likes; the retail expression is not proven (the installed image's code is encrypted on disk), only the
// shape (likes rounded, dislikes = total - likes) is.
#pragma once

#include "bd/lobby/rating_info.hpp"
#include "bd/lobby/remote_task_manager.hpp"
#include "bd/lobby/vote_rank_stats_info.hpp"

namespace online_demonware::bd
{
class VoteRank
{
public:
    static constexpr uchar kServiceId = 0x37;
    static constexpr uchar kTaskSubmitRating = 1;
    static constexpr uchar kTaskSubmitCategorizedRating = 2;

    explicit VoteRank(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager) {}

    // `ratings` is an array of `num_ratings` objects of the SAME concrete type (stride = size_of()).
    Reference<RemoteTask> submit_rating(const RatingInfo* ratings, uint num_ratings);
    Reference<RemoteTask> submit_categorized_rating(const CategorizedRatingInfo* ratings, uint num_ratings);
    // False for a null rating.
    bool get_like_dislike_ratio_from_rating(const VoteRankStatsInfo* rating, uint* likes, uint* dislikes) const;

private:
    Reference<RemoteTask> submit(uchar task, const char* site, const RatingInfo* ratings, uint num_ratings);

    RemoteTaskManager* m_remoteTaskManager;
};
} // namespace online_demonware::bd
