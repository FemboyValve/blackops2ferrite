// GPU admission only: original SM4 DXBC, original packed code-mesh inputs,
// and census-authenticated fixed states. No shader rewriting and no WARP.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d12.h>
#include <d3d12sdklayers.h>
#include <d3dcompiler.h>
#include <d3d11shader.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <iomanip>
#include <iterator>
#include <sstream>
#include <string>
#include <vector>
#include <climits>
using Microsoft::WRL::ComPtr;

static std::vector<char> read(const std::filesystem::path& path) {
    std::ifstream stream(path, std::ios::binary);
    if (!stream) throw std::runtime_error("Cannot read shader program");
    return {std::istreambuf_iterator<char>(stream), {}};
}
static void require(HRESULT hr, const char* operation) {
    if (FAILED(hr)) { std::cerr << operation << " HRESULT=0x" << std::hex << static_cast<unsigned>(hr) << '\n';
        throw std::runtime_error(operation); }
}
static void diagnostics(ID3D12InfoQueue* queue) {
    if (!queue) return;
    for (UINT64 i=0; i<queue->GetNumStoredMessagesAllowedByRetrievalFilter(); ++i) {
        SIZE_T length=0; queue->GetMessage(i, nullptr, &length);
        std::vector<char> bytes(length);
        auto* message=reinterpret_cast<D3D12_MESSAGE*>(bytes.data());
        if (SUCCEEDED(queue->GetMessage(i,message,&length)))
            std::cout << "DIAGNOSTIC id=" << message->ID << " severity=" << message->Severity << ' '
                      << message->pDescription << '\n';
    }
    queue->ClearStoredMessages();
}
static std::vector<D3D12_INPUT_ELEMENT_DESC> inputs(const std::vector<char>& program,
    std::vector<std::string>& names) {
    ComPtr<ID3D11ShaderReflection> reflection;
    require(D3DReflect(program.data(),program.size(),IID_PPV_ARGS(&reflection)),"D3DReflect");
    D3D11_SHADER_DESC shader{}; require(reflection->GetDesc(&shader),"Shader desc");
    names.reserve(shader.InputParameters);
    std::vector<D3D12_INPUT_ELEMENT_DESC> result;
    for (UINT i=0;i<shader.InputParameters;++i) {
        D3D11_SIGNATURE_PARAMETER_DESC p{}; require(reflection->GetInputParameterDesc(i,&p),"Vertex signature");
        if (p.SystemValueType!=D3D_NAME_UNDEFINED) continue;
        if (p.SemanticIndex!=0) throw std::runtime_error("Unsupported source semantic index");
        DXGI_FORMAT format; UINT offset;
        std::string semantic=p.SemanticName;
        // VERTDECL_GENERIC source table: position float4 @0, color @16,
        // half UV @20, NORMAL packed UNORM @28 (32-byte stream).
        // The source table is authoritative over recovered struct field names.
        if (semantic=="POSITION") {format=DXGI_FORMAT_R32G32B32A32_FLOAT;offset=0;}
        else if(semantic=="COLOR") {format=DXGI_FORMAT_R8G8B8A8_UNORM;offset=16;}
        else if(semantic=="TEXCOORD") {format=DXGI_FORMAT_R16G16_FLOAT;offset=20;}
        else if(semantic=="NORMAL") {format=DXGI_FORMAT_R10G10B10A2_UNORM;offset=28;}
        else throw std::runtime_error("Unsupported source semantic");
        names.push_back(semantic);
        result.push_back({names.back().c_str(),0,format,0,offset,D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA,0});
    }
    return result;
}
int wmain(int argc,wchar_t** argv) try {
    if (argc!=3) throw std::runtime_error("Usage: fx_d3d12_admission manifest.tsv program_directory");
    ComPtr<ID3D12Debug> debug;
    HRESULT debugStatus=D3D12GetDebugInterface(IID_PPV_ARGS(&debug));
    if (SUCCEEDED(debugStatus)) debug->EnableDebugLayer();
    std::cout << "DEBUG_LAYER HRESULT=0x" << std::hex << static_cast<unsigned>(debugStatus) << '\n';
    ComPtr<IDXGIFactory6> factory; require(CreateDXGIFactory2(0,IID_PPV_ARGS(&factory)),"DXGI factory");
    ComPtr<IDXGIAdapter1> selected;
    ComPtr<ID3D12Device> device;
    for (UINT i=0;;++i) {
        ComPtr<IDXGIAdapter1> adapter;
        HRESULT hr=factory->EnumAdapterByGpuPreference(i,DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE,IID_PPV_ARGS(&adapter));
        if (hr==DXGI_ERROR_NOT_FOUND) break;
        require(hr,"Enumerate hardware adapter");
        DXGI_ADAPTER_DESC1 desc{}; adapter->GetDesc1(&desc);
        if (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) continue;
        hr=D3D12CreateDevice(adapter.Get(),D3D_FEATURE_LEVEL_11_0,IID_PPV_ARGS(&device));
        std::wcout << L"ADAPTER " << desc.Description << L" vendor=" << std::hex << desc.VendorId
                   << L" device=" << desc.DeviceId << L" luid=" << desc.AdapterLuid.HighPart << L":"
                   << desc.AdapterLuid.LowPart << L" create=0x" << static_cast<unsigned>(hr) << L'\n';
        if (SUCCEEDED(hr)) {selected=adapter;break;}
    }
    if (!device) throw std::runtime_error("No real hardware D3D12 device; software fallback forbidden");
    ComPtr<ID3D12InfoQueue> queue; device.As(&queue);
    D3D12_ROOT_PARAMETER parameters[5]{};
    for (UINT i=0;i<4;++i) {parameters[i].ParameterType=D3D12_ROOT_PARAMETER_TYPE_CBV;
        parameters[i].Descriptor={i,0};parameters[i].ShaderVisibility=D3D12_SHADER_VISIBILITY_ALL;}
    D3D12_DESCRIPTOR_RANGE resources{D3D12_DESCRIPTOR_RANGE_TYPE_SRV,128,0,0,0};
    parameters[4].ParameterType=D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
    parameters[4].DescriptorTable={1,&resources};parameters[4].ShaderVisibility=D3D12_SHADER_VISIBILITY_ALL;
    D3D12_STATIC_SAMPLER_DESC samplers[16]{};
    for(UINT i=0;i<16;++i) {auto& s=samplers[i];s.Filter=D3D12_FILTER_MIN_MAG_MIP_LINEAR;
        s.AddressU=s.AddressV=s.AddressW=D3D12_TEXTURE_ADDRESS_MODE_WRAP;s.MaxAnisotropy=1;
        s.ComparisonFunc=D3D12_COMPARISON_FUNC_ALWAYS;s.MaxLOD=D3D12_FLOAT32_MAX;
        s.ShaderRegister=i;s.ShaderVisibility=D3D12_SHADER_VISIBILITY_ALL;}
    D3D12_ROOT_SIGNATURE_DESC rootDesc{5,parameters,16,samplers,D3D12_ROOT_SIGNATURE_FLAG_ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT};
    ComPtr<ID3DBlob> serialized,errors;
    require(D3D12SerializeRootSignature(&rootDesc,D3D_ROOT_SIGNATURE_VERSION_1,&serialized,&errors),"Serialize root signature");
    ComPtr<ID3D12RootSignature> root;
    require(device->CreateRootSignature(0,serialized->GetBufferPointer(),serialized->GetBufferSize(),IID_PPV_ARGS(&root)),"Create root signature");
    diagnostics(queue.Get());
    std::ifstream manifest{std::filesystem::path(argv[1])};
    if(!manifest) throw std::runtime_error("Cannot read manifest");
    unsigned tested=0,rejected=0;
    std::string line;
    while(std::getline(manifest,line)) {
        std::istringstream row(line);std::string name,vsName,psName;UINT bits0,bits1;
        if(!(row>>name>>vsName>>psName>>std::hex>>bits0>>bits1)) throw std::runtime_error("Malformed manifest row");
        if((bits0!=0x19288165 && bits0!=0x19218922) || bits1!=0xc)
            throw std::runtime_error("Unexpected source state; extend authenticated decoder first");
        auto vs=read(std::filesystem::path(argv[2])/vsName);
        auto ps=read(std::filesystem::path(argv[2])/psName);
        std::vector<std::string> names;auto declaration=inputs(vs,names);
        for(auto depth:{DXGI_FORMAT_D24_UNORM_S8_UINT,DXGI_FORMAT_D32_FLOAT}) {
            D3D12_GRAPHICS_PIPELINE_STATE_DESC d{};d.pRootSignature=root.Get();
            d.VS={vs.data(),vs.size()};d.PS={ps.data(),ps.size()};
            d.InputLayout={declaration.data(),static_cast<UINT>(declaration.size())};
            auto& b=d.BlendState.RenderTarget[0];b.BlendEnable=TRUE;
            b.SrcBlend=bits0==0x19288165?D3D12_BLEND_SRC_ALPHA:D3D12_BLEND_ONE;
            b.DestBlend=bits0==0x19288165?D3D12_BLEND_INV_SRC_ALPHA:D3D12_BLEND_ONE;
            b.BlendOp=b.BlendOpAlpha=D3D12_BLEND_OP_ADD;
            b.SrcBlendAlpha=bits0==0x19288165?D3D12_BLEND_INV_DEST_ALPHA:D3D12_BLEND_ZERO;
            b.DestBlendAlpha=D3D12_BLEND_ONE;b.RenderTargetWriteMask=D3D12_COLOR_WRITE_ENABLE_ALL;
            b.LogicOp=D3D12_LOGIC_OP_NOOP;
            d.SampleMask=UINT_MAX;d.RasterizerState.FillMode=D3D12_FILL_MODE_SOLID;
            d.RasterizerState.CullMode=D3D12_CULL_MODE_BACK;d.RasterizerState.DepthClipEnable=TRUE;
            d.DepthStencilState.DepthEnable=TRUE;d.DepthStencilState.DepthWriteMask=D3D12_DEPTH_WRITE_MASK_ZERO;
            d.DepthStencilState.DepthFunc=D3D12_COMPARISON_FUNC_LESS_EQUAL;
            auto stencil=D3D12_DEPTH_STENCILOP_DESC{D3D12_STENCIL_OP_KEEP,D3D12_STENCIL_OP_KEEP,D3D12_STENCIL_OP_KEEP,D3D12_COMPARISON_FUNC_ALWAYS};
            d.DepthStencilState.FrontFace=d.DepthStencilState.BackFace=stencil;
            d.PrimitiveTopologyType=D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE;
            d.NumRenderTargets=1;d.RTVFormats[0]=DXGI_FORMAT_R16G16B16A16_FLOAT;
            d.DSVFormat=depth;d.SampleDesc.Count=1;
            ComPtr<ID3D12PipelineState> pso;
            HRESULT hr=device->CreateGraphicsPipelineState(&d,IID_PPV_ARGS(&pso));
            ++tested;if(FAILED(hr))++rejected;
            std::cout<<"PSO "<<name<<" VS="<<vsName<<" PS="<<psName<<" bits="<<std::hex<<bits0<<'/'<<bits1
                <<" depth="<<depth<<" HRESULT=0x"<<static_cast<unsigned>(hr)<<" "<<(SUCCEEDED(hr)?"ACCEPTED":"REJECTED")<<'\n';
            diagnostics(queue.Get());
        }
    }
    std::cout<<"RESULT tested="<<std::dec<<tested<<" rejected="<<rejected<<'\n';
    return tested && !rejected?0:1;
} catch(const std::exception& e) {std::cerr<<"FIXTURE_FAILURE "<<e.what()<<'\n';return 2;}
