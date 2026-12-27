// ExtraPushHandler. Recomp: bdLobby/bdLobby_bdLobbyService.cpp 0092bd30 bdLobbyService::handlePushMessage (cases 6, 9, 0xa, 0x1f, 0x20, 0x21, 0x24, 0x25).
#include "bd/lobby/extra_push_handler.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
namespace
{
constexpr const char* kChannel = "lobby service";
}

void ExtraPushHandler::on_unhandled_push_message(uint push_type, Reference<ByteBuffer> message)
{
    switch (push_type)
    {
    case push_types::kSessionInvite:
    {
        SessionInvite invite;
        if (invite.deserialize(message))
            on_session_invite(invite);
        else
            BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to read session invite.");
        return;
    }
    case push_types::kChannelMemberJoined:
    case push_types::kChannelMemberLeft:
    {
        ChannelMember member;
        ChannelInfo info;
        bool ok = message->read_uint64(&member.m_userID) && message->read_string(member.m_userName, sizeof(member.m_userName)) &&
                  message->read_uint64(&info.m_channelID);
        uchar version = 0;
        // Retail reads the channel record only for version 2 and up and calls the handler in every case.
        if (ok && message->read_ubyte8(&version) && version > 1 && message->read_uint32(&member.m_subscribedTimestamp)) info.deserialize(message);
        on_chat_channel_update(info, member, push_type == push_types::kChannelMemberJoined);
        return;
    }
    case push_types::kChannelUserPromoted:
    {
        ChannelInfo info;
        ChannelMember promoted;
        ChannelMember promoter;
        uchar version = 0;
        if (message->read_ubyte8(&version) && version > 1)
        {
            if (info.deserialize(message) && promoted.deserialize(message)) promoter.deserialize(message);
            on_chat_channel_user_promoted(info, promoted, promoter);
        }
        else
            BD_LOG(LogType::Warning, "warn/", kChannel, "Received a BD_CHANNEL_USER_PROMOTED message with invalid version field.");
        return;
    }
    case push_types::kChannelUserKicked:
    {
        ChannelInfo info;
        ChannelMember kicked;
        ChannelMember kicker;
        uint value = 0;
        bool flag = false;
        uchar version = 0;
        if (message->read_ubyte8(&version) && version > 1)
        {
            if (info.deserialize(message) && kicked.deserialize(message) && kicker.deserialize(message) && message->read_uint32(&value))
                message->read_bool(&flag);
            on_chat_channel_user_kicked(info, kicked, kicker, value, flag);
            on_chat_channel_update(info, kicker, false);
        }
        else
            BD_LOG(LogType::Warning, "warn/", kChannel, "Recieved a BD_CHANNEL_USER_KICKED message with an invalid version field.");
        return;
    }
    case push_types::kFeatureBan:
    {
        uchar version = 0;
        uint count = 0;
        bool ok = message->read_ubyte8(&version) && message->read_uint32(&count);
        if (version != 1)
        {
            BD_LOG(LogType::Warning, "warn/", kChannel, "Unsupported feature ban message version.");
            return;
        }
        for (uint i = 0; i < count && ok; ++i)
        {
            FeatureBanInfo ban;
            ok = ban.deserialize(message);
            if (ok)
                on_feature_ban(ban);
            else
                BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to read feature bans.");
        }
        return;
    }
    case push_types::kTencentAASRecord:
    {
        TencentAASRecord record;
        if (record.deserialize(message))
            on_tencent_aas_record(record);
        else
            BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to deserialize Tencent AAS record message.");
        return;
    }
    case push_types::kYouTubeRegistration:
    {
        YouTubeRegistrationResult result;
        if (result.deserialize(message))
            on_you_tube_registration(result); // RECOVERY FIX (retail case 37): onYouTubeRegistration(this, &result)
        else
            BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to read youtube registration result.");
        return;
    }
    default:
        if (m_next != nullptr) m_next->on_unhandled_push_message(push_type, message);
        return;
    }
}
} // namespace online_demonware::bd
