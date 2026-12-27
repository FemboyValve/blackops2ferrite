// exe_keys (chunk C1, NOT a recomp class): reads protocol key material at run time from the data sections of the user's INSTALLED
// t6mp.exe / t6zm.exe (owner decision 4: no Activision key bytes in the repository, in logs or in docs).
//
// Install folder: the `GameInstallPath` plugin setting, else the Steam library (registry / libraryfolders.vdf) folder
// "steamapps/common/Call of Duty Black Ops II". The executables are SteamStub wrapped: the executable sections (.text) are encrypted
// on disk, so only values that live in the data sections (.rdata/.rodata/.data) can be read. ExeImage reports this per section.
//
// KeyLocation table (exe_keys.cpp): one row per key the Demonware stack needs, with the virtual address in each image. A row whose
// address is 0 is "not located yet": get() fails with a clear message and nothing is guessed or embedded.
#pragma once

#include "bd/core/types.hpp"

#include <filesystem>
#include <string>
#include <vector>

namespace online_demonware::bd
{
enum class GameProduct
{
    Multiplayer, // t6mp.exe
    Zombies,     // t6zm.exe
};

struct PeSection
{
    std::string name;
    uint virtual_address = 0; // absolute (image base + RVA)
    uint virtual_size = 0;
    uint raw_offset = 0;
    uint raw_size = 0;
    uint characteristics = 0;
    bool executable = false;
    double entropy = 0.0;          // bits per byte of the first 64 KiB (executable sections only, else 0)
    bool readable_on_disk = false; // false for executable sections that look encrypted (entropy >= 7.5 bits/byte on a 64 KiB sample)
};

// One DER SEQUENCE found in a readable data section (discovery only: reports where, never what).
struct DerCandidate
{
    uint virtual_address = 0;
    uint length = 0;      // total encoded length
    std::string section;
    std::string shape;    // "rsa-spki", "rsa-pkcs1" or "ec-spki"
};

class ExeImage
{
public:
    bool open(const std::filesystem::path& path, std::string* error);
    bool is_open() const { return m_open; }
    uint image_base() const { return m_imageBase; }
    const std::filesystem::path& path() const { return m_path; } // the executable that was opened (logged by the tests)
    const std::vector<PeSection>& sections() const { return m_sections; }
    const PeSection* find_section(const std::string& name) const;
    const PeSection* section_of(uint virtual_address) const;
    // Reads `length` bytes at an absolute virtual address from the file (initialised data only; false inside a BSS tail, an
    // encrypted section or outside the image).
    bool read_va(uint virtual_address, void* out, uint length, std::string* error) const;
    // Scans readable non-executable sections for DER encoded RSA / EC public keys. Pure structure matching.
    std::vector<DerCandidate> find_der_public_keys() const;

private:
    std::filesystem::path m_path;
    std::vector<PeSection> m_sections;
    uint m_imageBase = 0;
    bool m_open = false;
};

// GameInstallPath setting (may be empty) -> install folder holding t6mp.exe; empty path when nothing was found.
std::filesystem::path resolve_game_install_path(const std::string& configured);
std::filesystem::path product_executable(const std::filesystem::path& install_path, GameProduct product);

enum class KeyId : uint
{
    LicenseKey = 0, // bdAuthUtility::getLicenseKey default (24 bytes, BD_MAGIC_LICENSE_KEY)
    LicenseId,      // BD_MAGIC_LICENSE_ID (u64; 0 in the installed clients, not referenced there)
    MagicNumber,    // BD_MAGIC_NUMBER (u32 little endian; read by the auth code: ticket marker and Steam discriminator half)
    Count,
};

struct KeyLocation
{
    KeyId id;
    const char* name;
    uint length;
    uint va_multiplayer; // 0 = not located in the installed t6mp.exe yet
    uint va_zombies;     // 0 = not located in the installed t6zm.exe yet
    // Structural check of the bytes read (nullptr = none): a wrong address or a different build must fail here instead of feeding garbage on.
    bool (*validate)(const uchar* bytes, uint length);
};

const KeyLocation* find_key_location(KeyId id);

class ExeKeys
{
public:
    ~ExeKeys() { clear(); }
    // Opens the product's executable and keeps the image table (no key bytes are read yet).
    bool load(const std::string& configured_install_path, GameProduct product, std::string* error);
    // Copies the key into `out` (caller wipes it when done). Fails when the row is unlocated or unreadable.
    bool get(KeyId id, std::vector<uchar>* out, std::string* error) const;
    // Convenience for the 4 byte row (MagicNumber): little endian value.
    bool get_uint32(KeyId id, uint* value, std::string* error) const;
    const ExeImage& image() const { return m_image; }
    GameProduct product() const { return m_product; }
    void clear();

private:
    ExeImage m_image;
    GameProduct m_product = GameProduct::Multiplayer;
    bool m_loaded = false;
};
} // namespace online_demonware::bd
