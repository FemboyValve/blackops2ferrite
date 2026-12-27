// Read-only Demonware storage for the DEMONWARE platform's StorageV1 service (contract 1.2): one file read or one file listing in flight per request.
// This part knows nothing of the engine ABI: it starts the allowlisted bdStorage READ tasks (getPublisherFile 0x0a/7, getFile 0x0a/3,
// listAllPublisherFiles 0x0a/6) through functions the platform glue provides, polls the tasks and turns a finished task into a StorageResult. Uploads
// (0x0a/1) are not reachable from here and stay refused by the dispatcher's compile time rules.
//
// Which task the retail client uses (recomp Game/Client/src/PC/cl_party_pc/cl_online_storage.cpp, Engine/Demonware/dw/dwStorage.cpp):
//  * the player's stats image (mpstatsCompressed / zmstatsCompressed, the class sets, the backups): dwReadFileInternal(controller, file, userFile = true,
//    owner 0) = bdStorage::getFile (0x0a, 3) with owner id 0 (the server answers with the signed in account's own file);
//  * title files (online WAD, FFOTD): dwReadFileInternal with userFile = false = bdStorage::getPublisherFile (0x0a, 7);
//  * a listing / metadata check: dwGetFileMetadata = bdStorage::listAllPublisherFiles (0x0a, 6) (or listFilesByOwner for user files).
#pragma once

#include "bd/lobby/file_data.hpp"
#include "bd/lobby/file_info.hpp"
#include "bd/lobby/remote_task.hpp"

#include <cstdint>
#include <functional>
#include <memory>
#include <string>
#include <vector>

namespace online_demonware
{
enum class StorageOutcome
{
    Ok,
    NotFound,      // BD_NO_FILE
    TooLarge,      // the file is larger than the configured limit (nothing is delivered)
    Timeout,
    Failed,        // any other lobby error
};

struct StorageListEntry
{
    std::string name;
    uint64_t size = 0;
    uint64_t modified_unix_time = 0;
};

struct StorageResult
{
    uint64_t request = 0;
    bool is_list = false;        // a listing (entries, truncated) rather than a read (data)
    StorageOutcome outcome = StorageOutcome::Failed;
    int64_t platform_code = 0;   // the lobby error code of a failed task
    std::string message;
    std::vector<uint8_t> data;   // a read
    std::vector<StorageListEntry> entries; // a listing
    bool truncated = false;      // a listing that filled its page
    uint32_t file_size = 0;      // a read: the wire size
    // The raw facts of the reply (logged once per finished read): task status, lobby error code, result row count, whether a file row arrived.
    int task_status = 0;
    int64_t task_error = 0;
    uint32_t num_results = 0;
    bool file_received = false;
};

class StorageReader
{
public:
    // Starts bdStorage::getFile (user_file) or getPublisherFile; null when the lobby is not connected or the dispatcher refused the pair.
    using StartRead = std::function<bd::Reference<bd::RemoteTask>(const std::string& name, bool user_file, uint64_t owner, bd::FileData* destination)>;
    // Starts bdStorage::listAllPublisherFiles into destination[0 .. max).
    using StartList = std::function<bd::Reference<bd::RemoteTask>(const std::string& prefix, bd::FileInfo* destination, uint16_t max)>;
    // Rows of one listing page (the engine's local platform pages title listings the same way); a full page reports `truncated`.
    static constexpr size_t kMaxListed = 1000;

    StorageReader(StartRead start_read, StartList start_list, uint32_t max_file_bytes, uint32_t timeout_ms);
    ~StorageReader();
    StorageReader(const StorageReader&) = delete;
    StorageReader& operator=(const StorageReader&) = delete;

    // false: the task did not start (the caller answers SERVICE_UNAVAILABLE). owner 0 with user_file = the signed in account's own file.
    bool read(uint64_t request, const std::string& name, bool user_file, uint64_t owner, uint64_t now_us);
    bool list(uint64_t request, const std::string& prefix, uint64_t now_us);
    // Moves every finished operation to `done`.
    void pump(uint64_t now_us, std::vector<StorageResult>& done);
    // The engine already completed the request; the task is told to stop and its buffers are kept until it ends.
    void cancel(uint64_t request);
    // Drops everything (the lobby was destroyed first, so no task writes into the buffers any more).
    void shutdown();
    [[nodiscard]] size_t pending() const { return operations_.size(); }
    [[nodiscard]] size_t orphans() const { return orphans_.size(); }

private:
    struct Operation
    {
        uint64_t request = 0;
        bool is_list = false;
        std::string prefix;
        std::vector<uint8_t> buffer;
        std::unique_ptr<bd::FileData> file;
        std::vector<bd::FileInfo> infos;
        bd::Reference<bd::RemoteTask> task;
        uint64_t started_us = 0;
    };
    bool finished(Operation& op, uint64_t now_us, StorageResult& out) const;

    StartRead start_read_;
    StartList start_list_;
    uint32_t max_file_bytes_;
    uint32_t timeout_ms_;
    std::vector<std::unique_ptr<Operation>> operations_;
    std::vector<std::unique_ptr<Operation>> orphans_;
};
} // namespace online_demonware
