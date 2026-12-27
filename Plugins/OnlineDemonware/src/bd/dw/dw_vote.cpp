// dwVote glue. Recomp: dw/dwVote.cpp (00536b10).
#include "bd/dw/dw_vote.hpp"

#include "bd/dw/dw_utils.hpp"
#include "bd/lobby/lobby_service.hpp"
#include "bd/lobby/vote_rank.hpp"

namespace online_demonware::bd
{
Reference<RemoteTask> dw_vote_submit_rating(uint controller_index, bool is_user_storage_vote, ulong64 entity_id, uchar vote)
{
    LobbyService* lobby = dw_get_lobby(controller_index);
    VoteRank* vote_rank = lobby != nullptr ? lobby->get_service<VoteRank>("bdLobbyService::getVoteRank") : nullptr;
    if (vote_rank == nullptr) return Reference<RemoteTask>();
    if (is_user_storage_vote)
    {
        RatingInfo rating;
        rating.m_entityID = entity_id;
        rating.m_rating = vote;
        return vote_rank->submit_rating(&rating, 1);
    }
    CategorizedRatingInfo rating;
    rating.m_entityID = entity_id;
    rating.m_rating = vote;
    return vote_rank->submit_categorized_rating(&rating, 1);
}
} // namespace online_demonware::bd
