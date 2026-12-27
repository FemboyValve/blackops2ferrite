// bdCore::init (chunk C1): process wide init of the Demonware foundation (installs the malloc-chain allocator into bdMemory).
#pragma once

namespace online_demonware::bd
{
class Core
{
public:
    // `install_default_allocator` = retail's bool: installs MallocMemory as the Memory allocator set. Calling twice without quit()
    // logs a warning (retail: "init() has been called twice without an intermediate quit()") and changes nothing.
    static void init(bool install_default_allocator);
    // Not in the recomp (retail has no quit in this class); allows init() again and uninstalls nothing.
    static void quit();
    static bool is_initialized();
};
} // namespace online_demonware::bd
