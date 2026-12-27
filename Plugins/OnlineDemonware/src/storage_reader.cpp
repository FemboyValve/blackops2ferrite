#include "storage_reader.hpp"

#include "bd/lobby/lobby_error_code.hpp"
#include "bd/lobby/task_status.hpp"

#include <algorithm>
#include <cstring>
#include <string>

namespace online_demonware
{
StorageReader::StorageReader(StartRead start_read, StartList start_list, uint32_t max_file_bytes, uint32_t timeout_ms)
    : start_read_(std::move(start_read)), start_list_(std::move(start_list)), max_file_bytes_(max_file_bytes), timeout_ms_(timeout_ms)
{
}

StorageReader::~StorageReader() = default;

bool StorageReader::read(uint64_t request, const std::string& name, bool user_file, uint64_t owner, uint64_t now_us)
{
    if (!start_read_ || name.empty()) return false;
    auto op = std::make_unique<Operation>();
    op->request = request;
    op->started_us = now_us;
    op->buffer.assign(max_file_bytes_, 0);
    op->file = std::make_unique<bd::FileData>(op->buffer.data(), max_file_bytes_);
    op->task = start_read_(name, user_file, owner, op->file.get());
    if (!op->task) return false;
    operations_.push_back(std::move(op));
    return true;
}

bool StorageReader::list(uint64_t request, const std::string& prefix, uint64_t now_us)
{
    if (!start_list_) return false;
    auto op = std::make_unique<Operation>();
    op->request = request;
    op->is_list = true;
    op->prefix = prefix;
    op->started_us = now_us;
    op->infos.resize(kMaxListed);
    op->task = start_list_(prefix, op->infos.data(), static_cast<uint16_t>(kMaxListed));
    if (!op->task) return false;
    operations_.push_back(std::move(op));
    return true;
}

bool StorageReader::finished(Operation& op, uint64_t now_us, StorageResult& out) const
{
    out = StorageResult{};
    out.request = op.request;
    out.is_list = op.is_list;
    const bd::TaskStatus status = op.task->get_status();
    if (status == bd::TaskStatus::Pending)
    {
        if ((now_us - op.started_us) / 1000ull <= timeout_ms_) return false;
        op.task->cancel_task();
        out.outcome = StorageOutcome::Timeout;
        out.message = "the storage request timed out";
        return true;
    }
    const bd::LobbyErrorCode error = op.task->get_error_code();
    out.task_status = static_cast<int>(status);
    out.task_error = static_cast<int64_t>(error);
    out.num_results = op.task->get_num_results();
    out.file_received = op.file && op.file->m_received;
    if (status == bd::TaskStatus::TimedOut)
    {
        out.outcome = StorageOutcome::Timeout;
        out.message = "the storage request timed out";
        return true;
    }
    if (status != bd::TaskStatus::Done || error != bd::LobbyErrorCode::NoError)
    {
        out.platform_code = static_cast<int64_t>(error);
        if (error == bd::LobbyErrorCode::NoFile)
        {
            out.outcome = StorageOutcome::NotFound;
            out.message = "no such file";
        }
        else
        {
            out.outcome = StorageOutcome::Failed;
            out.message = bd::lobby_error_code_to_string(error);
        }
        return true;
    }
    if (op.is_list)
    {
        const uint32_t count = std::min<uint32_t>(op.task->get_num_results(), static_cast<uint32_t>(op.infos.size()));
        for (uint32_t i = 0; i < count; ++i)
        {
            const bd::FileInfo& info = op.infos[i];
            const size_t length = strnlen(info.m_fileName, sizeof(info.m_fileName));
            StorageListEntry entry;
            entry.name.assign(info.m_fileName, length);
            if (entry.name.empty() || entry.name.compare(0, op.prefix.size(), op.prefix) != 0) continue; // the prefix is also applied here
            entry.size = info.m_fileSize;
            entry.modified_unix_time = info.m_modifedTime;
            out.entries.push_back(std::move(entry));
        }
        out.truncated = op.task->get_total_num_results() > count || count == op.infos.size();
        out.outcome = StorageOutcome::Ok;
        return true;
    }
    // Retail dwReadFileSuccess: a completed task is a success when the file data arrived (m_fileSize > 0); the result row count is not consulted.
    // BD_NO_FILE is only the server's own error code (handled above).
    out.file_size = op.file->m_fileSize;
    if (!op.file->m_received || op.file->m_fileSize == 0)
    {
        out.outcome = StorageOutcome::Failed;
        out.platform_code = -1;
        out.message = op.file->m_received ? "the reply carried an empty file" : "the reply carried no file data";
        return true;
    }
    if (op.file->m_fileSize > max_file_bytes_)
    {
        out.outcome = StorageOutcome::TooLarge;
        out.message = "the file is larger than the storage limit";
        return true;
    }
    out.data.assign(op.buffer.begin(), op.buffer.begin() + op.file->m_fileSize);
    out.outcome = StorageOutcome::Ok;
    return true;
}

void StorageReader::pump(uint64_t now_us, std::vector<StorageResult>& done)
{
    for (auto it = operations_.begin(); it != operations_.end();)
    {
        StorageResult result;
        if (finished(**it, now_us, result))
        {
            done.push_back(std::move(result));
            // A timed out task may still be listed by the task manager: keep its buffers until it has ended.
            if ((*it)->task->get_status() == bd::TaskStatus::Pending || (*it)->task->get_status() == bd::TaskStatus::Cancelled) orphans_.push_back(std::move(*it));
            it = operations_.erase(it);
        }
        else
            ++it;
    }
    orphans_.erase(std::remove_if(orphans_.begin(), orphans_.end(),
                       [](const std::unique_ptr<Operation>& op) { return op->task->get_status() != bd::TaskStatus::Pending && op->task->get_status() != bd::TaskStatus::Cancelled; }),
        orphans_.end());
}

void StorageReader::cancel(uint64_t request)
{
    for (auto it = operations_.begin(); it != operations_.end(); ++it)
        if ((*it)->request == request)
        {
            (*it)->task->cancel_task();
            orphans_.push_back(std::move(*it));
            operations_.erase(it);
            return;
        }
}

void StorageReader::shutdown()
{
    operations_.clear();
    orphans_.clear();
}
} // namespace online_demonware
