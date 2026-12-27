// The launch arguments of this process, split like the OnlineSteam plugin does (Windows: GetCommandLineW with double quote grouping).
#include "product_argument.hpp"

#if defined(_WIN32)
#include <windows.h>
#elif defined(__APPLE__)
#include <crt_externs.h>
#else
#include <cstdio>
#endif

namespace online_demonware
{
std::vector<std::string> process_arguments()
{
    std::vector<std::string> args;
#if defined(_WIN32)
    const wchar_t* line = GetCommandLineW();
    if (line == nullptr) return args;
    std::wstring current;
    bool in_quote = false;
    bool has_token = false;
    auto flush = [&]()
    {
        if (!has_token) return;
        const int bytes = WideCharToMultiByte(CP_UTF8, 0, current.c_str(), static_cast<int>(current.size()), nullptr, 0, nullptr, nullptr);
        std::string utf8(static_cast<size_t>(bytes > 0 ? bytes : 0), '\0');
        if (bytes > 0) WideCharToMultiByte(CP_UTF8, 0, current.c_str(), static_cast<int>(current.size()), &utf8[0], bytes, nullptr, nullptr);
        args.push_back(std::move(utf8));
        current.clear();
        has_token = false;
    };
    for (const wchar_t* p = line; *p != L'\0'; ++p)
    {
        if (*p == L'"') { in_quote = !in_quote; has_token = true; }
        else if (!in_quote && (*p == L' ' || *p == L'\t')) flush();
        else { current.push_back(*p); has_token = true; }
    }
    flush();
#elif defined(__APPLE__)
    const int argc = *_NSGetArgc();
    char** argv = *_NSGetArgv();
    for (int i = 0; i < argc; ++i) args.emplace_back(argv[i]);
#else
    std::FILE* file = std::fopen("/proc/self/cmdline", "rb");
    if (file != nullptr)
    {
        std::string all;
        char chunk[512];
        size_t n = 0;
        while ((n = std::fread(chunk, 1, sizeof(chunk), file)) > 0) all.append(chunk, n);
        std::fclose(file);
        size_t start = 0;
        for (size_t i = 0; i <= all.size(); ++i)
            if (i == all.size() || all[i] == '\0')
            {
                if (i > start) args.emplace_back(all.substr(start, i - start));
                start = i + 1;
            }
    }
#endif
    return args;
}
} // namespace online_demonware
