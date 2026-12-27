// Standalone checks of chunk C5b (completeness services: leagues, Twitch, YouTube, UCD, content streaming, vote rank, team / channel / rating types,
// Misc/*): src/bd/lobby (C5b classes), src/bd/dw/{dw_twitch,dw_you_tube,dw_vote,match_recorder,leader_board_info,team_profile}.
// Build and run with tests/run_tests.ps1 -Test c5b_extra (Windows) or tests/run_tests.sh (POSIX). Exit code 0 = all checks passed.
// No engine and no internet: the content streaming machine talks to a closed loopback port. Crypto checks need the vendored libtomcrypt and are
// reported as SKIP without it. Every RECOVERY FIX / recovered behaviour of the C5b classes has a test here:
//   * bdLeagueStatsInfo writes the rating with writeUInt64, defaults 0x7fffffff / 2^31 (test_league_results)
//   * bdLeagueTeamMemberInfo: both arrays below 16 and equal                         (test_league_results)
//   * bdLeagueSubdivisionInfo / ...Result: blob capacity reset before every read       (test_league_results)
//   * bdTwitchUserInfo: username clamped to its 0x101 bytes (retail overran it)        (test_simple_results)
//   * bdTencentAASRecord: version byte must be 1                                       (test_simple_results)
//   * bdTeamMember ignores the first read, bdRatingInfo::deserialize is a no-op        (test_simple_results)
//   * bdUCDAccountInfo: AES-CBC payload, padding byte <= 16                            (test_ucd)
//   * bdUCDPublicKeyInfo needs its requesting UCD service                              (test_ucd)
//   * bdVoteRank like / dislike ratio (x87 operand not recovered: invariants only)     (test_vote_rank)
//   * bdContentStreamingBase state machine: retry next site, fail after the last, test address swap, MD5 checksum, meta data limit (test_content_streaming)
//   * dispatcher: reads Allowed, EVERY write Refused, no upload leaves the plugin       (test_dispatcher_rows, test_refused_writes)
//   * push messages 6, 9, 0x1f, 0x20, 0x21, 0x24, 0x25 reach ExtraPushHandler           (test_push_messages)
//   * MatchRecorder_TagXuids tag types and the 60 tag limit                              (test_match_recorder)
#include "bd/core/byte_buffer.hpp"
#include "bd/core/core.hpp"
#include "bd/core/crypto_backend.hpp"
#include "bd/core/cypher_aes.hpp"
#include "bd/dispatch/remote_task_dispatcher.hpp"
#include "bd/dw/dw_twitch.hpp"
#include "bd/dw/dw_vote.hpp"
#include "bd/dw/dw_you_tube.hpp"
#include "bd/dw/leader_board_info.hpp"
#include "bd/dw/match_recorder.hpp"
#include "bd/dw/team_profile.hpp"
#include "bd/lobby/channel_info.hpp"
#include "bd/lobby/channel_member.hpp"
#include "bd/lobby/content_streaming.hpp"
#include "bd/lobby/counter_value.hpp"
#include "bd/lobby/extra_push_handler.hpp"
#include "bd/lobby/feature_ban_info.hpp"
#include "bd/lobby/generic_league_id.hpp"
#include "bd/lobby/league.hpp"
#include "bd/lobby/league_subdivision_result.hpp"
#include "bd/lobby/lobby_service.hpp"
#include "bd/lobby/performance_value.hpp"
#include "bd/lobby/pre_copy_result.hpp"
#include "bd/lobby/rating_info.hpp"
#include "bd/lobby/remote_task_manager.hpp"
#include "bd/lobby/session_invite.hpp"
#include "bd/lobby/subscription_info.hpp"
#include "bd/lobby/tag.hpp"
#include "bd/lobby/team_info.hpp"
#include "bd/lobby/team_member.hpp"
#include "bd/lobby/tencent_aas_record.hpp"
#include "bd/lobby/twitch.hpp"
#include "bd/lobby/twitch_user_info.hpp"
#include "bd/lobby/twitter_account.hpp"
#include "bd/lobby/twitter_search_result.hpp"
#include "bd/lobby/twitter_user_attribute.hpp"
#include "bd/lobby/ucd.hpp"
#include "bd/lobby/ucd_account_info.hpp"
#include "bd/lobby/ucd_account_status.hpp"
#include "bd/lobby/ucd_public_key_info.hpp"
#include "bd/lobby/url.hpp"
#include "bd/lobby/vote_rank.hpp"
#include "bd/lobby/you_tube.hpp"
#include "bd/lobby/you_tube_authorization_code.hpp"
#include "bd/lobby/you_tube_registration_result.hpp"
#include "bd/lobby/you_tube_user_token.hpp"

#include <chrono>
#include <cstdio>
#include <cstring>
#include <string>
#include <thread>
#include <vector>

using namespace online_demonware;
using namespace online_demonware::bd;

namespace
{
int failures = 0;
void check(bool condition, const char* label)
{
    if (condition) return;
    ++failures;
    std::printf("FAIL: %s\n", label);
}

// Writes `fill` into a counting buffer, then into an exactly sized typed buffer (the read buffer of a reply).
template <class F>
Reference<ByteBuffer> make_typed_buffer(F fill)
{
    ByteBuffer counter(0u, true);
    fill(counter);
    Reference<ByteBuffer> real = make_reference<ByteBuffer>(counter.get_buffer_size(), true);
    real->allocate_buffer();
    fill(*real);
    return real;
}

// ---- leagues ---------------------------------------------------------------------------------------------------------------------------------
void test_league_results()
{
    GenericLeagueID team;
    check(team.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(0x1122334455667788ull); })) && team.m_ID == 0x1122334455667788ull,
        "bdGenericLeagueID reads one u64");

    LeagueStatsInfo defaults;
    check(defaults.m_integers[0] == 0x7fffffff && defaults.m_integers[7] == 0x7fffffff && defaults.m_floats[0] == 2147483648.0f &&
              defaults.m_floats[2] == 2147483648.0f,
        "bdLeagueStatsInfo defaults: integers 0x7fffffff, floats 2^31 (0x4f000000)");
    LeagueStatsInfo stats;
    const bool stats_ok = stats.deserialize(make_typed_buffer(
        [](ByteBuffer& b)
        {
            b.write_uint64(11); b.write_uint64(22); b.write_string("team name", 0x41);
            b.write_uint32(33); b.write_uint32(44); b.write_int64(-55);
            for (int i = 0; i < 8; ++i) b.write_int32(100 + i);
            for (int i = 0; i < 3; ++i) b.write_float32(1.5f + static_cast<float>(i));
        }));
    check(stats_ok && stats.m_teamID == 11 && stats.m_subdivisionID == 22 && std::strcmp(stats.m_name, "team name") == 0 &&
              stats.m_secondsSinceUpdate == 33 && stats.m_rank == 44 && stats.m_rating == -55 && stats.m_integers[7] == 107 && stats.m_floats[2] == 3.5f,
        "bdLeagueStatsInfo reads the leaderboard row in wire order");
    check(!stats.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(1); b.write_uint64(2); })), "a short league stats row fails");
    {
        // The failed short read above overwrote the team / subdivision ids, so set every field serialize writes.
        stats.m_teamID = 11;
        stats.m_subdivisionID = 22;
        stats.m_writeType = 3;
        stats.m_rating = 5;
        Reference<ByteBuffer> written = make_typed_buffer([&](ByteBuffer& b) { stats.serialize(&b); });
        std::string hex;
        for (uint i = 0; i < written->get_data_size() && i < 40; ++i)
        {
            char byte[4];
            std::snprintf(byte, sizeof(byte), "%02x ", written->get_buffer()[i]);
            hex += byte;
        }
        ulong64 team_id = 0, subdivision = 0, rating = 0;
        uchar write_type = 0;
        const bool league_ok = written->read_uint64(&team_id) && written->read_uint64(&subdivision) && written->read_ubyte8(&write_type) &&
                               written->read_uint64(&rating) && team_id == 11 && subdivision == 22 && write_type == 3 && rating == 5;
        if (!league_ok)
            std::printf("  actual bytes: %s\n  read: team %llu subdivision %llu type %u rating %llu\n  expected: u64 11, u64 22, u8 3, u64 5 (each with its type tag)\n",
                hex.c_str(), static_cast<unsigned long long>(team_id), static_cast<unsigned long long>(subdivision), static_cast<unsigned>(write_type),
                static_cast<unsigned long long>(rating));
        check(league_ok, "bdLeagueStatsInfo::serialize writes the rating with writeUInt64 (retail)");
    }

    LeagueSubdivisionHistoryResult history;
    check(history.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(5); b.write_uint64(6); })) && history.m_seasonID == 5 &&
              history.m_subdivisionID == 6,
        "bdLeagueSubdivisionHistoryResult reads season and subdivision");

    LeagueSubdivisionInfo subdivision;
    const uchar meta[4] = {9, 8, 7, 6};
    const bool sub_ok = subdivision.deserialize(make_typed_buffer(
        [&](ByteBuffer& b)
        {
            b.write_uint64(1); b.write_uint64(2); b.write_uint64(3); b.write_bool(true); b.write_uint32(4); b.write_blob(meta, 4);
        }));
    check(sub_ok && subdivision.m_subdivisionID == 1 && subdivision.m_leagueID == 2 && subdivision.m_seasonID == 3 && subdivision.m_isDefault &&
              subdivision.m_createdTime == 4 && subdivision.m_metadataLength == 4 && subdivision.m_metadata[0] == 9,
        "bdLeagueSubdivisionInfo reads ids, flag, time and the metadata blob");
    subdivision.m_metadataLength = 0; // a stale length must not limit the next read: the capacity is reset before every read
    check(subdivision.deserialize(make_typed_buffer(
              [&](ByteBuffer& b)
              {
                  b.write_uint64(1); b.write_uint64(2); b.write_uint64(3); b.write_bool(false); b.write_uint32(4); b.write_blob(meta, 4);
              })) &&
              subdivision.m_metadata[3] == 6,
        "bdLeagueSubdivisionInfo resets the blob capacity (0x40) before the read");

    LeagueSubdivisionResult sub_result;
    Reference<ByteBuffer> sub_result_wire = make_typed_buffer([&](ByteBuffer& b) { b.write_uint64(1); b.write_uint64(2); b.write_uint64(3); b.write_blob(meta, 4); });
    const bool sub_result_ok = sub_result.deserialize(sub_result_wire);
    check(sub_result_ok && sub_result.m_teamID == 1 && sub_result.m_leagueID == 2 && sub_result.m_subdivisionID == 3 && sub_result.m_metadataLength == 4,
        "bdLeagueSubdivisionResult reads team, league, subdivision and metadata");

    LeagueTeamInfo team_info;
    const uchar icon[3] = {1, 2, 3};
    check(team_info.deserialize(make_typed_buffer([&](ByteBuffer& b) { b.write_uint64(70); b.write_string("clan", 0x41); b.write_blob(icon, 3); b.write_uint32(99); })) &&
              team_info.m_teamID == 70 && std::strcmp(team_info.m_name, "clan") == 0 && team_info.m_iconLength == 3 && team_info.m_createdTime == 99,
        "bdLeagueTeamInfo reads team, name, icon and creation time");

    LeagueUserTeamResult user_team;
    check(user_team.deserialize(make_typed_buffer([&](ByteBuffer& b) { b.write_uint64(71); b.write_string("mine", 0x41); b.write_blob(icon, 3); b.write_uint32(98); })) &&
              user_team.m_teamID == 71 && user_team.m_lastLoginTimestamp == 98 && user_team.m_iconLength == 3,
        "bdLeagueUserTeamResult reads team, name, icon and last login");

    LeagueTeamMemberInfo members;
    auto write_members = [](ByteBuffer& b, uint id_count, uint name_count)
    {
        b.write_uint64(5);
        b.write_array_start(10, id_count, 8);
        for (uint i = 0; i < id_count; ++i) b.write_uint64(1000 + i);
        b.write_array_end();
        b.write_array_start(0x10, name_count, 0x41);
        for (uint i = 0; i < name_count; ++i) b.write_string(i == 0 ? "first" : "other", 0x41);
        b.write_array_end();
    };
    check(members.deserialize(make_typed_buffer([&](ByteBuffer& b) { write_members(b, 2, 2); })) && members.m_teamID == 5 && members.m_numMembers == 2 &&
              members.m_userIDs[1] == 1001 && std::strcmp(members.m_userNames[0], "first") == 0,
        "bdLeagueTeamMemberInfo reads the id array and the name array");
    check(!LeagueTeamMemberInfo().deserialize(make_typed_buffer([&](ByteBuffer& b) { write_members(b, 2, 1); })), "member id and name counts must be equal");
    check(!LeagueTeamMemberInfo().deserialize(make_typed_buffer([&](ByteBuffer& b) { write_members(b, 16, 16); })), "a team of 16 members or more is refused");
}

// ---- small result classes ----------------------------------------------------------------------------------------------------------------------
void test_simple_results()
{
    Tag tag(7, 8);
    check(tag.is_serializable() && !Tag(0xffffffffffffffffull, 1).is_serializable() && !Tag(1, 0xffffffffffffffffull).is_serializable(), "bdTag::isSerializable");
    Reference<ByteBuffer> tag_wire = make_typed_buffer([&](ByteBuffer& b) { tag.serialize(&b); });
    Tag tag_back;
    check(tag_back.deserialize(tag_wire) && tag_back.m_priTag == 7 && tag_back.m_secTag == 8, "bdTag serialize / deserialize round trip");
    tag_back.set(1, 2);
    check(tag_back.m_priTag == 1 && tag_back.m_secTag == 2, "bdTag::set");

    URL url;
    check(url.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_string("http://x/y", 0x180); b.write_uint16(3); b.write_string("idx", 0x80); b.write_uint64(44); })) &&
              std::strcmp(url.m_url, "http://x/y") == 0 && url.m_serverType == 3 && std::strcmp(url.m_serverIndex, "idx") == 0 && url.m_fileID == 44,
        "bdURL reads url, server type, index and file id");

    ChannelInfo channel;
    check(channel.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(5); b.write_uint32(6); b.write_uint32(7); })) && channel.m_channelID == 5 &&
              channel.m_numSubscribers == 6 && channel.m_maxSubscribers == 7,
        "bdChannelInfo reads id and subscriber counts");
    ChannelMember channel_member;
    check(channel_member.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(5); b.write_string("nick", 0x40); })) && channel_member.m_userID == 5 &&
              std::strcmp(channel_member.m_userName, "nick") == 0,
        "bdChannelMember reads id and name");

    CounterValue counter;
    check(counter.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(3); b.write_int64(-9); })) && counter.m_counterID == 3 && counter.m_counterValue == -9,
        "bdCounterValue reads id and value");
    FeatureBanInfo ban;
    check(ban.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(4); b.write_uint32(50); })) && ban.m_category == 4 && ban.m_secondsRemaining == 50,
        "bdFeatureBanInfo reads category and seconds");
    PerformanceValue performance;
    check(performance.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(4); b.write_int64(-50); })) && performance.m_entityID == 4 &&
              performance.m_performanceValue == -50,
        "bdPerformanceValue reads entity and value");
    Reference<ByteBuffer> performance_wire = make_typed_buffer([&](ByteBuffer& b) { performance.serialize(&b); });
    PerformanceValue performance_back;
    check(performance_back.deserialize(performance_wire) && performance_back.m_performanceValue == -50, "bdPerformanceValue serialize round trip");

    SubscriptionInfo subscription;
    check(subscription.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(1); b.write_uint32(2); b.write_uint32(3); b.write_int32(-4); b.write_bool(true); })) &&
              subscription.m_userID == 1 && subscription.m_subscriptionLevel == 3 && subscription.m_daysToExpiry == -4 && subscription.m_canExpire,
        "bdSubscriptionInfo reads user, type, level, days and flag");
    TeamInfo team;
    check(team.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(1); b.write_string("t", 0x40); b.write_uint64(2); b.write_ubyte8(3); })) &&
              team.m_teamID == 1 && team.m_ownerUserID == 2 && team.m_memberStatus == 3 && std::strcmp(team.m_teamName, "t") == 0,
        "bdTeamInfo reads team, name, owner and status (that order)");
    TeamMember member;
    check(member.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(1); b.write_uint64(2); b.write_string("m", 0x40); b.write_bool(true); b.write_ubyte8(4); })) &&
              member.m_teamID == 1 && member.m_userID == 2 && member.m_isOnline && member.m_status == 4,
        "bdTeamMember reads team, user, name, online and status");
    TeamMember empty_member;
    check(!empty_member.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(1); })), "bdTeamMember: the first read result is ignored but the rest still fails on a short buffer");

    SessionInvite invite;
    const uchar session[8] = {1, 2, 3, 4, 5, 6, 7, 8};
    const uchar attachment[3] = {9, 9, 9};
    check(invite.deserialize(make_typed_buffer(
              [&](ByteBuffer& b) { b.write_uint64(77); b.write_string("inviter", 0x40); b.write_blob(session, 8); b.write_blob(attachment, 3); })) &&
              invite.m_senderID == 77 && std::strcmp(invite.m_senderName, "inviter") == 0 && invite.m_sessionID.ab[7] == 8 && invite.m_attachmentSize == 3,
        "bdSessionInvite reads sender, session id and attachment");
    check(!SessionInvite().deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(1); })), "a truncated session invite fails");

    RatingInfo rating;
    rating.m_entityID = 5;
    rating.m_rating = 3;
    check(rating.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(1); })) && rating.m_entityID == 5, "bdRatingInfo::deserialize is a no-op that returns true (retail)");
    Reference<ByteBuffer> rating_wire = make_typed_buffer([&](ByteBuffer& b) { rating.serialize(&b); });
    ulong64 entity = 0;
    uchar value = 0;
    check(rating_wire->read_uint64(&entity) && rating_wire->read_ubyte8(&value) && entity == 5 && value == 3, "bdRatingInfo::serialize writes u64 entity + u8 rating");
    CategorizedRatingInfo categorized;
    categorized.m_entityID = 6;
    categorized.m_rating = 2;
    categorized.m_category = 9;
    Reference<ByteBuffer> categorized_wire = make_typed_buffer([&](ByteBuffer& b) { categorized.serialize(&b); });
    CategorizedRatingInfo categorized_back;
    check(categorized_back.deserialize(categorized_wire) && categorized_back.m_entityID == 6 && categorized_back.m_rating == 2 && categorized_back.m_category == 9,
        "bdCategorizedRatingInfo round trip (entity, rating, category)");
    check(!CategorizedRatingInfo().deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(1); })), "a short categorized rating fails");

    PreCopyResult pre_copy;
    URL source;
    pre_copy.m_source = &source;
    check(pre_copy.deserialize(make_typed_buffer(
              [](ByteBuffer& b)
              {
                  b.write_string("http://src/f", 0x180); b.write_uint16(1); b.write_string("s", 0x80); b.write_uint64(2);
                  b.write_string("dest/f", 0x180); b.write_uint32(1234);
              })) &&
              std::strcmp(source.m_url, "http://src/f") == 0 && std::strcmp(pre_copy.m_destination, "dest/f") == 0 && pre_copy.m_fileSize == 1234,
        "bdPreCopyResult reads its source URL, the destination and the size");
    PreCopyResult orphan;
    check(!orphan.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(1); })), "bdPreCopyResult without a source URL fails");

    TencentAASRecord aas;
    check(aas.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_ubyte8(1); b.write_uint64(5); b.write_ubyte8(2); b.write_uint32(60); b.write_uint32(7); })) &&
              aas.m_userID == 5 && aas.m_ageStatus == RecordStatus::Minor && aas.m_gameplaySeconds == 60 && aas.m_recordAge == 7,
        "bdTencentAASRecord reads version 1 records");
    check(!TencentAASRecord().deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_ubyte8(2); b.write_uint64(5); b.write_ubyte8(2); b.write_uint32(60); b.write_uint32(7); })),
        "bdTencentAASRecord: a version other than 1 fails");

    TwitchUserInfo twitch_user;
    const std::string long_name(0x300, 'n');
    check(twitch_user.deserialize(make_typed_buffer([&](ByteBuffer& b) { b.write_string("tok", 0x401); b.write_string(long_name.c_str(), 0x401); })) &&
              std::strcmp(twitch_user.m_token, "tok") == 0 && std::strlen(twitch_user.m_username) == 0x100,
        "bdTwitchUserInfo: the username is clamped to its 0x101 bytes (retail overran the member)");
    TwitterAccount twitter;
    check(twitter.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(3); b.write_string("acct", 0x80); })) && twitter.m_accountID == 3 &&
              std::strcmp(twitter.m_accountName, "acct") == 0,
        "bdTwitterAccount reads id and name");
    TwitterSearchResult search;
    Reference<ByteBuffer> search_wire = make_typed_buffer(
        [](ByteBuffer& b) { b.write_string("scr", 0x400); b.write_string("img", 0x230); b.write_string("txt", 0x230); b.write_uint32(55); });
    check(search.deserialize(search_wire) && std::strcmp(search.m_screenName, "scr") == 0 && std::strcmp(search.m_text, "txt") == 0 && search.m_createdTimestamp == 55,
        "bdTwitterSearchResult reads three strings and the timestamp");
    TwitterUserAttribute attribute;
    check(attribute.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(2); b.write_string("val", 0x200); })) && attribute.m_name == 2 &&
              std::strcmp(attribute.m_value, "val") == 0,
        "bdTwitterUserAttribute reads name id and value");

    UCDAccountStatus status;
    check(status.deserialize(make_typed_buffer(
              [](ByteBuffer& b) { b.write_bool(true); b.write_bool(false); b.write_bool(true); b.write_bool(true); b.write_bool(false); b.write_int32(-1); })) &&
              status.m_hasUCDAccount && !status.m_marketingOptIn && status.m_emailVerified && status.m_isEliteMember && !status.m_isEliteFounder && status.m_isElitePaid == -1,
        "bdUCDAccountStatus reads five flags and the paid value");
    check(!UCDAccountStatus().deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_bool(true); })), "a short UCD account status fails");

    YouTubeAuthorizationCode code;
    check(code.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_string("CODE-1", 0x20); b.write_string("http://verify", 0x200); })) &&
              std::strcmp(code.m_userCode, "CODE-1") == 0 && std::strcmp(code.m_verificationUrl, "http://verify") == 0,
        "bdYouTubeAuthorizationCode reads code and verification URL");
    YouTubeRegistrationResult registration;
    check(registration.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(5); })) && static_cast<uint>(registration.m_result) == 5, "bdYouTubeRegistrationResult reads the result code");
    YouTubeUserToken token;
    check(token.deserialize(make_typed_buffer(
              [](ByteBuffer& b)
              {
                  b.write_string("bearer", 0x81); b.write_string("tok", 0x1001); b.write_string("secret", 0x401); b.write_string("key", 0x201);
                  b.write_uint32(3600); b.write_uint32(123456);
              })) &&
              std::strcmp(token.m_tokenType, "bearer") == 0 && token.m_tokenTTL == 3600 && token.m_expiryTime == 123456,
        "bdYouTubeUserToken reads four strings and two times");

    // Misc/TeamProfile + Misc/LeaderBoardInfo
    PrivateTeamProfile private_profile;
    check(private_profile.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(9); b.write_string("motd", 0x5f); })) && private_profile.m_teamID == 9 &&
              std::strcmp(private_profile.m_membermotd, "motd") == 0,
        "PrivateTeamProfile reads team id and message of the day");
    Reference<ByteBuffer> private_wire = make_typed_buffer([&](ByteBuffer& b) { private_profile.serialize(&b); });
    char motd[0x60] = {};
    check(private_wire->read_string(motd, sizeof(motd)) && std::strcmp(motd, "motd") == 0, "PrivateTeamProfile::serialize writes only the motd");
    PublicTeamProfile public_profile;
    const uchar emblem[4] = {5, 6, 7, 8};
    check(public_profile.deserialize(make_typed_buffer(
              [&](ByteBuffer& b) { b.write_uint64(9); b.write_blob(emblem, 4); b.write_int32(3); b.write_string("TAG", 5); b.write_string("a motto", 0x18); })) &&
              public_profile.m_teamID == 9 && public_profile.m_memberemblem[3] == 8 && public_profile.m_membermotto_bg == 3 &&
              std::strcmp(public_profile.m_memberclantag, "TAG") == 0 && std::strcmp(public_profile.m_membermotto, "a motto") == 0,
        "PublicTeamProfile reads team id, emblem, background, clan tag and motto");

    LeaderboardFileShareRow::set_column_count(2);
    LeaderboardFileShareRow row;
    check(row.deserialize(make_typed_buffer(
              [](ByteBuffer& b)
              {
                  b.write_uint64(4); b.write_int64(5); b.write_uint64(6); b.write_string("stats", 0x41); b.write_uint32(7); // bdStatsInfo
                  b.write_uint64(99); b.write_string("row name", 0x41); b.write_uint32(10); b.write_uint32(20);
              })) &&
              row.m_columns[0] == 10 && row.m_columns[1] == 20 && row.m_entityID == 99 && std::strcmp(row.m_entityName, "row name") == 0,
        "LeaderboardFileShareRow reads the stats row, the entity and one u32 per column");
    LeaderboardFileShareRow::set_column_count(9);
    check(LeaderboardFileShareRow::column_count() == LeaderboardFileShareRow::kMaxColumns, "the column count is clamped to the row's 4 columns");
    LeaderboardFileShareRow::set_column_count(0);
}

// ---- UCD ------------------------------------------------------------------------------------------------------------------------------------
void test_ucd()
{
    RemoteTaskManager manager(Reference<LobbyConnection>(), false);
    UCD ucd(&manager);
    const uchar junk[20] = {1, 2, 3};
    check(!ucd.set_public_key(nullptr, 0) && !ucd.is_key_set(), "bdUCD::setPublicKey(null) leaves the service unavailable");
    check(!ucd.set_public_key(junk, sizeof(junk)) && !ucd.is_key_set(), "an invalid public key is rejected (UCD will be unavailable)");

    UCDPublicKeyInfo orphan;
    check(!orphan.deserialize(make_typed_buffer([&](ByteBuffer& b) { b.write_blob(junk, 20); })), "bdUCDPublicKeyInfo without a requesting service fails");
    UCDPublicKeyInfo* linked = ucd.get_init_public_key_result();
    check(linked->m_requestingUCDService == &ucd, "the service owns its init public key result and links itself");
    check(!linked->deserialize(make_typed_buffer([&](ByteBuffer& b) { b.write_blob(junk, 20); })) && !ucd.is_key_set(), "an invalid key from the server leaves the key unset");
    check(!linked->deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(1); })), "a mistyped public key reply fails");

    if (crypto_available())
    {
        uchar key[24], iv[16];
        for (uint i = 0; i < sizeof(key); ++i) key[i] = static_cast<uchar>(i + 1);
        for (uint i = 0; i < sizeof(iv); ++i) iv[i] = static_cast<uchar>(0xa0 + i);
        Reference<ByteBuffer> plain = make_typed_buffer(
            [](ByteBuffer& b)
            {
                b.write_uint64(0x1234); b.write_string("account", 0x100); b.write_string("First", 0x100); b.write_string("Last", 0x100);
                b.write_string("a@b.c", 0x80); b.write_bool(true); b.write_string("1990-01-01", 0xc); b.write_string("US", 4); b.write_string("12345", 0x40);
            });
        std::vector<uchar> data(plain->get_buffer(), plain->get_buffer() + plain->get_data_size());
        const uchar padding = static_cast<uchar>(16 - data.size() % 16);
        data.insert(data.end(), padding, padding);
        std::vector<uchar> cipher(data.size());
        CypherAES aes;
        check(aes.init(key, 24) && aes.encrypt(iv, data.data(), cipher.data(), static_cast<uint>(data.size())), "test AES encryption");
        auto reply = [&](const std::vector<uchar>& payload)
        {
            return make_typed_buffer([&](ByteBuffer& b) { b.write_blob(iv, 16); b.write_blob(payload.data(), static_cast<uint>(payload.size())); });
        };
        UCDAccountInfo info;
        std::memcpy(info.m_aesKey, key, 24);
        check(info.deserialize(reply(cipher)) && info.m_ucdID == 0x1234 && std::strcmp(info.m_accountName, "account") == 0 && std::strcmp(info.m_lastName, "Last") == 0 &&
                  std::strcmp(info.m_emailAddress, "a@b.c") == 0 && info.m_marketingOptIn && std::strcmp(info.m_countryCode, "US") == 0 &&
                  std::strcmp(info.m_zipCode, "12345") == 0,
            "bdUCDAccountInfo decrypts the AES-CBC payload and reads the account fields");
        // A padding byte above 16 is the 'Error decrypting the padding' branch.
        std::vector<uchar> bad(data.size(), 0x30);
        std::vector<uchar> bad_cipher(bad.size());
        CypherAES aes_bad;
        check(aes_bad.init(key, 24) && aes_bad.encrypt(iv, bad.data(), bad_cipher.data(), static_cast<uint>(bad.size())), "test AES encryption (bad padding)");
        UCDAccountInfo bad_info;
        std::memcpy(bad_info.m_aesKey, key, 24);
        check(!bad_info.deserialize(reply(bad_cipher)), "bdUCDAccountInfo: a padding byte above 16 fails");
        std::vector<uchar> unaligned(cipher.begin(), cipher.end() - 1);
        UCDAccountInfo short_info;
        std::memcpy(short_info.m_aesKey, key, 24);
        check(!short_info.deserialize(reply(unaligned)), "bdUCDAccountInfo: a payload that is not a multiple of 16 fails (Payload size error)");
    }
    else
        std::printf("SKIP: bdUCDAccountInfo decryption (libtomcrypt not vendored)\n");

    UCDAccountInfo plain_info;
    plain_info.m_ucdID = 5;
    std::strcpy(plain_info.m_accountName, "acct");
    Reference<ByteBuffer> wire = make_typed_buffer([&](ByteBuffer& b) { plain_info.serialize(&b); });
    ulong64 ucd_id = 0;
    char name[0x100] = {};
    check(wire->read_uint64(&ucd_id) && wire->read_string(name, sizeof(name)) && ucd_id == 5 && std::strcmp(name, "acct") == 0, "bdUCDAccountInfo::serialize writes the id and the account name first");
}

// ---- vote rank -----------------------------------------------------------------------------------------------------------------------------------
void test_vote_rank()
{
    VoteRankStatsInfo info;
    check(info.deserialize(make_typed_buffer(
              [](ByteBuffer& b)
              {
                  b.write_uint64(4); b.write_int64(5); b.write_uint64(6); b.write_string("entity", 0x40); b.write_uint32(7); // bdStatsInfo
                  b.write_uint64(1000); b.write_string("owner", 0x41); b.write_uint32(75); b.write_uint32(40); b.write_uint32(1234);
              })) &&
              info.m_fileOwnerID == 1000 && std::strcmp(info.m_fileOwnerName, "owner") == 0 && info.m_avgVoteValue == 75 && info.m_totalVotes == 40 && info.m_createTime == 1234,
        "bdVoteRankStatsInfo reads the stats row, owner, average, total and create time");

    RemoteTaskManager manager(Reference<LobbyConnection>(), false);
    VoteRank vote_rank(&manager);
    uint likes = 0, dislikes = 0;
    check(vote_rank.get_like_dislike_ratio_from_rating(&info, &likes, &dislikes) && likes + dislikes == 40 && likes == 30, "like / dislike ratio of 75% of 40 votes is 30 / 10");
    info.m_avgVoteValue = 0;
    check(vote_rank.get_like_dislike_ratio_from_rating(&info, &likes, &dislikes) && likes == 0 && dislikes == 40, "0% average: no likes");
    info.m_avgVoteValue = 100;
    check(vote_rank.get_like_dislike_ratio_from_rating(&info, &likes, &dislikes) && likes == 40 && dislikes == 0, "100% average: all likes");
    info.m_avgVoteValue = 999;
    check(vote_rank.get_like_dislike_ratio_from_rating(&info, &likes, &dislikes) && likes == 40 && dislikes == 0, "an out of range average is clamped to the total");
    check(!vote_rank.get_like_dislike_ratio_from_rating(nullptr, &likes, &dislikes), "a null rating returns false");
}

// ---- dispatcher rows ---------------------------------------------------------------------------------------------------------------------------
struct PairRule
{
    uint16_t service;
    uint16_t task;
    bool allowed;
};

void test_dispatcher_rows()
{
    static const PairRule kPairs[] = {
        {0x51, 1, true}, {0x51, 2, true}, {0x51, 6, true}, {0x51, 8, true}, {0x51, 0x14, true}, {0x51, 0x15, true}, {0x52, 3, true}, {0x52, 4, true},
        {0x32, 1, true}, {0x32, 3, true}, {0x32, 9, true}, {0x32, 0x0a, true}, {0x32, 0x0e, true}, {0x32, 0x13, true},
        {0x32, 5, false}, {0x32, 6, false}, {0x32, 8, false}, {0x32, 0x0f, false}, {0x32, 0x10, false}, {0x32, 0x11, false}, {0x32, 0x12, false}, {0x32, 0x14, false},
        {0x1f, 1, false}, {0x1f, 2, false}, {0x21, 1, false}, {0x21, 3, false}, {0x21, 4, false}, {0x37, 1, false}, {0x37, 2, false},
    };
    for (const PairRule& pair : kPairs)
    {
        const Verdict verdict = classify(pair.service, pair.task);
        char label[96];
        std::snprintf(label, sizeof(label), "pair 0x%X/%u is %s", static_cast<unsigned>(pair.service), static_cast<unsigned>(pair.task), pair.allowed ? "allowed" : "refused");
        check(verdict.allowed == pair.allowed, label);
        const TaskRule* rule = find_rule(pair.service, pair.task);
        check(rule != nullptr && (pair.allowed ? rule->kind == TaskKind::Read : rule->cls == TaskClass::Refused), "the pair has a Read rule (allowed) or a Refused rule (write)");
        if (rule != nullptr && (rule->kind == TaskKind::StorageWrite || rule->kind == TaskKind::StatsWrite)) check(rule->cls == TaskClass::Refused, "storage writes are Refused");
    }
    // Every extra emittable site (the sites of this chunk are the last rows of the services table) is classified.
    uint classified = 0;
    for (const TaskSite& site : emittable_sites_services())
        if (site.service != 0 && find_rule(site.service, site.task) != nullptr) ++classified;
    check(classified >= sizeof(kPairs) / sizeof(kPairs[0]), "every extra site is emittable and classified");
}

// ---- refused writes never leave the plugin ---------------------------------------------------------------------------------------------------
void test_refused_writes()
{
    RemoteTaskManager manager(Reference<LobbyConnection>(), false);
    const uint64_t before = remote_task_dispatcher().refused_count();

    Twitch twitch(&manager);
    check(!twitch.link_account("token") && !twitch.unlink_account(), "bdTwitch link / unlink return no task (refused)");
    YouTube you_tube(&manager);
    YouTubeAuthorizationCode code;
    const char* tags[1] = {"tag"};
    check(!you_tube.start_account_registration(&code) && !you_tube.unregister() && !you_tube.upload_video(5, true, 1, tags), "bdYouTube register / unregister / upload return no task (refused)");
    check(!you_tube.upload_video(5, true, 1, nullptr), "a null developer tag list fails to write");
    VoteRank vote_rank(&manager);
    RatingInfo rating;
    CategorizedRatingInfo categorized;
    check(!vote_rank.submit_rating(&rating, 1) && !vote_rank.submit_categorized_rating(&categorized, 1), "bdVoteRank submit returns no task (refused)");
    const uint64_t after_social = remote_task_dispatcher().refused_count();
    check(after_social - before == 2 + 3 + 2, "seven refused starts of the account / vote writes were counted by the dispatcher (the null tag list never reached it)");

    ContentStreaming streaming(&manager);
    const uchar data[4] = {1, 2, 3, 4};
    check(!streaming.upload(1, const_cast<uchar*>(data), 4, "film.bin", 7, nullptr, 0, 0, nullptr, nullptr, "en") && streaming.get_state() == ContentStreamingState::Ready &&
              !streaming.get_overall_task(),
        "bdContentStreaming::upload: the refused pre task leaves the machine in Ready (nothing uploaded)");
    check(!streaming.remove_file(1) && streaming.get_state() == ContentStreamingState::Ready, "bdContentStreaming::removeFile is refused");
    check(!streaming.copy_from_pooled_storage(5, 1, "f", 1, nullptr, 0, 0, nullptr, nullptr) && !streaming.copy_from_user_storage(5, 1, "f", 1, nullptr, 0, 0, nullptr, nullptr),
        "bdContentStreaming::copyFrom*Storage are refused");
    check(!streaming.upload_user_summary_meta_data(5, const_cast<uchar*>(data), 4, nullptr, 0, 0, nullptr), "bdContentStreaming::uploadUserSummaryMetaData is refused");
    check(remote_task_dispatcher().refused_count() - after_social == 5, "five refused content streaming writes were counted");
    check(streaming.ready(), "the HTTP worker is idle after refused uploads");

    // The reads are allowed but need a connected manager: without one the start fails gracefully and returns no task.
    ContentStreaming reader(nullptr);
    FileMetaData meta;
    check(!reader.download(5, nullptr, &meta, 0, 0) && !reader.list_all_publisher_files(0, 0, &meta, 1, 0, nullptr), "reads without a task manager start nothing");
    League league(nullptr);
    LeagueStatsInfo rows[2];
    check(!league.read_stats_by_rank(1, 0, rows, 2) && !league.get_team_infos(nullptr, nullptr, 0), "league queries without a task manager start nothing");

    // dw glue: no lobby service for the controller.
    check(!dw_twitch_register_account(0, "t") && !dw_twitch_unregister_account(0) && !dw_you_tube_register_account(0, &code) && !dw_you_tube_unregister_account(0) &&
              !dw_you_tube_upload(0, 1, false) && !dw_vote_submit_rating(0, true, 1, 1),
        "the dw glue returns no task without a lobby service");
    LobbyService service;
    check(service.get_service<League>() == nullptr && service.get_service<ContentStreaming>() == nullptr, "an unconnected lobby service hands out no C5b service");
}

// ---- content streaming state machine ----------------------------------------------------------------------------------------------------------------
struct FakeTask : RemoteTask
{
    void set_results(uint count) { m_numResults = count; }
};

struct Probe : ContentStreaming
{
    Probe() : ContentStreaming(nullptr) {}
    Reference<FakeTask> arm_pre(uint results)
    {
        Reference<FakeTask> task = make_reference<FakeTask>();
        task->set_results(results);
        task->set_status(TaskStatus::Done);
        m_remoteTask = task;
        return task;
    }
    bool init_dl(FileMetaData* meta) { return init_download(nullptr, 0, nullptr, meta, 0, 0); }
    bool init_del() { return init_delete(); }
    Reference<RemoteTask> go_download() { return start_download(); }
    Reference<RemoteTask> go_delete() { return start_delete(); }
    bool init_up(ushort slot, void* data, uint size, const char* name, uint num_tags, const Tag* tags, uint thumb_size, const char* locale)
    {
        static uchar thumb[0x200] = {};
        return init_upload(slot, data, nullptr, size, name, 5, thumb, thumb_size, num_tags, tags, nullptr, locale, false);
    }
    FileMetaData& task_data() { return m_taskData; }
    URL* urls() { return m_URLs; }
    ushort site() const { return m_httpSite; }
    bool sends_checksum() const { return m_sendChecksum; }
    const char* checksum() const { return m_checksum; }
    const char* locale() const { return m_clientLocale; }
    uint operation() const { return m_operation; }
};

bool pump_to_end(Probe& probe)
{
    for (int i = 0; i < 1000; ++i)
    {
        probe.pump();
        if (probe.get_state() == ContentStreamingState::Done || probe.get_state() == ContentStreamingState::Failed) return true;
        std::this_thread::sleep_for(std::chrono::milliseconds(10));
    }
    return false;
}

void test_content_streaming()
{
    // init_upload: meta data limit, locale clamp, tag copy, MD5 checksum.
    {
        Probe probe;
        const uchar data[3] = {'a', 'b', 'c'};
        const Tag tags[2] = {Tag(1, 2), Tag(3, 4)};
        check(!probe.init_up(1, nullptr, 0, "n", 0, nullptr, 0x100, nullptr), "bdContentStreaming: meta data above the 0xff limit is refused (Failed to init upload of meta data size)");
        check(probe.get_max_meta_data_size() == 0xff, "getMaxMetaDataSize is 0xff");
        check(probe.init_up(3, const_cast<uchar*>(data), 3, "film.bin", 2, tags, 0x10, "en-US-very-long-locale"), "init_upload accepts a file");
        check(probe.task_data().m_fileSlot == 3 && probe.task_data().m_fileSize == 3 && probe.task_data().m_category == 5 && probe.task_data().m_numTags == 2 &&
                  probe.task_data().m_tags[1].m_secTag == 4 && std::strcmp(probe.task_data().m_fileName, "film.bin") == 0,
            "init_upload copies slot, size, category, name and tags");
        check(std::strlen(probe.locale()) == 15, "the client locale is copied at most 15 characters + NUL");
        check(probe.sends_checksum(), "a non empty file sends a checksum");
        if (crypto_available())
            check(std::strcmp(probe.checksum(), "900150983cd24fb0d6963f7d28e17f72") == 0, "the checksum is the MD5 of the file as 32 hex characters");
        else
            std::printf("SKIP: MD5 checksum (libtomcrypt not vendored)\n");
    }
    // A download that fails: the machine reaches Failed with the HTTP error and releases the operation.
    {
        Probe probe;
        FileMetaData meta;
        std::strcpy(meta.m_url, "http://127.0.0.1:1/missing.bin");
        check(probe.init_dl(&meta), "init_download on an idle machine");
        probe.arm_pre(1);
        Reference<RemoteTask> overall = probe.go_download();
        check(overall && overall->get_status() == TaskStatus::Pending && probe.get_state() == ContentStreamingState::PreHttpOperation && !probe.ready(),
            "start: overall task Pending, state PreHttpOperation, machine busy");
        check(pump_to_end(probe) && probe.get_state() == ContentStreamingState::Failed, "a download from a closed port ends in Failed");
        check(overall->get_status() == TaskStatus::Failed &&
                  (overall->get_error_code() == LobbyErrorCode::ContentstreamingHttpError || overall->get_error_code() == LobbyErrorCode::ContentstreamingFailedToStartHttp),
            "the overall task carries BD_CONTENTSTREAMING_HTTP_ERROR (or FAILED_TO_START_HTTP without an HTTP backend)");
        check(probe.operation() == 0, "after Failed the operation is released");
    }
    // A delete over three sites retries every site, then fails.
    {
        Probe probe;
        for (uint i = 0; i < 3; ++i) std::strcpy(probe.urls()[i].m_url, "http://127.0.0.1:1/del");
        check(probe.init_del(), "init_delete on an idle machine");
        probe.arm_pre(3);
        Reference<RemoteTask> overall = probe.go_delete();
        check(pump_to_end(probe) && probe.get_state() == ContentStreamingState::Failed && overall->get_status() == TaskStatus::Failed, "a delete over closed ports ends in Failed");
        if (overall->get_error_code() == LobbyErrorCode::ContentstreamingHttpError) check(probe.site() == 3, "the delete tried all three sites before failing");
    }
    // Test addresses: swap_url_info replaces the host of the download URL before the transfer starts.
    {
        Probe probe;
        FileMetaData meta;
        std::strcpy(meta.m_url, "cdn.example/dl/file.bin");
        URL test_urls[2];
        std::strcpy(test_urls[0].m_url, "cdn.example");
        std::strcpy(test_urls[1].m_url, "127.0.0.1:1");
        probe.set_test_addresses(test_urls, 2);
        check(probe.init_dl(&meta), "init_download (test addresses)");
        probe.arm_pre(1);
        probe.go_download();
        probe.pump();
        check(std::strcmp(meta.m_url, "127.0.0.1:1/dl/file.bin") == 0, "swapURLInfo replaces the host by the following test address and keeps the path");
        pump_to_end(probe);
    }
    // A pre task that failed to start never starts the HTTP step.
    {
        Probe probe;
        FileMetaData meta;
        check(probe.init_dl(&meta), "init_download");
        Reference<FakeTask> failed = probe.arm_pre(0);
        failed->set_status(TaskStatus::Failed);
        Reference<RemoteTask> overall = probe.go_download();
        probe.pump();
        check(probe.get_state() == ContentStreamingState::Failed && overall->get_status() == TaskStatus::Failed, "a failed pre task fails the transfer without HTTP");
    }
    // A cancelled overall task aborts the machine (retail: the cancelled pre task then fails the transfer).
    {
        Probe probe;
        FileMetaData meta;
        std::strcpy(meta.m_url, "http://127.0.0.1:1/x");
        probe.init_dl(&meta);
        probe.arm_pre(1);
        Reference<RemoteTask> overall = probe.go_download();
        overall->cancel_task();
        probe.pump();
        check(probe.get_state() == ContentStreamingState::Failed && probe.operation() == 0, "cancelling the overall task aborts the machine");
        probe.abort_http_operation(true);
    }
}

// ---- push messages ---------------------------------------------------------------------------------------------------------------------------------
struct RecordingPush : ExtraPushHandler
{
    ulong64 invite_sender = 0;
    ulong64 channel_id = 0;
    uint channel_timestamp = 0;
    bool channel_joined = false;
    uint updates = 0;
    uint promoted = 0;
    uint kicked = 0;
    uint kick_value = 0;
    std::vector<ulong64> bans;
    ulong64 aas_user = 0;
    uint youtube_result = 99;
    uint chained = 0;
    ulong64 logon = 0;
    void on_session_invite(const SessionInvite& invite) override { invite_sender = invite.m_senderID; }
    void on_chat_channel_update(const ChannelInfo& channel, const ChannelMember& member, bool joined) override
    {
        ++updates;
        channel_id = channel.m_channelID;
        channel_timestamp = member.m_subscribedTimestamp;
        channel_joined = joined;
    }
    void on_chat_channel_user_promoted(const ChannelInfo&, const ChannelMember&, const ChannelMember&) override { ++promoted; }
    void on_chat_channel_user_kicked(const ChannelInfo&, const ChannelMember&, const ChannelMember&, uint value, bool) override
    {
        ++kicked;
        kick_value = value;
    }
    void on_feature_ban(const FeatureBanInfo& ban) override { bans.push_back(ban.m_category); }
    void on_tencent_aas_record(const TencentAASRecord& record) override { aas_user = record.m_userID; }
    void on_you_tube_registration(const YouTubeRegistrationResult& result) override { youtube_result = static_cast<uint>(result.m_result); }
};

struct ChainedHandler : LobbyEventHandler
{
    uint unhandled_type = 0;
    ulong64 multiple_logon_user = 0;
    void on_multiple_logon(ulong64 user_id) override { multiple_logon_user = user_id; }
    void on_unhandled_push_message(uint push_type, Reference<ByteBuffer>) override { unhandled_type = push_type; }
};

void test_push_messages()
{
    ChainedHandler title;
    RecordingPush handler;
    ExtraPushHandler chain(&title);
    LobbyService service;
    service.register_event_handler(&handler);

    service.handle_push_message(make_typed_buffer([](ByteBuffer& b)
        {
            const uchar session[8] = {1, 2, 3, 4, 5, 6, 7, 8};
            b.write_uint32(6); b.write_uint64(0x77); b.write_string("inviter", 0x40); b.write_blob(session, 8); b.write_blob(session, 2);
        }));
    check(handler.invite_sender == 0x77, "push 6 decodes a SessionInvite");

    service.handle_push_message(make_typed_buffer([](ByteBuffer& b)
        {
            b.write_uint32(9); b.write_uint64(5); b.write_string("joiner", 0x40); b.write_uint64(0xc0de);
            b.write_ubyte8(2); b.write_uint32(1234); b.write_uint64(0xc0de); b.write_uint32(3); b.write_uint32(8);
        }));
    check(handler.updates == 1 && handler.channel_id == 0xc0de && handler.channel_timestamp == 1234 && handler.channel_joined, "push 9: channel member joined (version 2 reads the timestamp and the channel)");
    service.handle_push_message(make_typed_buffer([](ByteBuffer& b)
        {
            b.write_uint32(10); b.write_uint64(5); b.write_string("leaver", 0x40); b.write_uint64(0xc0de); b.write_ubyte8(1);
        }));
    check(handler.updates == 2 && !handler.channel_joined && handler.channel_timestamp == 0, "push 10: channel member left (version 1 has no timestamp)");

    service.handle_push_message(make_typed_buffer([](ByteBuffer& b)
        {
            b.write_uint32(0x1f); b.write_ubyte8(2);
            b.write_uint64(1); b.write_uint32(1); b.write_uint32(2);
            b.write_uint64(2); b.write_string("a", 0x40);
            b.write_uint64(3); b.write_string("b", 0x40);
        }));
    check(handler.promoted == 1, "push 0x1f: channel user promoted");
    service.handle_push_message(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(0x1f); b.write_ubyte8(1); }));
    check(handler.promoted == 1, "push 0x1f with an invalid version is dropped");
    service.handle_push_message(make_typed_buffer([](ByteBuffer& b)
        {
            b.write_uint32(0x20); b.write_ubyte8(2);
            b.write_uint64(1); b.write_uint32(1); b.write_uint32(2);
            b.write_uint64(2); b.write_string("a", 0x40);
            b.write_uint64(3); b.write_string("b", 0x40);
            b.write_uint32(77); b.write_bool(true);
        }));
    check(handler.kicked == 1 && handler.kick_value == 77 && handler.updates == 3, "push 0x20: channel user kicked (+ a channel update for the kicker)");

    service.handle_push_message(make_typed_buffer([](ByteBuffer& b)
        {
            b.write_uint32(0x21); b.write_ubyte8(1); b.write_uint32(2);
            b.write_uint64(10); b.write_uint32(100); b.write_uint64(11); b.write_uint32(200);
        }));
    check(handler.bans.size() == 2 && handler.bans[0] == 10 && handler.bans[1] == 11, "push 0x21: one callback per feature ban");
    service.handle_push_message(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(0x21); b.write_ubyte8(2); b.write_uint32(1); b.write_uint64(12); b.write_uint32(1); }));
    check(handler.bans.size() == 2, "push 0x21 with an unsupported version is dropped");

    service.handle_push_message(make_typed_buffer([](ByteBuffer& b)
        {
            b.write_uint32(0x24); b.write_ubyte8(1); b.write_uint64(0xaa); b.write_ubyte8(3); b.write_uint32(1); b.write_uint32(2);
        }));
    check(handler.aas_user == 0xaa, "push 0x24: Tencent AAS record");
    service.handle_push_message(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(0x25); b.write_uint32(0); }));
    check(handler.youtube_result == 0, "push 0x25: YouTube registration result (RECOVERY FIX case 37: onYouTubeRegistration(result))");

    // Not ours: forwarded to the chained title handler; the C4 callbacks are forwarded too.
    RecordingPush forwarding;
    LobbyService chained_service;
    ExtraPushHandler wrapper(&title);
    chained_service.register_event_handler(&wrapper);
    chained_service.handle_push_message(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(0x0b); b.write_uint64(1); }));
    check(title.unhandled_type == 0x0b, "an undecoded push type reaches the chained handler");
    chained_service.handle_push_message(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(0x1d); b.write_uint64(0x55); }));
    check(title.multiple_logon_user == 0x55, "the C4 callbacks are forwarded to the chained handler");
    (void)chain;
    (void)forwarding;
}

// ---- MatchRecorder -------------------------------------------------------------------------------------------------------------------------------
void test_match_recorder()
{
    MatchRecordSnapshot teams;
    teams.teamCount = 2;
    teams.winningTeam = 1;
    teams.playerCount = 3;
    teams.players = {{true, 100, 0, 1}, {true, 101, 1, 2}, {false, 102, 2, 1}};
    Tag tags[kMatchRecordMaxTags];
    int num_tags = 0;
    check(match_recorder_tag_xuids(teams, &num_tags, tags) && num_tags == 3, "TagXuids adds one tag per player");
    check(tags[0].m_priTag == 4 && tags[0].m_secTag == 100 && tags[1].m_priTag == 8 && tags[1].m_secTag == 101 && tags[2].m_priTag == 9 && tags[2].m_secTag == 102,
        "team game: winner present = 4, loser present = 8, left = 9");

    MatchRecordSnapshot draw = teams;
    draw.isDraw = true;
    num_tags = 0;
    match_recorder_tag_xuids(draw, &num_tags, tags);
    check(match_recorder_is_draw(draw) && tags[0].m_priTag == 8 && tags[1].m_priTag == 8 && tags[2].m_priTag == 9, "a draw has no winners");

    MatchRecordSnapshot free_for_all = teams;
    free_for_all.teamCount = 1;
    num_tags = 0;
    match_recorder_tag_xuids(free_for_all, &num_tags, tags);
    check(tags[0].m_priTag == 4 && tags[1].m_priTag == 8, "free for all: position 0 wins");

    MatchRecordSnapshot zombies = teams;
    zombies.zombieMode = true;
    zombies.isDraw = true;
    num_tags = 0;
    match_recorder_tag_xuids(zombies, &num_tags, tags);
    check(!match_recorder_is_draw(zombies) && tags[0].m_priTag == 4 && tags[1].m_priTag == 4 && tags[2].m_priTag == 9, "zombie mode ignores isDraw / teams and treats every present player as a winner");

    num_tags = static_cast<int>(kMatchRecordMaxTags) - 1;
    check(!match_recorder_tag_xuids(teams, &num_tags, tags) && num_tags == static_cast<int>(kMatchRecordMaxTags), "the 60 tag limit skips the tags that do not fit");

    RemoteTask failed_upload;
    failed_upload.set_error_code(LobbyErrorCode::StartTaskFailed);
    check(match_record_event_success(&failed_upload) && match_record_event_success(nullptr) && match_record_event_failure(), "the match upload callbacks remove their task");
}
} // namespace

#define RUN_TEST(name) do { std::printf("RUN %s\n", #name); std::fflush(stdout); name(); } while (0)

int main()
{
    std::setvbuf(stdout, nullptr, _IONBF, 0);
    // Install the allocator first, like c1_foundation_tests: nothing may be allocated on the C heap fallback and freed by the malloc-chain allocator.
    if (!Core::is_initialized()) Core::init(true);
    RUN_TEST(test_league_results);
    RUN_TEST(test_simple_results);
    RUN_TEST(test_ucd);
    RUN_TEST(test_vote_rank);
    RUN_TEST(test_dispatcher_rows);
    RUN_TEST(test_refused_writes);
    RUN_TEST(test_content_streaming);
    RUN_TEST(test_push_messages);
    RUN_TEST(test_match_recorder);
    if (failures == 0) std::printf("c5b_extra_tests: all checks passed\n");
    return failures == 0 ? 0 : 1;
}
