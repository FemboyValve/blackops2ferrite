// client_anticheat_report. Recomp: bdLobby/bdLobby_client_anticheat_report.cpp (ClientAntiCheat_ReportConsoleDetails).
// The task start goes through RemoteTaskManager::submit_task, i.e. the one allowlist RemoteTaskDispatcher (service 0x26 task 4).
#include "bd/lobby/client_anticheat_report.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
ConsoleDetailsDefaults console_details_defaults(GameProduct product)
{
    // CLIENT_ANTICHEAT_RESTORATION_NOTES.md: "platform 2/build 0x1cf6f4 in MP and platform 3/build 0x1d0723 in Zombies".
    return product == GameProduct::Zombies ? ConsoleDetailsDefaults{3, 0x1d0723} : ConsoleDetailsDefaults{2, 0x1cf6f4};
}

Reference<RemoteTask> client_anticheat_report_console_details(AntiCheat* service, const ConsoleDetails& details)
{
    Reference<RemoteTask> result;
    if (service == nullptr || service->get_remote_task_manager() == nullptr) return result;
    Reference<TaskByteBuffer> buffer = make_reference<TaskByteBuffer>(0x81u, true); // 0x81 bytes, preallocated like retail
    RemoteTaskManager::init_task_buffer(buffer, AntiCheat::kServiceId, AntiCheat::kTaskReportConsoleDetails);

    // The PC default platform id (MP 00a4a670): 0x0756b5b3 in the first 8 bytes, the rest zero.
    uchar default_id[16] = {0xb3, 0xb5, 0x56, 0x07, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0};
    const uchar* platform_id = details.platform_id != nullptr ? details.platform_id : default_id;

    if (buffer->write_blob(platform_id, 16) && buffer->write_uint32(details.platform) && buffer->write_uint32(details.build) &&
        buffer->write_uint64(details.identifier) && buffer->write_uint64(details.controller_id) &&
        buffer->write_uint64(details.internal_address) && buffer->write_blob(details.mac, 6))
    {
        RemoteTaskManager* manager = service->get_remote_task_manager();
        const LobbyErrorCode error = RemoteTaskManager::submit_task(AntiCheat::kServiceId, AntiCheat::kTaskReportConsoleDetails,
            "ClientAntiCheat_ReportConsoleDetails", [&] { return manager->start_task(&result, &buffer); });
        if (error != LobbyErrorCode::NoError)
            BD_LOG(LogType::Warning, "warn/", "anticheat", "reportConsoleDetails was not started: Error %i", static_cast<int>(error));
    }
    else
    {
        BD_LOG(LogType::Warning, "warn/", "anticheat", "reportConsoleDetails: failed to write the report into the buffer");
    }
    return result;
}
} // namespace online_demonware::bd
