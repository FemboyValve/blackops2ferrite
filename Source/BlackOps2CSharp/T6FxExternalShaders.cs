// Retired: T6FxSceneMaterials now routes all FX shader programs unconditionally through
// World.CreateIndexedProgram (which runs DXBC natively on DX12, translates DXBC on Vulkan/Metal,
// and supports RDEF array members). File retained so generated project files keep compiling
// until the next GenerateProject pass.
