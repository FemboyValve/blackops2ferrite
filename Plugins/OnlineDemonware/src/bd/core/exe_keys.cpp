// exe_keys (chunk C1). See exe_keys.hpp. No key bytes live in this file; the KeyLocation table holds addresses only, and a zero address
// means "not located yet" (see Docs/DemonwarePort.md section 8 for the status of every row).
#include "bd/core/exe_keys.hpp"

#include "bd/platform/platform_log.hpp"

#include <algorithm>
#include <cmath>
#include <cstdlib>
#include <cstring>
#include <fstream>
#include <system_error>
#include <utility>

#if defined(_WIN32)
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#pragma comment(lib, "advapi32.lib")
#endif

namespace online_demonware::bd
{
namespace
{
namespace fs = std::filesystem;

uint read_u16(const uchar* p) { return static_cast<uint>(p[0]) | (static_cast<uint>(p[1]) << 8); }
uint read_u32(const uchar* p) { return read_u16(p) | (read_u16(p + 2) << 16); }

// Rows: addresses of the Demonware auth constants inside the installed executables (owner decision "put them in as a test": the recomp team
// located them; they are placeholder defaults of the SDK, identical in the recomp image and the installed Steam clients). Only addresses and
// structural validators live here; the bytes are read from the user's installed game at run time. The block is
//   [license id u64][license key 24 bytes][magic number u32], consecutive in .rdata (t6mp: 00BFB308 / 00BFB310 / 00BFB328; t6zm: 00BF8F18 /
//   00BF8F20 / 00BF8F38, found by searching the t6zm data for the key pattern followed by the magic dword).
bool validate_license_key(const uchar* b, uint length)
{
    // Structure: the same dword four times, then eight zero bytes (the SDK's placeholder default key).
    if (length != 24) return false;
    if (std::memcmp(b, b + 4, 4) != 0 || std::memcmp(b, b + 8, 4) != 0 || std::memcmp(b, b + 12, 4) != 0) return false;
    for (uint i = 16; i < 24; ++i)
        if (b[i] != 0) return false;
    return true;
}

bool validate_magic_number(const uchar* b, uint length) { return length == 4 && read_u32(b) != 0; }

constexpr KeyLocation kKeyLocations[] = {
    {KeyId::LicenseKey, "BD_MAGIC_LICENSE_KEY", 24, 0x00BFB310, 0x00BF8F20, &validate_license_key},
    {KeyId::LicenseId, "BD_MAGIC_LICENSE_ID", 8, 0x00BFB308, 0x00BF8F18, nullptr},
    {KeyId::MagicNumber, "BD_MAGIC_NUMBER", 4, 0x00BFB328, 0x00BF8F38, &validate_magic_number},
};

double sample_entropy(const std::vector<uchar>& data)
{
    if (data.empty()) return 0.0;
    std::size_t counts[256] = {};
    for (const uchar b : data) ++counts[b];
    double entropy = 0.0;
    for (const std::size_t c : counts)
    {
        if (c == 0) continue;
        const double p = static_cast<double>(c) / static_cast<double>(data.size());
        entropy -= p * std::log2(p);
    }
    return entropy;
}

bool read_file_range(const fs::path& path, uint offset, uint length, void* out)
{
    std::ifstream file(path, std::ios::binary);
    if (!file) return false;
    file.seekg(static_cast<std::streamoff>(offset));
    file.read(static_cast<char*>(out), static_cast<std::streamsize>(length));
    return static_cast<uint>(file.gcount()) == length;
}

// DER length at p: returns the number of header bytes and the content length; 0 header bytes on failure.
uint der_header(const uchar* p, std::size_t available, uint* content)
{
    if (available < 2) return 0;
    if ((p[1] & 0x80) == 0)
    {
        *content = p[1];
        return 2;
    }
    const uint count = p[1] & 0x7f;
    if (count == 0 || count > 3 || available < 2 + count) return 0;
    uint value = 0;
    for (uint i = 0; i < count; ++i) value = (value << 8) | p[2 + i];
    *content = value;
    return 2 + count;
}
} // namespace

bool ExeImage::open(const fs::path& path, std::string* error)
{
    m_open = false;
    m_sections.clear();
    uchar dos[0x40];
    if (!read_file_range(path, 0, sizeof(dos), dos) || dos[0] != 'M' || dos[1] != 'Z')
    {
        if (error) *error = "not a PE file: " + path.string();
        return false;
    }
    const uint pe_offset = read_u32(dos + 0x3c);
    uchar header[24 + 224];
    if (!read_file_range(path, pe_offset, sizeof(header), header) || std::memcmp(header, "PE\0\0", 4) != 0)
    {
        if (error) *error = "missing PE header: " + path.string();
        return false;
    }
    const uint section_count = read_u16(header + 6);
    const uint optional_size = read_u16(header + 20);
    if (read_u16(header + 24) != 0x10b) // PE32 (the Steam t6 executables are 32 bit)
    {
        if (error) *error = "unsupported PE format (expected PE32): " + path.string();
        return false;
    }
    m_imageBase = read_u32(header + 24 + 28);
    std::vector<uchar> table(static_cast<std::size_t>(section_count) * 40);
    if (!read_file_range(path, pe_offset + 24 + optional_size, static_cast<uint>(table.size()), table.data()))
    {
        if (error) *error = "truncated section table: " + path.string();
        return false;
    }
    for (uint i = 0; i < section_count; ++i)
    {
        const uchar* e = table.data() + static_cast<std::size_t>(i) * 40;
        PeSection s;
        s.name.assign(reinterpret_cast<const char*>(e), strnlen(reinterpret_cast<const char*>(e), 8));
        s.virtual_size = read_u32(e + 8);
        s.virtual_address = m_imageBase + read_u32(e + 12);
        s.raw_size = read_u32(e + 16);
        s.raw_offset = read_u32(e + 20);
        s.characteristics = read_u32(e + 36);
        s.executable = (s.characteristics & 0x20000000u) != 0;
        s.readable_on_disk = s.raw_size != 0;
        if (s.executable && s.raw_size != 0)
        {
            std::vector<uchar> sample(std::min<uint>(s.raw_size, 0x10000));
            if (read_file_range(path, s.raw_offset, static_cast<uint>(sample.size()), sample.data()))
                {
                s.entropy = sample_entropy(sample);
                s.readable_on_disk = s.entropy < 7.5; // SteamStub encrypted code is close to 8 bits per byte
            }
        }
        m_sections.push_back(std::move(s));
    }
    m_path = path;
    m_open = true;
    return true;
}

const PeSection* ExeImage::find_section(const std::string& name) const
{
    for (const PeSection& s : m_sections)
        if (s.name == name) return &s;
    return nullptr;
}

const PeSection* ExeImage::section_of(uint va) const
{
    for (const PeSection& s : m_sections)
        if (va >= s.virtual_address && va - s.virtual_address < s.virtual_size) return &s;
    return nullptr;
}

bool ExeImage::read_va(uint va, void* out, uint length, std::string* error) const
{
    const PeSection* s = m_open ? section_of(va) : nullptr;
    if (s == nullptr || !s->readable_on_disk)
    {
        if (error) *error = s == nullptr ? "address outside the image" : "section '" + s->name + "' is encrypted on disk";
        return false;
    }
    const uint rva = va - s->virtual_address;
    if (rva > s->raw_size || length > s->raw_size - rva)
    {
        if (error) *error = "range not backed by file data (uninitialised tail of '" + s->name + "')";
        return false;
    }
    if (!read_file_range(m_path, s->raw_offset + rva, length, out))
    {
        if (error) *error = "read failed";
        return false;
    }
    return true;
}

std::vector<DerCandidate> ExeImage::find_der_public_keys() const
{
    static const uchar kRsaOid[] = {0x06, 0x09, 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x01, 0x01, 0x01};
    static const uchar kEcOid[] = {0x06, 0x07, 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x02, 0x01};
    std::vector<DerCandidate> found;
    for (const PeSection& s : m_sections)
    {
        if (s.executable || !s.readable_on_disk || s.raw_size == 0) continue;
        std::vector<uchar> data(s.raw_size);
        if (!read_file_range(m_path, s.raw_offset, s.raw_size, data.data())) continue;
        auto add = [&](std::size_t start, const char* shape) {
            uint content = 0;
            const uint header = der_header(data.data() + start, data.size() - start, &content);
            if (header == 0 || start + header + content > data.size() || data[start] != 0x30) return;
            found.push_back({s.virtual_address + static_cast<uint>(start), header + content, s.name, shape});
        };
        auto scan_oid = [&](const uchar* oid, std::size_t oid_length, const char* shape) {
            auto it = data.begin();
            while ((it = std::search(it, data.end(), oid, oid + oid_length)) != data.end())
            {
                const std::size_t at = static_cast<std::size_t>(it - data.begin());
                // AlgorithmIdentifier SEQUENCE header (30 LL) sits right before the OID, the outer SEQUENCE before that.
                if (at >= 2 && data[at - 2] == 0x30)
                {
                    for (std::size_t back : {std::size_t(4), std::size_t(3), std::size_t(2)})
                        if (at >= 2 + back && data[at - 2 - back] == 0x30) add(at - 2 - back, shape);
                }
                ++it;
            }
        };
        scan_oid(kRsaOid, sizeof(kRsaOid), "rsa-spki");
        scan_oid(kEcOid, sizeof(kEcOid), "ec-spki");
        for (std::size_t i = 0; i + 8 < data.size(); ++i) // PKCS#1 RSAPublicKey: SEQUENCE { INTEGER n (>= 512 bit), INTEGER e }
        {
            if (data[i] != 0x30 || data[i + 1] != 0x82) continue;
            const uint total = (static_cast<uint>(data[i + 2]) << 8) | data[i + 3];
            if (total < 70 || total > 600 || i + 4 + total > data.size() || data[i + 4] != 0x02) continue;
            uint n_len = 0;
            const uint n_header = der_header(data.data() + i + 4, data.size() - i - 4, &n_len);
            if (n_header == 0 || n_len < 64 || 4 + n_header + n_len + 2 > 4 + total) continue;
            const std::size_t e_at = i + 4 + n_header + n_len;
            uint e_len = 0;
            const uint e_header = der_header(data.data() + e_at, data.size() - e_at, &e_len);
            if (e_header != 0 && data[e_at] == 0x02 && e_len <= 4 && e_at + e_header + e_len == i + 4 + total) add(i, "rsa-pkcs1");
        }
    }
    return found;
}

fs::path product_executable(const fs::path& install_path, GameProduct product)
{
    return install_path / (product == GameProduct::Zombies ? "t6zm.exe" : "t6mp.exe");
}

namespace
{
bool has_game(const fs::path& folder)
{
    std::error_code ec;
    return fs::is_regular_file(folder / "t6mp.exe", ec) || fs::is_regular_file(folder / "t6zm.exe", ec);
}

std::vector<fs::path> steam_roots()
{
    std::vector<fs::path> roots;
#if defined(_WIN32)
    char value[MAX_PATH] = {};
    DWORD size = sizeof(value);
    if (RegGetValueA(HKEY_CURRENT_USER, "Software\\Valve\\Steam", "SteamPath", RRF_RT_REG_SZ, nullptr, value, &size) == ERROR_SUCCESS)
        roots.emplace_back(value);
    size = sizeof(value);
    if (RegGetValueA(HKEY_LOCAL_MACHINE, "SOFTWARE\\WOW6432Node\\Valve\\Steam", "InstallPath", RRF_RT_REG_SZ, nullptr, value, &size) == ERROR_SUCCESS)
        roots.emplace_back(value);
    if (const char* pf = std::getenv("ProgramFiles(x86)")) roots.emplace_back(fs::path(pf) / "Steam");
#else
    if (const char* home = std::getenv("HOME"))
    {
        roots.emplace_back(fs::path(home) / ".steam" / "steam");
        roots.emplace_back(fs::path(home) / ".local" / "share" / "Steam");
        roots.emplace_back(fs::path(home) / "Library" / "Application Support" / "Steam");
    }
#endif
    return roots;
}
} // namespace

fs::path resolve_game_install_path(const std::string& configured)
{
    constexpr const char* kFolder = "Call of Duty Black Ops II";
    if (!configured.empty())
    {
        const fs::path path(configured);
        if (has_game(path)) return path;
        if (has_game(path / kFolder)) return path / kFolder;
        return {};
    }
    fs::path fallback;
    for (const fs::path& root : steam_roots())
    {
        std::vector<fs::path> libraries{root};
        std::ifstream vdf(root / "steamapps" / "libraryfolders.vdf");
        std::string line;
        while (std::getline(vdf, line)) // lines like:    "path"		"D:\\SteamLibrary"
        {
            const std::size_t key = line.find("\"path\"");
            if (key == std::string::npos) continue;
            const std::size_t open = line.find('"', key + 6);
            const std::size_t close = open == std::string::npos ? open : line.rfind('"');
            if (open == std::string::npos || close <= open) continue;
            std::string value;
            for (std::size_t i = open + 1; i < close; ++i)
            {
                if (line[i] == '\\' && i + 1 < close && line[i + 1] == '\\') ++i;
                value.push_back(line[i]);
            }
            libraries.emplace_back(value);
        }
        for (const fs::path& library : libraries)
        {
            const fs::path candidate = library / "steamapps" / "common" / kFolder;
            if (!has_game(candidate)) continue;
            // A library that holds the Steam app manifest of the game (202990 multiplayer / 212910 zombies) is the real install; a stray
            // folder from an old copy (no manifest) is only used when nothing else exists.
            std::error_code ec;
            const fs::path steamapps = library / "steamapps";
            if (fs::exists(steamapps / "appmanifest_202990.acf", ec) || fs::exists(steamapps / "appmanifest_212910.acf", ec)) return candidate;
            if (fallback.empty()) fallback = candidate;
        }
    }
    return fallback;
}

const KeyLocation* find_key_location(KeyId id)
{
    for (const KeyLocation& row : kKeyLocations)
        if (row.id == id) return &row;
    return nullptr;
}

bool ExeKeys::load(const std::string& configured_install_path, GameProduct product, std::string* error)
{
    clear();
    const fs::path install = resolve_game_install_path(configured_install_path);
    if (install.empty())
    {
        if (error) *error = "the installed game was not found (set the GameInstallPath setting to the folder holding t6mp.exe)";
        return false;
    }
    if (!m_image.open(product_executable(install, product), error)) return false;
    m_product = product;
    m_loaded = true;
    return true;
}

bool ExeKeys::get(KeyId id, std::vector<uchar>* out, std::string* error) const
{
    const KeyLocation* row = find_key_location(id);
    if (!m_loaded || row == nullptr)
    {
        if (error) *error = "executable not loaded or unknown key id";
        return false;
    }
    const uint va = m_product == GameProduct::Zombies ? row->va_zombies : row->va_multiplayer;
    if (va == 0)
    {
        if (error) *error = std::string("the location of ") + row->name + " in the installed executable is not known yet";
        return false;
    }
    out->assign(row->length, 0);
    if (!m_image.read_va(va, out->data(), row->length, error))
    {
        out->clear();
        return false;
    }
    if (row->validate != nullptr && !row->validate(out->data(), row->length))
    {
        out->assign(row->length, 0); // wipe, then drop
        out->clear();
        if (error) *error = std::string(row->name) + " at the known address does not have the expected structure (a different game build?)";
        return false;
    }
    return true;
}

bool ExeKeys::get_uint32(KeyId id, uint* value, std::string* error) const
{
    std::vector<uchar> bytes;
    if (!get(id, &bytes, error) || bytes.size() != 4) return false;
    *value = read_u32(bytes.data());
    return true;
}

void ExeKeys::clear()
{
    m_image = ExeImage();
    m_loaded = false;
}
} // namespace online_demonware::bd
