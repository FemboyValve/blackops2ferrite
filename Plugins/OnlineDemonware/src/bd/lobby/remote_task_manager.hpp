// bdRemoteTaskManager (chunk C4; recomp bdLobby/bdLobby_bdRemoteTaskManager.cpp: 00936590 ctor, 00936660 dtor, 00936c90 cleanUpAsyncState,
// 00936360 handleAsyncResult, 00936870 handleLSGTaskReply, 00936ab0 handleTaskReply, 00935740 initTaskBuffer, 00936270 sendTask,
// 00936080 startLSGTask, 009367a0 startTask).
//
// Starts remote tasks and routes their replies. EVERY task start of the plugin passes through the allowlist dispatcher
// (src/bd/dispatch, Docs/DemonwarePort.md section 6): the service classes call
//     dispatcher().submit(service, task, "Class::method", [&] { return manager->start_task(...) == LobbyErrorCode::NoError ? 0 : -2; });
// start_task()/start_lsg_task() are public only because the send lambdas live in the service classes; they must never be called outside
// a submit(). tests/remote_task_dispatcher_tests.cpp scans the sources for a violation.
//
// Reply routing (lobby message types, see LobbyService::pump)
//   LsgTaskReply (5)-> handle_task_reply:      completes the OLDEST pending task with the raw reply (stop()), pops it.
//   TaskReply (1)   -> handle_lsg_task_reply:  the oldest task parses the reply (RemoteTask::handle_task_reply); a task that is still pending
//                                              afterwards waits for its asynchronous reply: an async result that already arrived is applied,
//                                              else the task is parked in m_asyncTasks by transaction id.
//   Push 0x14       -> handle_async_result:    the asynchronous reply of a parked task (or stored until the task's first reply arrives).
#pragma once

#include "bd/core/containers.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"
#include "bd/dispatch/remote_task_dispatcher.hpp"
#include "bd/lobby/lobby_connection.hpp"
#include "bd/lobby/lobby_error_code.hpp"
#include "bd/lobby/remote_task.hpp"
#include "bd/lobby/task_byte_buffer.hpp"

#include <cstdint>
#include <functional>

namespace online_demonware::bd
{
// The one process wide dispatcher every task passes through (owner decision 2). Refusals are logged through the plugin log.
RemoteTaskDispatcher& remote_task_dispatcher();

class RemoteTaskManager
{
public:
    RemoteTaskManager(Reference<LobbyConnection> connection, bool use_encryption);
    ~RemoteTaskManager();
    RemoteTaskManager(const RemoteTaskManager&) = delete;
    RemoteTaskManager& operator=(const RemoteTaskManager&) = delete;

    // bdRemoteTaskManager::initTaskBuffer: writes the service id (raw byte) and the task id (typed byte) at the front of a task buffer.
    static void init_task_buffer(const Reference<TaskByteBuffer>& buffer, uchar service_id, uchar task_id);

    // THE way to start a task: runs `start` (which calls start_task / start_lsg_task) only when the dispatcher allows (service, task); a refused
    // pair returns StartTaskFailed and logs. `site` names the caller for the log ("bdAntiCheat::answerChallenges").
    static LobbyErrorCode submit_task(uint16_t service, uint16_t task, const char* site, const std::function<LobbyErrorCode()>& start);

    // Creates the RemoteTask in *new_task and sends `query_params` (the dispatcher must have allowed the pair, see the file comment).
    LobbyErrorCode start_task(Reference<RemoteTask>* new_task, Reference<TaskByteBuffer>* query_params);
    // Variant with untyped query bytes (the service id and task id are written raw in front of them).
    LobbyErrorCode start_lsg_task(Reference<RemoteTask>* new_task, uchar service_id, uchar task_id, const void* query_params, uint query_params_size);

    void handle_task_reply(Reference<ByteBuffer> buffer);
    void handle_lsg_task_reply(Reference<ByteBuffer> buffer);
    void handle_async_result(Reference<ByteBuffer> buffer);
    void clean_up_async_state();

    ulong64 get_connection_id() const { return m_connectionID; }
    void set_connection_id(ulong64 id) { m_connectionID = id; }
    bool is_encrypted_connection() const { return m_encryptedConnection; }
    uint get_num_pending_tasks() const { return m_tasks.size(); }
    uint get_num_async_tasks() const { return m_asyncTasks.size(); }
    uint get_num_async_results() const { return m_asyncResults.size(); }
    const Reference<LobbyConnection>& get_lobby_connection() const { return m_lobbyConnection; }

private:
    LobbyErrorCode send_task(Reference<RemoteTask> new_task, Reference<TaskByteBuffer>* query_params);
    bool dispatch_pending_task(const Reference<RemoteTask>& task, const Reference<TaskByteBuffer>& query);

    LinkedList<Reference<RemoteTask>> m_tasks;
    HashMap<ulong64, Reference<RemoteTask>> m_asyncTasks;
    HashMap<ulong64, Reference<ByteBuffer>> m_asyncResults;
    Reference<LobbyConnection> m_lobbyConnection;
    bool m_encryptedConnection;
    ulong64 m_connectionID;
};
} // namespace online_demonware::bd
