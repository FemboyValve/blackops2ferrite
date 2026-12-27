// verify_ui_shaders: proves a transcribed retail UI shader (Source/T6Content/Ferrite/LuiSpecialShaders.cs) computes
// what the retail bytecode computes. On a D3D11 WARP device it renders the same full-target quad three times into an
// R32G32B32A32_FLOAT target and compares the raw float outputs bit for bit:
//   retail      the zone's ps_4_0 program (dumped by `T6ContentTests lui-canvas frame|lobby <install> --dump-shaders`
//               or `lui-canvas dump-materials`) fed by a vertex shader that writes exactly the retail pixel shader's
//               input signature (reflected: each input's semantic gets the vertex field --inputs maps it to); with
//               --retail-vs, the zone's vertex program itself (POSITION / COLOR / TEXCOORD from a vertex buffer, the
//               world-view-projection rows of cb1 mapping target pixels to clip space, its code constants in their
//               retail buffers);
//   transcribed the pixel transcription compiled ps_4_0 against the retail register layout (constants in their
//               retail cbuffer registers, t# / s# as reflected), fed like the retail program;
//   material    the transcription as the engine compiles a UI material (renderer/ui_material_renderer.hpp:
//               FerriteUiMaterialInput with the Customized UVs, parameters in cbuffer b1 one register each in
//               declaration order, texture k at t<k>/s<k>), compiled ps_5_0 / vs_5_0 with D3DCOMPILE_ENABLE_STRICTNESS
//               like Dx12RhiDevice::compile_shader; with --vs-hlsl the vertex transcription runs as the material's
//               MainVS after the engine's pass-through (FerriteUiMaterialVertex: pixel position, straight colour, uv).
// Inputs are deterministic: per-vertex colours, UV spanning -0.25..1.25 (exercising wrap), pseudo-random RGBA8
// textures with full mip chains, and several values of the swept constant.
//
// build (x64 Native Tools prompt):  cl /nologo /std:c++20 /EHsc /O2 verify_ui_shaders.cpp d3d11.lib d3dcompiler.lib dxguid.lib
// usage: verify_ui_shaders <retail_ps.dxbc> <main.hlsl> <constants> <textures> [--inputs map] [--sweep name]
//                          [--retail-vs <retail_vs.dxbc> --vs-hlsl <MainVS.hlsl> --customized N]
//   <main.hlsl>   the transcription's Main function (FerriteUiMaterialInput input) : SV_Target
//   <constants>   comma-separated name:register:x:y:z:w (cb2) or name:b<buffer>:register:x:y:z:w, in the material's
//                 parameter order; "-" for none
//   <textures>    comma-separated name:texture_register:sampler_register (sampled anisotropic x2, wrap); "-" for none
//   --inputs      retail pixel-shader input registers -> material fields: Color, UV, CustomizedUV0..7 (default
//                 v0=Color,v1=UV, the sw4_2d layout)
//   --sweep       the constant swept as the game time {sin, cos, frac, t} (default gameTime, "none": all fixed)
//   --sampler-state 02 (bilinear, wrap) or 14 (anisotropic x2, wrap; default): mounted material state.
#include <d3d11.h>
#include <d3d11shader.h>
#include <d3dcompiler.h>
#include <wrl/client.h>

#include <cmath>
#include <cstdint>
#include <cstdlib>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <iterator>
#include <map>
#include <sstream>
#include <string>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace
{
constexpr UINT kSize = 256;

struct Constant { std::string name; int buffer; int reg; float value[4]; };
struct TextureParam { std::string name; int texture; int sampler; };

std::vector<std::string> split(const std::string& s, char c)
{
    std::vector<std::string> out;
    std::stringstream stream(s);
    std::string item;
    while (std::getline(stream, item, c))
        if (!item.empty()) out.push_back(item);
    return out;
}

std::string read_text(const char* path)
{
    std::ifstream f(path, std::ios::binary);
    return {std::istreambuf_iterator<char>(f), {}};
}

void check(HRESULT hr, const char* what)
{
    if (FAILED(hr)) { std::fprintf(stderr, "%s failed 0x%08lx\n", what, static_cast<unsigned long>(hr)); std::exit(2); }
}

ComPtr<ID3DBlob> compile(const std::string& source, const char* entry, const char* target, UINT flags)
{
    ComPtr<ID3DBlob> code, errors;
    HRESULT hr = D3DCompile(source.data(), source.size(), "verify", nullptr, nullptr, entry, target, flags, 0, &code, &errors);
    if (FAILED(hr))
    {
        std::fprintf(stderr, "compile %s failed:\n%s\n", target, errors ? static_cast<const char*>(errors->GetBufferPointer()) : "");
        std::exit(2);
    }
    return code;
}

// The deterministic vertex fields both pipelines see (q = the corner in 0..1).
const char* kFields = R"(
float2 VerifyPixel(float2 q) { return q * 256.0f; }
float2 VerifyUV(float2 q) { return lerp(-0.25, 1.25, q); }
float4 VerifyColor(float2 q) { return float4(0.2 + 0.7 * q.x, 0.9 - 0.5 * q.y, 0.35 + 0.3 * q.x * q.y, 0.15 + 0.8 * q.y); }
)";

const char* kCorner = "float2 q = float2(id & 1, id >> 1);\n";

std::string semantic(const D3D11_SIGNATURE_PARAMETER_DESC& p)
{
    return std::string(p.SemanticName) + std::to_string(p.SemanticIndex);
}
}

int main(int argc, char** argv)
{
    if (argc < 5)
    {
        std::fprintf(stderr, "usage: verify_ui_shaders <retail_ps.dxbc> <main.hlsl> <constants> <textures> [--inputs map] "
                             "[--sweep name] [--retail-vs <vs.dxbc> --vs-hlsl <MainVS.hlsl> --customized N]\n");
        return 2;
    }
    const std::string retail_bytes = read_text(argv[1]);
    const std::string main_hlsl = read_text(argv[2]);
    std::vector<Constant> constants;
    for (const auto& item : split(argv[3], ','))
    {
        if (item == "-") continue;
        auto f = split(item, ':');
        Constant c{};
        std::size_t k = 1;
        c.name = f[0];
        c.buffer = 2;
        if (f.size() == 7) { c.buffer = std::stoi(f[1].substr(1)); k = 2; }
        c.reg = std::stoi(f[k]);
        for (int i = 0; i < 4; ++i) c.value[i] = std::stof(f[k + 1 + i]);
        constants.push_back(c);
    }
    std::vector<TextureParam> textures;
    for (const auto& item : split(argv[4], ','))
    {
        if (item == "-") continue;
        auto f = split(item, ':');
        textures.push_back({f[0], std::stoi(f[1]), std::stoi(f[2])});
    }
    std::map<int, std::string> inputs{{0, "Color"}, {1, "UV"}};
    std::string sweep = "gameTime", retail_vs_path, vs_hlsl_path;
    int customized = 0;
    bool scene_projection = false;
    unsigned int sampler_state = 0x14;
    for (int i = 5; i + 1 < argc; i += 2)
    {
        const std::string option = argv[i];
        if (option == "--inputs")
        {
            inputs.clear();
            for (const auto& item : split(argv[i + 1], ','))
            {
                auto kv = split(item, '=');
                inputs[std::stoi(kv[0].substr(1))] = kv[1];
            }
        }
        else if (option == "--sweep") sweep = argv[i + 1];
        else if (option == "--retail-vs") retail_vs_path = argv[i + 1];
        else if (option == "--vs-hlsl") vs_hlsl_path = argv[i + 1];
        else if (option == "--customized") customized = std::stoi(argv[i + 1]);
        else if (option == "--sampler-state")
        {
            sampler_state = std::stoul(argv[i + 1], nullptr, 16);
            if (sampler_state != 0x02 && sampler_state != 0x14)
            { std::fprintf(stderr, "unsupported oracle sampler state\n"); return 2; }
        }
        else if (option == "--projection-layout")
        {
            if (std::string(argv[i + 1]) != "scene-world")
            { std::fprintf(stderr, "unknown projection layout\n"); return 2; }
            scene_projection = true;
        }
        else { std::fprintf(stderr, "unknown option %s\n", option.c_str()); return 2; }
    }

    // The retail pixel shader's input signature.
    ComPtr<ID3D11ShaderReflection> ps_reflection;
    check(D3DReflect(retail_bytes.data(), retail_bytes.size(), IID_ID3D11ShaderReflection, &ps_reflection), "D3DReflect(ps)");
    D3D11_SHADER_DESC ps_desc{};
    ps_reflection->GetDesc(&ps_desc);
    std::vector<D3D11_SIGNATURE_PARAMETER_DESC> ps_inputs(ps_desc.InputParameters);
    for (UINT i = 0; i < ps_desc.InputParameters; ++i)
        ps_reflection->GetInputParameterDesc(i, &ps_inputs[i]);

    // Field HLSL for a material field name, as the engine's vertex stage produces it.
    auto field_value = [&](const std::string& field) -> std::string {
        if (field == "Color") return "VerifyColor(q)";
        if (field == "UV") return "float4(VerifyUV(q), 0, 0)";
        std::fprintf(stderr, "field %s needs --retail-vs (it is computed by the retail vertex shader)\n", field.c_str());
        std::exit(2);
    };

    // Retail-layout pass-through vertex shader: writes each retail PS input by its semantic, in the pixel shader's
    // input register order (D3D11 links the stages by signature order).
    std::string retail_passthrough = std::string(kFields) + "struct O {\n";
    bool has_position = false;
    for (const auto& p : ps_inputs)
    {
        if (std::string(p.SemanticName) == "SV_Position")
        {
            retail_passthrough += "    float4 p : SV_Position;\n";
            has_position = true;
            continue;
        }
        retail_passthrough += "    float4 i" + std::to_string(p.Register) + " : " + semantic(p) + ";\n";
    }
    if (!has_position)
        retail_passthrough += "    float4 p : SV_Position;\n";
    retail_passthrough += "};\nO main(uint id : SV_VertexID) {\n    O o; " + std::string(kCorner);
    retail_passthrough += "    o.p = float4(q.x * 2 - 1, 1 - q.y * 2, 0, 1);\n";
    if (retail_vs_path.empty())
        for (const auto& p : ps_inputs)
        {
            if (std::string(p.SemanticName) == "SV_Position") continue;
            if (!inputs.count(static_cast<int>(p.Register)))
            {
                std::fprintf(stderr, "retail input v%u (%s) has no --inputs mapping\n", p.Register, semantic(p).c_str());
                return 2;
            }
            retail_passthrough += "    o.i" + std::to_string(p.Register) + " = " + field_value(inputs[static_cast<int>(p.Register)]) + ";\n";
        }
    retail_passthrough += "    return o; }\n";

    // The pixel transcription against the retail register layout: its inputs as FerriteUiMaterialInput fields read
    // from the retail registers' semantics.
    std::string retail_layout = "struct FerriteUiMaterialInput {\n";
    for (const auto& p : ps_inputs)
    {
        std::string sem = semantic(p);
        if (std::string(p.SemanticName) == "SV_Position") { retail_layout += "    float4 Position : SV_Position;\n"; continue; }
        const std::string& field = inputs[static_cast<int>(p.Register)];
        retail_layout += field == "UV" ? "    float2 UV : " + sem + ";\n" : "    float4 " + field + " : " + sem + ";\n";
    }
    retail_layout += "};\n";
    std::map<int, std::string> retail_buffers;
    for (const auto& c : constants)
        retail_buffers[c.buffer] += "    float4 " + c.name + " : packoffset(c" + std::to_string(c.reg) + ");\n";
    for (const auto& [buffer, body] : retail_buffers)
        retail_layout += "cbuffer Retail" + std::to_string(buffer) + " : register(b" + std::to_string(buffer) + ") {\n" + body + "};\n";
    for (const auto& t : textures)
        retail_layout += "Texture2D " + t.name + " : register(t" + std::to_string(t.texture) + ");\nSamplerState " +
            t.name + "Sampler : register(s" + std::to_string(t.sampler) + ");\n";
    retail_layout += main_hlsl;

    // The engine's UI material declarations (ui_material_renderer.hpp).
    std::string material_input = "struct FerriteUiMaterialInput\n{\n    float4 Position : SV_Position;\n    float4 Color : COLOR0;\n    float2 UV : TEXCOORD0;\n";
    for (int k = 0; k < customized; ++k)
        material_input += "    float4 CustomizedUV" + std::to_string(k) + " : TEXCOORD" + std::to_string(k + 1) + ";\n";
    material_input += "};\nstruct FerriteUiMaterialVertex { float2 Position; float4 Color; float2 UV; };\n";
    std::string material_params;
    if (!constants.empty())
    {
        material_params += "cbuffer FerriteUiMaterialParameters : register(b1)\n{\n";
        for (std::size_t i = 0; i < constants.size(); ++i)
            material_params += "    float4 " + constants[i].name + " : packoffset(c" + std::to_string(i) + ");\n";
        material_params += "};\n";
    }
    for (std::size_t i = 0; i < textures.size(); ++i)
        material_params += "Texture2D " + textures[i].name + " : register(t" + std::to_string(i) + ");\nSamplerState " +
            textures[i].name + "Sampler : register(s" + std::to_string(i) + ");\n";
    const std::string material_layout = material_input + material_params + "#line 1 \"material\"\n" + main_hlsl + "\n";
    std::string material_vs = std::string(kFields) + material_input + material_params;
    if (!vs_hlsl_path.empty())
        material_vs += "#line 1 \"material_vs\"\n" + read_text(vs_hlsl_path.c_str()) + "\n";
    material_vs += "FerriteUiMaterialInput main(uint id : SV_VertexID) {\n    FerriteUiMaterialInput o; " + std::string(kCorner);
    material_vs += "    o.Position = float4(q.x * 2 - 1, 1 - q.y * 2, 0, 1);\n    o.Color = VerifyColor(q);\n    o.UV = VerifyUV(q);\n";
    for (int k = 0; k < customized; ++k)
        material_vs += "    o.CustomizedUV" + std::to_string(k) + " = 0.0f;\n";
    if (!vs_hlsl_path.empty())
        material_vs += "    FerriteUiMaterialVertex v; v.Position = VerifyPixel(q); v.Color = o.Color; v.UV = o.UV;\n    MainVS(v, o);\n";
    material_vs += "    return o; }\n";

    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    check(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION, &device, nullptr, &context), "D3D11CreateDevice(WARP)");

    ComPtr<ID3D11VertexShader> retail_vs, material_vs_shader;
    ComPtr<ID3D11InputLayout> retail_layout_input;
    std::string retail_vs_bytes;
    std::vector<D3D11_SIGNATURE_PARAMETER_DESC> vs_inputs;
    if (!retail_vs_path.empty())
    {
        retail_vs_bytes = read_text(retail_vs_path.c_str());
        check(device->CreateVertexShader(retail_vs_bytes.data(), retail_vs_bytes.size(), nullptr, &retail_vs), "retail VS");
        ComPtr<ID3D11ShaderReflection> vs_reflection;
        check(D3DReflect(retail_vs_bytes.data(), retail_vs_bytes.size(), IID_ID3D11ShaderReflection, &vs_reflection), "D3DReflect(vs)");
        D3D11_SHADER_DESC vs_desc{};
        vs_reflection->GetDesc(&vs_desc);
        vs_inputs.resize(vs_desc.InputParameters);
        std::vector<D3D11_INPUT_ELEMENT_DESC> elements;
        for (UINT i = 0; i < vs_desc.InputParameters; ++i)
        {
            vs_reflection->GetInputParameterDesc(i, &vs_inputs[i]);
            const std::string name = vs_inputs[i].SemanticName;
            // Vertex buffer: float3 POSITION @0, float4 COLOR @12, float2 TEXCOORD @28 (stride 36).
            const DXGI_FORMAT format = name == "POSITION" ? DXGI_FORMAT_R32G32B32_FLOAT
                : name == "COLOR" ? DXGI_FORMAT_R32G32B32A32_FLOAT : DXGI_FORMAT_R32G32_FLOAT;
            const UINT offset = name == "POSITION" ? 0 : name == "COLOR" ? 12 : 28;
            elements.push_back({vs_inputs[i].SemanticName, vs_inputs[i].SemanticIndex, format, 0, offset, D3D11_INPUT_PER_VERTEX_DATA, 0});
        }
        check(device->CreateInputLayout(elements.data(), static_cast<UINT>(elements.size()), retail_vs_bytes.data(),
            retail_vs_bytes.size(), &retail_layout_input), "input layout");
    }
    else
    {
        auto code = compile(retail_passthrough, "main", "vs_4_0", 0);
        check(device->CreateVertexShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &retail_vs), "VS");
    }
    auto material_vs_code = compile(material_vs, "main", "vs_5_0", D3DCOMPILE_ENABLE_STRICTNESS);
    check(device->CreateVertexShader(material_vs_code->GetBufferPointer(), material_vs_code->GetBufferSize(), nullptr, &material_vs_shader), "material VS");
    auto transcribed_code = compile(retail_layout, "Main", "ps_4_0", 0);
    auto material_code = compile(material_layout, "Main", "ps_5_0", D3DCOMPILE_ENABLE_STRICTNESS);
    ComPtr<ID3D11PixelShader> retail_ps, transcribed_ps, material_ps;
    check(device->CreatePixelShader(retail_bytes.data(), retail_bytes.size(), nullptr, &retail_ps), "retail PS");
    check(device->CreatePixelShader(transcribed_code->GetBufferPointer(), transcribed_code->GetBufferSize(), nullptr, &transcribed_ps), "transcribed PS");
    check(device->CreatePixelShader(material_code->GetBufferPointer(), material_code->GetBufferSize(), nullptr, &material_ps), "material PS");

    // The retail vertex buffer: the four corners (triangle strip order) at target pixels with the same fields.
    ComPtr<ID3D11Buffer> vertex_buffer;
    {
        std::vector<float> data;
        for (int id = 0; id < 4; ++id)
        {
            const float qx = static_cast<float>(id & 1), qy = static_cast<float>(id >> 1);
            const float c[4] = {0.2f + 0.7f * qx, 0.9f - 0.5f * qy, 0.35f + 0.3f * qx * qy, 0.15f + 0.8f * qy};
            const float uv[2] = {-0.25f + (1.25f - -0.25f) * qx, -0.25f + (1.25f - -0.25f) * qy};
            data.insert(data.end(), {qx * kSize, qy * kSize, 0.0f, c[0], c[1], c[2], c[3], uv[0], uv[1]});
        }
        D3D11_BUFFER_DESC desc{static_cast<UINT>(data.size() * 4), D3D11_USAGE_DEFAULT, D3D11_BIND_VERTEX_BUFFER, 0, 0, 0};
        D3D11_SUBRESOURCE_DATA init{data.data(), 0, 0};
        check(device->CreateBuffer(&desc, &init, &vertex_buffer), "vertex buffer");
    }

    // Pseudo-random 64x64 RGBA8 textures with a full box-filtered mip chain.
    std::vector<ComPtr<ID3D11ShaderResourceView>> views;
    std::uint32_t seed = 12345;
    for (std::size_t t = 0; t < textures.size(); ++t)
    {
        D3D11_TEXTURE2D_DESC desc{64, 64, 7, 1, DXGI_FORMAT_R8G8B8A8_UNORM, {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_SHADER_RESOURCE, 0, 0};
        std::vector<std::vector<std::uint8_t>> levels;
        std::vector<std::uint8_t> top(64 * 64 * 4);
        for (auto& b : top) { seed = seed * 1664525u + 1013904223u; b = static_cast<std::uint8_t>(seed >> 24); }
        levels.push_back(top);
        for (UINT size = 32; size >= 1; size /= 2)
        {
            const auto& prev = levels.back();
            std::vector<std::uint8_t> next(size * size * 4);
            for (UINT y = 0; y < size; ++y) for (UINT x = 0; x < size; ++x) for (UINT c = 0; c < 4; ++c)
            {
                UINT s = size * 2, sum = 0;
                for (UINT dy = 0; dy < 2; ++dy) for (UINT dx = 0; dx < 2; ++dx) sum += prev[((y * 2 + dy) * s + x * 2 + dx) * 4 + c];
                next[(y * size + x) * 4 + c] = static_cast<std::uint8_t>((sum + 2) / 4);
            }
            levels.push_back(next);
        }
        D3D11_SUBRESOURCE_DATA init[7];
        for (UINT i = 0; i < 7; ++i) init[i] = {levels[i].data(), (64u >> i) * 4u, 0};
        ComPtr<ID3D11Texture2D> texture;
        check(device->CreateTexture2D(&desc, init, &texture), "texture");
        ComPtr<ID3D11ShaderResourceView> view;
        check(device->CreateShaderResourceView(texture.Get(), nullptr, &view), "srv");
        views.push_back(view);
    }
    D3D11_SAMPLER_DESC sampler_desc{D3D11_FILTER_ANISOTROPIC, D3D11_TEXTURE_ADDRESS_WRAP, D3D11_TEXTURE_ADDRESS_WRAP,
        D3D11_TEXTURE_ADDRESS_WRAP, 0.0f, 2, D3D11_COMPARISON_NEVER, {0, 0, 0, 0}, -3.402823466e+38f, 3.402823466e+38f};
    if (sampler_state == 0x02)
        sampler_desc.Filter = D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT;
    ComPtr<ID3D11SamplerState> sampler;
    check(device->CreateSamplerState(&sampler_desc, &sampler), "sampler");

    D3D11_TEXTURE2D_DESC target_desc{kSize, kSize, 1, 1, DXGI_FORMAT_R32G32B32A32_FLOAT, {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_RENDER_TARGET, 0, 0};
    ComPtr<ID3D11Texture2D> target;
    check(device->CreateTexture2D(&target_desc, nullptr, &target), "target");
    ComPtr<ID3D11RenderTargetView> rtv;
    check(device->CreateRenderTargetView(target.Get(), nullptr, &rtv), "rtv");
    D3D11_TEXTURE2D_DESC staging_desc = target_desc;
    staging_desc.Usage = D3D11_USAGE_STAGING; staging_desc.BindFlags = 0; staging_desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Texture2D> staging;
    check(device->CreateTexture2D(&staging_desc, nullptr, &staging), "staging");

    const float times[] = {0.0f, 0.5f, 3.25f, 17.731f, 123.456f, 987.654f, 4321.5f};
    int failures = 0;
    for (float time : times)
    {
        const float frac = time - std::floor(time);
        const float swept[4] = {std::sin(frac * 6.28318548f), std::cos(frac * 6.28318548f), frac, time};
        // One cbuffer image per retail buffer (b0..b3; cb1 rows 4..7 also carry the world-view-projection mapping target
        // pixels to clip space for a retail vertex shader) and the material's (b1, declaration order).
        std::vector<std::vector<float>> retail_cb(4, std::vector<float>(128 * 4, 0.0f));
        const float wvp[16] = {2.0f / kSize, 0, 0, -1, 0, -2.0f / kSize, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1};
        std::memcpy(&retail_cb[1][4 * 4], wvp, sizeof(wvp));
        if (scene_projection)
        {
            // Authored sw4_2d_emp_dpad: worldMatrix cb3[0..2],
            // viewProjectionMatrix cb0[36..39]. Its input is physical pixels.
            const float identity[16] = {1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1};
            std::memcpy(&retail_cb[3][0], identity, sizeof(identity));
            std::memcpy(&retail_cb[0][36 * 4], wvp, sizeof(wvp));
        }
        std::vector<float> material_cb(std::max<std::size_t>(constants.size(), 1) * 4, 0.0f);
        for (std::size_t i = 0; i < constants.size(); ++i)
        {
            const float* value = constants[i].name == sweep ? swept : constants[i].value;
            std::memcpy(&retail_cb[constants[i].buffer][constants[i].reg * 4], value, 16);
            std::memcpy(&material_cb[i * 4], value, 16);
        }
        auto make_cb = [&](const std::vector<float>& data) {
            D3D11_BUFFER_DESC desc{static_cast<UINT>((data.size() * 4 + 15) / 16 * 16), D3D11_USAGE_DEFAULT, D3D11_BIND_CONSTANT_BUFFER, 0, 0, 0};
            D3D11_SUBRESOURCE_DATA init{data.data(), 0, 0};
            ComPtr<ID3D11Buffer> buffer;
            check(device->CreateBuffer(&desc, &init, &buffer), "cbuffer");
            return buffer;
        };
        std::vector<ComPtr<ID3D11Buffer>> retail_buffers_gpu;
        for (const auto& data : retail_cb) retail_buffers_gpu.push_back(make_cb(data));
        auto material_buffer = make_cb(material_cb);

        auto render = [&](bool material_layout_pass, ID3D11PixelShader* ps) {
            const float clear[4] = {0, 0, 0, 0};
            context->ClearRenderTargetView(rtv.Get(), clear);
            ID3D11RenderTargetView* rtvs[] = {rtv.Get()};
            context->OMSetRenderTargets(1, rtvs, nullptr);
            D3D11_VIEWPORT viewport{0, 0, kSize, kSize, 0, 1};
            context->RSSetViewports(1, &viewport);
            context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
            const bool vertex_buffer_pass = !material_layout_pass && !retail_vs_path.empty();
            context->IASetInputLayout(vertex_buffer_pass ? retail_layout_input.Get() : nullptr);
            const UINT stride = 36, offset = 0;
            ID3D11Buffer* vb = vertex_buffer_pass ? vertex_buffer.Get() : nullptr;
            context->IASetVertexBuffers(0, 1, &vb, &stride, &offset);
            context->VSSetShader(material_layout_pass ? material_vs_shader.Get() : retail_vs.Get(), nullptr, 0);
            context->PSSetShader(ps, nullptr, 0);
            ID3D11Buffer* none[4] = {};
            context->PSSetConstantBuffers(0, 4, none);
            context->VSSetConstantBuffers(0, 4, none);
            if (material_layout_pass)
            {
                ID3D11Buffer* cb = material_buffer.Get();
                context->PSSetConstantBuffers(1, 1, &cb);
                context->VSSetConstantBuffers(1, 1, &cb);
            }
            else
            {
                ID3D11Buffer* cbs[4] = {retail_buffers_gpu[0].Get(), retail_buffers_gpu[1].Get(), retail_buffers_gpu[2].Get(), retail_buffers_gpu[3].Get()};
                context->PSSetConstantBuffers(0, 4, cbs);
                context->VSSetConstantBuffers(0, 4, cbs);
            }
            ID3D11ShaderResourceView* no_views[8] = {};
            context->PSSetShaderResources(0, 8, no_views);
            for (std::size_t i = 0; i < textures.size(); ++i)
            {
                ID3D11ShaderResourceView* view = views[i].Get();
                ID3D11SamplerState* state = sampler.Get();
                const UINT t = material_layout_pass ? static_cast<UINT>(i) : static_cast<UINT>(textures[i].texture);
                const UINT s = material_layout_pass ? static_cast<UINT>(i) : static_cast<UINT>(textures[i].sampler);
                context->PSSetShaderResources(t, 1, &view);
                context->PSSetSamplers(s, 1, &state);
            }
            context->Draw(4, 0);
            context->CopyResource(staging.Get(), target.Get());
            D3D11_MAPPED_SUBRESOURCE mapped{};
            check(context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &mapped), "map");
            std::vector<std::uint32_t> pixels(kSize * kSize * 4);
            for (UINT y = 0; y < kSize; ++y)
                std::memcpy(&pixels[y * kSize * 4], static_cast<const std::uint8_t*>(mapped.pData) + y * mapped.RowPitch, kSize * 16);
            context->Unmap(staging.Get(), 0);
            return pixels;
        };
        const auto retail = render(false, retail_ps.Get());
        const auto transcribed = render(false, transcribed_ps.Get());
        const auto material = render(true, material_ps.Get());
        auto compare = [&](const std::vector<std::uint32_t>& other, const char* name) {
            std::size_t differing = 0;
            std::uint32_t worst_ulp = 0;
            for (std::size_t i = 0; i < retail.size(); ++i)
            {
                if (retail[i] == other[i]) continue;
                ++differing;
                const std::int64_t a = static_cast<std::int32_t>(retail[i]), b = static_cast<std::int32_t>(other[i]);
                worst_ulp = std::max<std::uint32_t>(worst_ulp, static_cast<std::uint32_t>(std::llabs(a - b)));
            }
            std::printf("  t=%-9g %-11s %zu/%zu components differ from retail (max %u ulp)\n", time, name, differing, retail.size(), worst_ulp);
            if (differing != 0) ++failures;
        };
        compare(transcribed, "transcribed");
        compare(material, "material");
    }
    std::printf(failures == 0 ? "PASS: bit-identical to the retail program\n" : "FAIL: %d comparison(s) differ\n", failures);
    return failures == 0 ? 0 : 1;
}
