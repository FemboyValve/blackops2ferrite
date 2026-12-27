// MatchRecorder (chunk C5b; recomp Misc/MatchRecorder.cpp, 1777 lines). DECISION: game telemetry, not Demonware wire protocol.
//
// The file records the match into a game side DDL buffer (s_matchRecorderBuffer: match header, per player rows, kill / score / zombie round events, loadouts
// and heat maps) through the title's DDL library and its level / client state (level.clients, g_clients, weapon tables), for the title's own "xml match
// data" upload. Not one function of it speaks the Demonware protocol: its only contact with the stack is
//   * MatchRecorder_TagXuids (0053af50): derives the file share search tags (bdTag pairs) of a recorded match, and
//   * MatchRecordEventSuccess / MatchRecordEventFailure (0053af10 / 0053aef0): the completion callbacks of the title data upload task.
// The DDL recording (MatchRecord*, MatchRecorder_Record*, GenerateRecordedMatchData ...) needs the game's DDL files and live game state, so it lives in
// the game layer (the C# port records its own data); it is NOT ported here. The two Demonware facing parts are ported below as pure functions over a
// snapshot of the DDL rows they read.
//
// UPLOAD CLASSIFICATION: the upload of a recorded match is a content / storage write (service 0x32 preUpload / 0x0a storage tasks): REFUSED by the
// allowlist (rules_lobby_extra.inc, rules_lobby_services.inc). The telemetry builder therefore can never send anything.
#pragma once

#include "bd/lobby/lobby_error_code.hpp"
#include "bd/lobby/remote_task.hpp"
#include "bd/lobby/tag.hpp"

#include <vector>

namespace online_demonware::bd
{
// The tag types MatchRecorder_TagXuids adds (LiveFileshare_AddTag(primary, xuid)).
enum class MatchRecordTag : ulong64
{
    PlayerWon = 4,       // present at the end and on the winning side
    PlayerLost = 8,      // present at the end, not winning
    PlayerLeft = 9,      // not present at the end
};

// One row of the DDL "playerBuffer" (presentAtEnd, xuid, position, team).
struct MatchRecordPlayer
{
    bool presentAtEnd = false;
    ulong64 xuid = 0;
    uint position = 0;   // only read outside zombie mode
    uint team = 0;
};

// What TagXuids reads from the header: isDraw, teamCount, winningTeam, playerCount (the rows are `players`).
struct MatchRecordSnapshot
{
    bool zombieMode = false;     // sSessionModeState & 0x10: the header fields isDraw / teamCount / position are not read
    bool isDraw = false;
    uint teamCount = 0;
    uint winningTeam = 0;
    uint playerCount = 0;
    std::vector<MatchRecordPlayer> players;
};

constexpr uint kMatchRecordMaxTags = 0x3c; // FileMetaData::kMaxTags

// MatchRecorder_IsDraw: draws only exist outside zombie mode.
bool match_recorder_is_draw(const MatchRecordSnapshot& match);

// MatchRecorder_TagXuids. Adds one tag per player row (up to playerCount rows): type 4 for a winner present at the end (a draw has no winners), 8 for a
// non winner present at the end, 9 for a player who left. A team game (teamCount > 1) wins by team == winningTeam, a free for all by position == 0.
// `tags` has room for kMatchRecordMaxTags entries; when a tag would not fit, "Too many tags for file share search while adding a new search tag type."
// is logged (error) and the tag is skipped (retail kept going). Returns false when a tag was skipped.
bool match_recorder_tag_xuids(const MatchRecordSnapshot& match, int* num_tags, Tag* tags);

// MatchRecordEventSuccess / MatchRecordEventFailure: log the outcome of the match data upload task (retail returns true to remove the task).
bool match_record_event_success(const RemoteTask* task);
bool match_record_event_failure();
} // namespace online_demonware::bd
