// Push message decoder of the chunk C5b payload classes (NOT a recomp class: the recomp decodes these cases inside bdLobbyService::handlePushMessage,
// 0092bd30, cases 6, 9, 0xa, 0x1f, 0x20, 0x21, 0x24 and 0x25; chunk C4 only decodes 0x13, 0x15, 0x1d, 0x1e and hands every other type to
// LobbyEventHandler::on_unhandled_push_message). This class is a LobbyEventHandler that sits in front of the title's handler:
//
//     ExtraPushHandler handler(&title_handler);   // forwards everything it does not decode
//     lobby_service.register_event_handler(&handler);
//
// Push types decoded here (the buffer is positioned right behind the push type word):
//   6      session invite                SessionInvite                          -> on_session_invite
//   9, 10  channel member joined / left  u64 userID, string name (0x40), u64 channelID, u8 version, [version > 1: u32 subscribedTimestamp, ChannelInfo]
//                                                                               -> on_chat_channel_update(info, member, joined = (type == 9))
//   0x1f   channel user promoted         u8 version (> 1), ChannelInfo, ChannelMember, ChannelMember -> on_chat_channel_user_promoted
//   0x20   channel user kicked           u8 version (> 1), ChannelInfo, ChannelMember (kicked), ChannelMember (kicker), u32, bool
//                                                                               -> on_chat_channel_user_kicked, then on_chat_channel_update(info, kicker, false)
//   0x21   feature bans                  u8 version (must be 1), u32 count, FeatureBanInfo x count -> on_feature_ban (once per entry)
//   0x24   Tencent AAS record            TencentAASRecord                       -> on_tencent_aas_record
//   0x25   YouTube registration result   YouTubeRegistrationResult              -> on_you_tube_registration
// Failures log the retail warnings ("Failed to read session invite." ...). The raw push types without a payload class (friends, chat text, group
// messages, session ids ...) are forwarded unchanged.
#pragma once

#include "bd/lobby/channel_info.hpp"
#include "bd/lobby/channel_member.hpp"
#include "bd/lobby/feature_ban_info.hpp"
#include "bd/lobby/lobby_event_handler.hpp"
#include "bd/lobby/session_invite.hpp"
#include "bd/lobby/tencent_aas_record.hpp"
#include "bd/lobby/you_tube_registration_result.hpp"

namespace online_demonware::bd
{
namespace push_types
{
constexpr uint kSessionInvite = 6;
constexpr uint kChannelMemberJoined = 9;
constexpr uint kChannelMemberLeft = 10;
constexpr uint kChannelUserPromoted = 0x1f;
constexpr uint kChannelUserKicked = 0x20;
constexpr uint kFeatureBan = 0x21;
constexpr uint kTencentAASRecord = 0x24;
constexpr uint kYouTubeRegistration = 0x25;
} // namespace push_types

class ExtraPushHandler : public LobbyEventHandler
{
public:
    // `next` receives every push message and callback this class does not decode (may be null).
    explicit ExtraPushHandler(LobbyEventHandler* next = nullptr) : m_next(next) {}

    // The decoded callbacks (empty defaults).
    virtual void on_session_invite(const SessionInvite& invite) { (void)invite; }
    virtual void on_chat_channel_update(const ChannelInfo& channel, const ChannelMember& member, bool joined)
    {
        (void)channel;
        (void)member;
        (void)joined;
    }
    virtual void on_chat_channel_user_promoted(const ChannelInfo& channel, const ChannelMember& promoted, const ChannelMember& promoter)
    {
        (void)channel;
        (void)promoted;
        (void)promoter;
    }
    virtual void on_chat_channel_user_kicked(const ChannelInfo& channel, const ChannelMember& kicked, const ChannelMember& kicker, uint value, bool flag)
    {
        (void)channel;
        (void)kicked;
        (void)kicker;
        (void)value;
        (void)flag;
    }
    virtual void on_feature_ban(const FeatureBanInfo& ban) { (void)ban; }
    virtual void on_tencent_aas_record(const TencentAASRecord& record) { (void)record; }
    virtual void on_you_tube_registration(const YouTubeRegistrationResult& result) { (void)result; }

    // LobbyEventHandler: the C4 callbacks are forwarded, every other push type is decoded when it is one of the types above.
    void on_challenges_received(ulong64 user_id, Reference<AntiCheatChallenges> challenges) override
    {
        if (m_next != nullptr) m_next->on_challenges_received(user_id, challenges);
    }
    void on_global_instant_message(ulong64 sender_id, const char* sender_name, const void* message, uint message_size) override
    {
        if (m_next != nullptr) m_next->on_global_instant_message(sender_id, sender_name, message, message_size);
    }
    void on_multiple_logon(ulong64 user_id) override
    {
        if (m_next != nullptr) m_next->on_multiple_logon(user_id);
    }
    void on_player_banned(ulong64 user_id, uint reputation_level) override
    {
        if (m_next != nullptr) m_next->on_player_banned(user_id, reputation_level);
    }
    void on_unhandled_push_message(uint push_type, Reference<ByteBuffer> message) override;

private:
    LobbyEventHandler* m_next;
};
} // namespace online_demonware::bd
