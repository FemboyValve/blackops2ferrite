// bdRemoteTaskManager. Recomp: bdLobby/bdLobby_bdRemoteTaskManager.cpp (function addresses in remote_task_manager.hpp).
//
// RECOVERY FIXes kept
//  * 00935740 initTaskBuffer: the task id parameter was widened and read uninitialised (the high bytes of the slot); the id is a uchar.
//  * 00936270 sendTask: retail passes the retained query buffer, its DATA size and the manager's encryption flag to the connection and
//    queues the task only when the connection accepted the frame; a failed send fails the task (status Failed, BD_SEND_FAILED).
//  * 009362ae: sendTask writes the "no type" terminator tag before the send (type checked buffers only).
//  * 00936c90 cleanUpAsyncState: async tasks that are no longer pending are dropped; orphaned async results are discarded when no task
//    is waiting.
#include "bd/lobby/remote_task_manager.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
namespace
{
constexpr const char* kChannel = "lobby/remotetaskmanager";

void dispatcher_log(void*, const char* line) { BD_LOG(LogType::Warning, "warn/", "lobby/dispatcher", "%s", line); }
} // namespace

RemoteTaskDispatcher& remote_task_dispatcher()
{
    static RemoteTaskDispatcher instance = [] {
        RemoteTaskDispatcher d;
        d.set_log(&dispatcher_log, nullptr);
        return d;
    }();
    return instance;
}

RemoteTaskManager::RemoteTaskManager(Reference<LobbyConnection> connection, bool use_encryption)
    : m_lobbyConnection(connection), m_encryptedConnection(use_encryption), m_connectionID(0)
{
}

RemoteTaskManager::~RemoteTaskManager()
{
    // 00936660: every task that is still waiting is failed.
    while (m_tasks.size() != 0)
    {
        Reference<RemoteTask>& task = m_tasks.front();
        if (task)
        {
            task->set_error_code(LobbyErrorCode::StartTaskFailed);
            task->set_status(TaskStatus::Failed);
        }
        m_tasks.remove_at(m_tasks.begin());
    }
}

LobbyErrorCode RemoteTaskManager::submit_task(uint16_t service, uint16_t task, const char* site, const std::function<LobbyErrorCode()>& start)
{
    LobbyErrorCode result = LobbyErrorCode::StartTaskFailed;
    const int32_t submitted = remote_task_dispatcher().submit(service, task, site,
        [&]() -> int32_t
        {
            result = start();
            return static_cast<int32_t>(result); // error codes are >= 0, so this never equals kSubmitRefused
        });
    return submitted == kSubmitRefused ? LobbyErrorCode::StartTaskFailed : result;
}

void RemoteTaskManager::init_task_buffer(const Reference<TaskByteBuffer>& buffer, uchar service_id, uchar task_id)
{
    buffer->write(&service_id, 1);
    buffer->write_ubyte8(task_id);
}

bool RemoteTaskManager::dispatch_pending_task(const Reference<RemoteTask>& task, const Reference<TaskByteBuffer>& query)
{
    if (!m_lobbyConnection || !query) return false;
    const uint size = query->get_data_size();
    if (!m_lobbyConnection->send_task(query, size, m_encryptedConnection)) return false;
    m_tasks.push_back(task);
    task->start(0.0f);
    return true;
}

LobbyErrorCode RemoteTaskManager::send_task(Reference<RemoteTask> new_task, Reference<TaskByteBuffer>* query_params)
{
    if (!new_task) return LobbyErrorCode::StartTaskFailed;
    Reference<TaskByteBuffer> buffer = query_params != nullptr ? *query_params : Reference<TaskByteBuffer>();
    if (!m_lobbyConnection || !buffer || !buffer->write_no_type() || !dispatch_pending_task(new_task, buffer))
    {
        new_task->set_status(TaskStatus::Failed);
        new_task->set_error_code(LobbyErrorCode::SendFailed);
        return LobbyErrorCode::SendFailed;
    }
    return LobbyErrorCode::NoError;
}

LobbyErrorCode RemoteTaskManager::start_task(Reference<RemoteTask>* new_task, Reference<TaskByteBuffer>* query_params)
{
    *new_task = make_reference<RemoteTask>();
    return send_task(*new_task, query_params);
}

LobbyErrorCode RemoteTaskManager::start_lsg_task(Reference<RemoteTask>* new_task, uchar service_id, uchar task_id, const void* query_params,
    uint query_params_size)
{
    *new_task = make_reference<RemoteTask>();
    Reference<RemoteTask> pending = *new_task;
    Reference<TaskByteBuffer> buffer;
    // Leave room for the service and task bytes (retail checks size <= 0xffffffff - 0x20 and that the bytes exist).
    if (query_params_size <= 0xffffffffu - 0x20 && (query_params != nullptr || query_params_size == 0))
        buffer = make_reference<TaskByteBuffer>(query_params_size + 2, false);
    // 00936156: an untyped service byte, task byte and the query body.
    const bool sent = buffer && buffer->has_storage() && buffer->write(&service_id, 1) && buffer->write(&task_id, 1) &&
                      (query_params_size == 0 || buffer->write(query_params, query_params_size)) && dispatch_pending_task(pending, buffer);
    if (sent) return LobbyErrorCode::NoError;
    new_task->reset();
    return LobbyErrorCode::SendFailed;
}

void RemoteTaskManager::handle_task_reply(Reference<ByteBuffer> buffer)
{
    // 00936ab0
    if (m_tasks.size() == 0)
    {
        BD_LOG(LogType::Warning, "warn/", kChannel, "m_tasks list is empty");
        return;
    }
    Reference<RemoteTask> task = m_tasks.front();
    if (task && task->get_status() == TaskStatus::Pending)
    {
        ulong64 transaction_id = 0;
        if (buffer && buffer->read(&transaction_id, sizeof(transaction_id)))
        {
            task->stop(buffer, transaction_id);
            BD_LOG(LogType::Info, "info/", kChannel, "Received lobby task reply.");
        }
        else
        {
            BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to retrieve transaction ID");
        }
    }
    m_tasks.remove_at(m_tasks.begin());
}

void RemoteTaskManager::handle_lsg_task_reply(Reference<ByteBuffer> buffer)
{
    // 00936870
    if (m_tasks.size() == 0)
    {
        BD_LOG(LogType::Warning, "warn/", kChannel, "m_tasks list is empty");
        return;
    }
    Reference<RemoteTask> task = m_tasks.front();
    if (task && task->get_status() == TaskStatus::Pending)
    {
        task->handle_task_reply(buffer);
        if (task->get_status() == TaskStatus::Pending)
        {
            const ulong64 transaction_id = task->get_transaction_id();
            Reference<ByteBuffer> async_result;
            if (m_asyncResults.get(transaction_id, &async_result))
            {
                m_asyncResults.remove(transaction_id);
                task->handle_async_task_reply(async_result);
            }
            else
            {
                m_asyncTasks.put(transaction_id, task);
            }
        }
    }
    m_tasks.remove_at(m_tasks.begin());
}

void RemoteTaskManager::handle_async_result(Reference<ByteBuffer> buffer)
{
    // 00936360
    ulong64 transaction_id = 0;
    if (!buffer || !buffer->read_uint64(&transaction_id))
    {
        BD_LOG(LogType::Error, "err/", kChannel, "Failed to deserialize asynchronous task result!");
        return;
    }
    Reference<RemoteTask> task;
    if (m_asyncTasks.get(transaction_id, &task))
    {
        if (task->get_status() == TaskStatus::Pending)
        {
            task->handle_async_task_reply(buffer);
            if (task->get_status() != TaskStatus::Pending) m_asyncTasks.remove(transaction_id);
        }
        else
        {
            BD_LOG(LogType::Info, "info/", kChannel, "Discarding asynchronous result for bdRemoteTask that is no longer in BD_PENDING (status: %i).",
                static_cast<int>(task->get_status()));
        }
    }
    else if (m_tasks.size() == 0)
    {
        BD_LOG(LogType::Warning, "warn/", kChannel, "Received asynchronous result for unknown task (transactionID: %llu)",
            static_cast<unsigned long long>(transaction_id));
    }
    else
    {
        BD_LOG(LogType::Warning, "warn/", kChannel,
            "Received asynchronous result for task that might not be complete yet.  Storing for later (transaction ID: %llu)",
            static_cast<unsigned long long>(transaction_id));
        m_asyncResults.put(transaction_id, buffer);
    }
}

void RemoteTaskManager::clean_up_async_state()
{
    // 00936c90
    for (auto it = m_asyncTasks.begin(); it != m_asyncTasks.end();)
    {
        if (it->second && it->second->get_status() == TaskStatus::Pending)
        {
            ++it;
            continue;
        }
        BD_LOG(LogType::Info, "info/", kChannel, "Removing asynchronous task that is no longer BD_PENDING (transaction ID: %llu).",
            static_cast<unsigned long long>(it->first));
        const ulong64 key = it->first;
        ++it;
        m_asyncTasks.remove(key);
    }
    if (m_tasks.size() == 0 && m_asyncTasks.size() == 0 && m_asyncResults.size() > 0)
    {
        for (auto& entry : m_asyncResults)
            BD_LOG(LogType::Info, "info/", kChannel, "Detected orphaned asynchronous result (transaction ID: %llu).  Discarding.",
                static_cast<unsigned long long>(entry.first));
        m_asyncResults.clear();
    }
}
} // namespace online_demonware::bd
