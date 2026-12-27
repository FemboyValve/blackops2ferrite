// MatchRecorder: the Demonware facing parts only (see match_recorder.hpp). Recomp: Misc/MatchRecorder.cpp 0053af50 TagXuids, 00539920 IsDraw,
// 0053af10 EventSuccess, 0053aef0 EventFailure.
#include "bd/dw/match_recorder.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
bool match_recorder_is_draw(const MatchRecordSnapshot& match) { return !match.zombieMode && match.isDraw; }

bool match_recorder_tag_xuids(const MatchRecordSnapshot& match, int* num_tags, Tag* tags)
{
    const bool draw = match_recorder_is_draw(match);
    const bool team_game = !match.zombieMode && match.teamCount > 1;
    bool all_added = true;
    uint rows = match.playerCount;
    if (rows > match.players.size()) rows = static_cast<uint>(match.players.size());
    for (uint i = 0; i < rows; ++i)
    {
        const MatchRecordPlayer& player = match.players[i];
        const uint position = match.zombieMode ? 0 : player.position;
        bool won;
        if (draw)
            won = false;
        else if (!team_game)
            won = position == 0;
        else
            won = player.team == match.winningTeam;
        ulong64 type;
        if (!player.presentAtEnd)
            type = static_cast<ulong64>(MatchRecordTag::PlayerLeft);
        else
            type = static_cast<ulong64>(won ? MatchRecordTag::PlayerWon : MatchRecordTag::PlayerLost);
        if (static_cast<uint>(*num_tags + 1) > kMatchRecordMaxTags)
        {
            BD_LOG(LogType::Error, "err/", "match recorder", "Too many tags for file share search while adding a new search tag type.\n");
            all_added = false;
            continue;
        }
        // LiveFileshare_AddTag
        tags[*num_tags].set(type, player.xuid);
        ++*num_tags;
    }
    return all_added;
}

bool match_record_event_success(const RemoteTask* task)
{
    if (task != nullptr && task->get_error_code() != LobbyErrorCode::NoError)
    {
        BD_LOG(LogType::Info, "info/", "match recorder", "Title data uploading failed to complete.\n");
        return true;
    }
    BD_LOG(LogType::Info, "info/", "match recorder", "Upload of xml match data was a success.\n");
    return true;
}

bool match_record_event_failure()
{
    BD_LOG(LogType::Error, "err/", "match recorder", "Upload of xml match data failed.\n");
    return true;
}
} // namespace online_demonware::bd
