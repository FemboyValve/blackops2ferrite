// bdVoteRank. Recomp: bdLobby/bdLobby_bdVoteRank.cpp. Both submit tasks are refused by the allowlist RemoteTaskDispatcher (service 0x37, writes).
#include "bd/lobby/vote_rank.hpp"

#include "bd/lobby/service_task.hpp"

#include <cmath>
#include <cstddef>

namespace online_demonware::bd
{
Reference<RemoteTask> VoteRank::submit(uchar task, const char* site, const RatingInfo* ratings, uint num_ratings)
{
    Reference<RemoteTask> remote_task;
    // Retail sums sizeOf() of every rating (the elements are walked by the stride of their concrete type).
    const uchar* element = reinterpret_cast<const uchar*>(ratings);
    uint stride = ratings != nullptr ? ratings->size_of() : 0;
    uint size = 0x40 + stride * num_ratings;
    Reference<TaskByteBuffer> buffer = make_service_buffer(size, kServiceId, task);
    for (uint i = 0; i < num_ratings; ++i)
        reinterpret_cast<const RatingInfo*>(element + static_cast<size_t>(i) * stride)->serialize(buffer.get());
    start_service_task(&remote_task, m_remoteTaskManager, kServiceId, task, site, "vote rank", buffer);
    return remote_task;
}

Reference<RemoteTask> VoteRank::submit_rating(const RatingInfo* ratings, uint num_ratings)
{
    return submit(kTaskSubmitRating, "bdVoteRank::submitRating", ratings, num_ratings);
}

Reference<RemoteTask> VoteRank::submit_categorized_rating(const CategorizedRatingInfo* ratings, uint num_ratings)
{
    return submit(kTaskSubmitCategorizedRating, "bdVoteRank::submitCategorizedRating", ratings, num_ratings);
}

bool VoteRank::get_like_dislike_ratio_from_rating(const VoteRankStatsInfo* rating, uint* likes, uint* dislikes) const
{
    if (rating == nullptr) return false;
    const uint total = rating->m_totalVotes;
    const double exact = static_cast<double>(total) * static_cast<double>(rating->m_avgVoteValue) / 100.0;
    uint liked = static_cast<uint>(std::floor(exact + 0.5));
    if (liked > total) liked = total;
    *likes = liked;
    *dislikes = total - liked;
    return true;
}
} // namespace online_demonware::bd
