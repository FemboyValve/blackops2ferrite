// dwVote (chunk C5b; recomp dw/dwVote.cpp: 00536b10 dwVoteSubmitRating). Glue between the title and bdVoteRank. The vote of the title (entity id + vote
// byte) is wrapped in a RatingInfo (user storage votes) or a CategorizedRatingInfo (category left at its default 0, retail never sets it) and submitted.
// The submit is a refused write (service 0x37): the returned task is empty and the refusal is logged by the allowlist dispatcher.
#pragma once

#include "bd/lobby/remote_task.hpp"

namespace online_demonware::bd
{
Reference<RemoteTask> dw_vote_submit_rating(uint controller_index, bool is_user_storage_vote, ulong64 entity_id, uchar vote);
} // namespace online_demonware::bd
