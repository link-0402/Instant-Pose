using System.Runtime.InteropServices;

namespace InstantPose.Graphics;

/// <summary>
/// Minimal, zero-dependency x64 D3D11 / DXGI / D3DCompile COM vtable interop verified against Windows SDK 10.0.28000.0 headers.
/// Pure Win32/COM: compiled into both InstantPose and InstantPose.Tests (WARP GPU verification).
/// </summary>
internal static unsafe class D3D11Interop
{
    // Verified IDXGISwapChainVtbl slot indices (dxgi.h)
    public const int SwapChainPresentSlot = 8;
    public const int SwapChainGetBufferSlot = 9;
    public const int SwapChainGetDescSlot = 12;
    public const int SwapChainResizeBuffersSlot = 13;

    // Verified ID3D11DeviceContextVtbl slot indices (d3d11.h)
    public const int ContextOMSetRenderTargetsSlot = 33;

    // D3D11 constants (d3d11.h / d3dcommon.h)
    public const uint D3D11UsageDefault = 0;
    public const uint D3D11UsageStaging = 3;
    public const uint D3D11BindConstantBuffer = 0x4;
    public const uint D3D11BindShaderResource = 0x8;
    public const uint D3D11BindRenderTarget = 0x20;
    public const uint D3D11CpuAccessRead = 0x20000;
    public const uint D3D11MapRead = 1;
    public const uint D3D11SrvDimensionTexture2D = 4;
    public const uint D3D11SrvDimensionTexture3D = 8;
    public const uint D3D11RtvDimensionTexture2D = 4;
    public const uint D3D11FilterMinMagMipPoint = 0;
    public const uint D3D11FilterMinMagMipLinear = 0x15;
    public const uint D3D11TextureAddressClamp = 3;
    public const uint D3D11ComparisonNever = 1;
    public const uint D3D11BlendZero = 1;
    public const uint D3D11BlendOne = 2;
    public const uint D3D11BlendSrcAlpha = 5;
    public const uint D3D11BlendInvSrcAlpha = 6;
    public const uint D3D11BlendDestColor = 9;
    public const uint D3D11FillSolid = 3;
    public const uint D3D11CullNone = 1;
    public const uint D3D11PrimitiveTopologyTriangleList = 4;
    public const uint D3D11SdkVersion = 7;
    public const uint D3DDriverTypeWarp = 5;

    // DXGI_FORMAT values (dxgiformat.h)
    public const uint DxgiFormatUnknown = 0;
    public const uint DxgiFormatR16G16B16A16Float = 10;
    public const uint DxgiFormatR32G8X24Typeless = 19;
    public const uint DxgiFormatD32FloatS8X24Uint = 20;
    public const uint DxgiFormatR32FloatX8X24Typeless = 21;
    public const uint DxgiFormatR10G10B10A2Typeless = 23;
    public const uint DxgiFormatR10G10B10A2Unorm = 24;
    public const uint DxgiFormatR11G11B10Float = 26;
    public const uint DxgiFormatR8G8B8A8Typeless = 27;
    public const uint DxgiFormatR8G8B8A8Unorm = 28;
    public const uint DxgiFormatR8G8B8A8UnormSrgb = 29;
    public const uint DxgiFormatR16G16Float = 34;
    public const uint DxgiFormatR32Typeless = 39;
    public const uint DxgiFormatD32Float = 40;
    public const uint DxgiFormatR32Float = 41;
    public const uint DxgiFormatR24G8Typeless = 44;
    public const uint DxgiFormatD24UnormS8Uint = 45;
    public const uint DxgiFormatR24UnormX8Typeless = 46;
    public const uint DxgiFormatR16Typeless = 53;
    public const uint DxgiFormatR16Float = 54;
    public const uint DxgiFormatD16Unorm = 55;
    public const uint DxgiFormatR16Unorm = 56;
    public const uint DxgiFormatB8G8R8A8Unorm = 87;
    public const uint DxgiFormatB8G8R8A8Typeless = 90;
    public const uint DxgiFormatB8G8R8A8UnormSrgb = 91;

    public static readonly Guid IidID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    [StructLayout(LayoutKind.Sequential)]
    public struct DxgiSampleDesc
    {
        public uint Count;
        public uint Quality;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11Texture2DDesc
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public DxgiSampleDesc SampleDesc;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11Texture3DDesc
    {
        public uint Width;
        public uint Height;
        public uint Depth;
        public uint MipLevels;
        public uint Format;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11BufferDesc
    {
        public uint ByteWidth;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
        public uint StructureByteStride;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11SubresourceData
    {
        public nint SysMem;
        public uint SysMemPitch;
        public uint SysMemSlicePitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11MappedSubresource
    {
        public nint Data;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11ShaderResourceViewDesc
    {
        public uint Format;
        public uint ViewDimension;
        public uint MostDetailedMip;
        public uint MipLevels;
        public uint Reserved0;
        public uint Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11RenderTargetViewDesc
    {
        public uint Format;
        public uint ViewDimension;
        public uint MipSlice;
        public uint Reserved0;
        public uint Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11RenderTargetBlendDesc
    {
        public int BlendEnable;
        public uint SrcBlend;
        public uint DestBlend;
        public uint BlendOp;
        public uint SrcBlendAlpha;
        public uint DestBlendAlpha;
        public uint BlendOpAlpha;
        public byte RenderTargetWriteMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11BlendDesc
    {
        public int AlphaToCoverageEnable;
        public int IndependentBlendEnable;
        public D3D11RenderTargetBlendDesc Rt0;
        public D3D11RenderTargetBlendDesc Rt1;
        public D3D11RenderTargetBlendDesc Rt2;
        public D3D11RenderTargetBlendDesc Rt3;
        public D3D11RenderTargetBlendDesc Rt4;
        public D3D11RenderTargetBlendDesc Rt5;
        public D3D11RenderTargetBlendDesc Rt6;
        public D3D11RenderTargetBlendDesc Rt7;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11DepthStencilOpDesc
    {
        public uint StencilFailOp;
        public uint StencilDepthFailOp;
        public uint StencilPassOp;
        public uint StencilFunc;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11DepthStencilDesc
    {
        public int DepthEnable;
        public uint DepthWriteMask;
        public uint DepthFunc;
        public int StencilEnable;
        public byte StencilReadMask;
        public byte StencilWriteMask;
        public D3D11DepthStencilOpDesc FrontFace;
        public D3D11DepthStencilOpDesc BackFace;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11RasterizerDesc
    {
        public uint FillMode;
        public uint CullMode;
        public int FrontCounterClockwise;
        public int DepthBias;
        public float DepthBiasClamp;
        public float SlopeScaledDepthBias;
        public int DepthClipEnable;
        public int ScissorEnable;
        public int MultisampleEnable;
        public int AntialiasedLineEnable;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11SamplerDesc
    {
        public uint Filter;
        public uint AddressU;
        public uint AddressV;
        public uint AddressW;
        public float MipLODBias;
        public uint MaxAnisotropy;
        public uint ComparisonFunc;
        public float Border0;
        public float Border1;
        public float Border2;
        public float Border3;
        public float MinLOD;
        public float MaxLOD;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11Viewport
    {
        public float TopLeftX;
        public float TopLeftY;
        public float Width;
        public float Height;
        public float MinDepth;
        public float MaxDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    public static uint DepthSrvFormat(uint format) => format switch
    {
        DxgiFormatR32Typeless or DxgiFormatD32Float or DxgiFormatR32Float => DxgiFormatR32Float,
        DxgiFormatR32G8X24Typeless or DxgiFormatD32FloatS8X24Uint or DxgiFormatR32FloatX8X24Typeless => DxgiFormatR32FloatX8X24Typeless,
        DxgiFormatR24G8Typeless or DxgiFormatD24UnormS8Uint or DxgiFormatR24UnormX8Typeless => DxgiFormatR24UnormX8Typeless,
        DxgiFormatR16Typeless or DxgiFormatD16Unorm or DxgiFormatR16Unorm => DxgiFormatR16Unorm,
        DxgiFormatR16Float => DxgiFormatR16Float,
        _ => DxgiFormatUnknown,
    };

    public static uint NonTypelessColorFormat(uint format) => format switch
    {
        DxgiFormatR8G8B8A8Typeless => DxgiFormatR8G8B8A8Unorm,
        DxgiFormatB8G8R8A8Typeless => DxgiFormatB8G8R8A8Unorm,
        DxgiFormatR10G10B10A2Typeless => DxgiFormatR10G10B10A2Unorm,
        _ => format,
    };

    public static uint NonSrgbColorFormat(uint format) => format switch
    {
        DxgiFormatR8G8B8A8Typeless or DxgiFormatR8G8B8A8UnormSrgb => DxgiFormatR8G8B8A8Unorm,
        DxgiFormatB8G8R8A8Typeless or DxgiFormatB8G8R8A8UnormSrgb => DxgiFormatB8G8R8A8Unorm,
        DxgiFormatR10G10B10A2Typeless => DxgiFormatR10G10B10A2Unorm,
        _ => format,
    };

    public static nint VtblSlot(nint comObj, int slot) => (*(nint**)comObj)[slot];

    public static uint AddRef(nint comObj)
    {
        if (comObj == 0) return 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, uint>)VtblSlot(comObj, 1);
        return fn(comObj);
    }

    public static uint SafeRelease(ref nint comObj)
    {
        var p = comObj;
        if (p == 0) return 0;
        comObj = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, uint>)VtblSlot(p, 2);
        return fn(p);
    }

    public static void ViewGetResource(nint view, out nint resource)
    {
        nint res = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint*, void>)VtblSlot(view, 7);
        fn(view, &res);
        resource = res;
    }

    public static void Texture2DGetDesc(nint tex, out D3D11Texture2DDesc desc)
    {
        D3D11Texture2DDesc local = default;
        var fn = (delegate* unmanaged[Stdcall]<nint, D3D11Texture2DDesc*, void>)VtblSlot(tex, 10);
        fn(tex, &local);
        desc = local;
    }

    public static int SwapChainGetBuffer(nint swapChain, uint buffer, in Guid iid, out nint surface)
    {
        var guid = iid;
        nint surf = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)VtblSlot(swapChain, SwapChainGetBufferSlot);
        var hr = fn(swapChain, buffer, &guid, &surf);
        surface = surf;
        return hr;
    }

    public static int DeviceCreateBuffer(nint dev, in D3D11BufferDesc desc, D3D11SubresourceData* initialData, out nint buffer)
    {
        var d = desc;
        nint b = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, D3D11BufferDesc*, D3D11SubresourceData*, nint*, int>)VtblSlot(dev, 3);
        var hr = fn(dev, &d, initialData, &b);
        buffer = b;
        return hr;
    }

    public static int DeviceCreateTexture2D(nint dev, in D3D11Texture2DDesc desc, D3D11SubresourceData* initialData, out nint tex)
    {
        var d = desc;
        nint t = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, D3D11Texture2DDesc*, D3D11SubresourceData*, nint*, int>)VtblSlot(dev, 5);
        var hr = fn(dev, &d, initialData, &t);
        tex = t;
        return hr;
    }

    public static int DeviceCreateTexture3D(nint dev, in D3D11Texture3DDesc desc, D3D11SubresourceData* initialData, out nint tex)
    {
        var d = desc;
        nint t = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, D3D11Texture3DDesc*, D3D11SubresourceData*, nint*, int>)VtblSlot(dev, 6);
        var hr = fn(dev, &d, initialData, &t);
        tex = t;
        return hr;
    }

    public static int DeviceCreateShaderResourceView(nint dev, nint resource, D3D11ShaderResourceViewDesc* desc, out nint srv)
    {
        nint s = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, D3D11ShaderResourceViewDesc*, nint*, int>)VtblSlot(dev, 7);
        var hr = fn(dev, resource, desc, &s);
        srv = s;
        return hr;
    }

    public static int DeviceCreateRenderTargetView(nint dev, nint resource, D3D11RenderTargetViewDesc* desc, out nint rtv)
    {
        nint r = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, D3D11RenderTargetViewDesc*, nint*, int>)VtblSlot(dev, 9);
        var hr = fn(dev, resource, desc, &r);
        rtv = r;
        return hr;
    }

    public static int DeviceCreateVertexShader(nint dev, nint bytecode, nuint len, nint linkage, out nint vs)
    {
        nint s = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, nuint, nint, nint*, int>)VtblSlot(dev, 12);
        var hr = fn(dev, bytecode, len, linkage, &s);
        vs = s;
        return hr;
    }

    public static int DeviceCreatePixelShader(nint dev, nint bytecode, nuint len, nint linkage, out nint ps)
    {
        nint s = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, nuint, nint, nint*, int>)VtblSlot(dev, 15);
        var hr = fn(dev, bytecode, len, linkage, &s);
        ps = s;
        return hr;
    }

    public static int DeviceCreateBlendState(nint dev, in D3D11BlendDesc desc, out nint state)
    {
        var d = desc;
        nint s = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, D3D11BlendDesc*, nint*, int>)VtblSlot(dev, 20);
        var hr = fn(dev, &d, &s);
        state = s;
        return hr;
    }

    public static int DeviceCreateDepthStencilState(nint dev, in D3D11DepthStencilDesc desc, out nint state)
    {
        var d = desc;
        nint s = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, D3D11DepthStencilDesc*, nint*, int>)VtblSlot(dev, 21);
        var hr = fn(dev, &d, &s);
        state = s;
        return hr;
    }

    public static int DeviceCreateRasterizerState(nint dev, in D3D11RasterizerDesc desc, out nint state)
    {
        var d = desc;
        nint s = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, D3D11RasterizerDesc*, nint*, int>)VtblSlot(dev, 22);
        var hr = fn(dev, &d, &s);
        state = s;
        return hr;
    }

    public static int DeviceCreateSamplerState(nint dev, in D3D11SamplerDesc desc, out nint state)
    {
        var d = desc;
        nint s = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, D3D11SamplerDesc*, nint*, int>)VtblSlot(dev, 23);
        var hr = fn(dev, &d, &s);
        state = s;
        return hr;
    }

    public static void ContextVSSetConstantBuffers(nint ctx, uint startSlot, uint numBuffers, nint* buffers) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VtblSlot(ctx, 7))(ctx, startSlot, numBuffers, buffers);

    public static void ContextPSSetShaderResources(nint ctx, uint startSlot, uint numViews, nint* srvs) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VtblSlot(ctx, 8))(ctx, startSlot, numViews, srvs);

    public static void ContextPSSetShader(nint ctx, nint ps, nint* classInstances, uint numClassInstances) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)VtblSlot(ctx, 9))(ctx, ps, classInstances, numClassInstances);

    public static void ContextPSSetSamplers(nint ctx, uint startSlot, uint numSamplers, nint* samplers) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VtblSlot(ctx, 10))(ctx, startSlot, numSamplers, samplers);

    public static void ContextVSSetShader(nint ctx, nint vs, nint* classInstances, uint numClassInstances) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)VtblSlot(ctx, 11))(ctx, vs, classInstances, numClassInstances);

    public static void ContextDraw(nint ctx, uint vertexCount, uint startVertexLocation) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, void>)VtblSlot(ctx, 13))(ctx, vertexCount, startVertexLocation);

    public static int ContextMap(nint ctx, nint resource, uint subresource, uint mapType, uint mapFlags, out D3D11MappedSubresource mapped)
    {
        D3D11MappedSubresource local = default;
        var hr = ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, D3D11MappedSubresource*, int>)VtblSlot(ctx, 14))(
            ctx, resource, subresource, mapType, mapFlags, &local);
        mapped = local;
        return hr;
    }

    public static void ContextUnmap(nint ctx, nint resource, uint subresource) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)VtblSlot(ctx, 15))(ctx, resource, subresource);

    public static void ContextPSSetConstantBuffers(nint ctx, uint startSlot, uint numBuffers, nint* buffers) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VtblSlot(ctx, 16))(ctx, startSlot, numBuffers, buffers);

    public static void ContextIASetInputLayout(nint ctx, nint inputLayout) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)VtblSlot(ctx, 17))(ctx, inputLayout);

    public static void ContextIASetVertexBuffers(nint ctx, uint startSlot, uint numBuffers, nint* buffers, uint* strides, uint* offsets) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, uint*, uint*, void>)VtblSlot(ctx, 18))(ctx, startSlot, numBuffers, buffers, strides, offsets);

    public static void ContextIASetIndexBuffer(nint ctx, nint indexBuffer, uint format, uint offset) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, void>)VtblSlot(ctx, 19))(ctx, indexBuffer, format, offset);

    public static void ContextDrawInstanced(nint ctx, uint vertexCountPerInstance, uint instanceCount, uint startVertexLocation, uint startInstanceLocation) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, void>)VtblSlot(ctx, 21))(
            ctx, vertexCountPerInstance, instanceCount, startVertexLocation, startInstanceLocation);

    public static void ContextGSSetShader(nint ctx, nint gs, nint* classInstances, uint numClassInstances) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)VtblSlot(ctx, 23))(ctx, gs, classInstances, numClassInstances);

    public static void ContextIASetPrimitiveTopology(nint ctx, uint topology) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, void>)VtblSlot(ctx, 24))(ctx, topology);

    public static void ContextVSSetShaderResources(nint ctx, uint startSlot, uint numViews, nint* srvs) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VtblSlot(ctx, 25))(ctx, startSlot, numViews, srvs);

    public static void ContextVSSetSamplers(nint ctx, uint startSlot, uint numSamplers, nint* samplers) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VtblSlot(ctx, 26))(ctx, startSlot, numSamplers, samplers);

    public static void ContextOMSetRenderTargets(nint ctx, uint numViews, nint* rtvs, nint dsv) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, nint*, nint, void>)VtblSlot(ctx, ContextOMSetRenderTargetsSlot))(ctx, numViews, rtvs, dsv);

    public static void ContextOMSetBlendState(nint ctx, nint blendState, float* blendFactor, uint sampleMask) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, float*, uint, void>)VtblSlot(ctx, 35))(ctx, blendState, blendFactor, sampleMask);

    public static void ContextOMSetDepthStencilState(nint ctx, nint depthStencilState, uint stencilRef) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)VtblSlot(ctx, 36))(ctx, depthStencilState, stencilRef);

    public static void ContextRSSetState(nint ctx, nint rasterizerState) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)VtblSlot(ctx, 43))(ctx, rasterizerState);

    public static void ContextRSSetViewports(nint ctx, uint numViewports, D3D11Viewport* viewports) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, D3D11Viewport*, void>)VtblSlot(ctx, 44))(ctx, numViewports, viewports);

    public static void ContextRSSetScissorRects(nint ctx, uint numRects, D3D11Rect* rects) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, D3D11Rect*, void>)VtblSlot(ctx, 45))(ctx, numRects, rects);

    public static void ContextCopySubresourceRegion(nint ctx, nint dstResource, uint dstSubresource, uint dstX, uint dstY, uint dstZ, nint srcResource, uint srcSubresource, nint srcBox) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, nint, void>)VtblSlot(ctx, 46))(
            ctx, dstResource, dstSubresource, dstX, dstY, dstZ, srcResource, srcSubresource, srcBox);

    public static void ContextCopyResource(nint ctx, nint dst, nint src) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)VtblSlot(ctx, 47))(ctx, dst, src);

    public static void ContextUpdateSubresource(nint ctx, nint dstResource, uint dstSubresource, nint dstBox, nint srcData, uint srcRowPitch, uint srcDepthPitch) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, nint, nint, uint, uint, void>)VtblSlot(ctx, 48))(
            ctx, dstResource, dstSubresource, dstBox, srcData, srcRowPitch, srcDepthPitch);

    public static void ContextClearRenderTargetView(nint ctx, nint rtv, float* colorRgba) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, float*, void>)VtblSlot(ctx, 50))(ctx, rtv, colorRgba);

    public static void ContextHSSetShader(nint ctx, nint hs, nint* classInstances, uint numClassInstances) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)VtblSlot(ctx, 60))(ctx, hs, classInstances, numClassInstances);

    public static void ContextDSSetShader(nint ctx, nint ds, nint* classInstances, uint numClassInstances) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)VtblSlot(ctx, 64))(ctx, ds, classInstances, numClassInstances);

    public static void ContextVSGetConstantBuffers(nint ctx, uint startSlot, uint numBuffers, nint* buffers) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VtblSlot(ctx, 72))(ctx, startSlot, numBuffers, buffers);

    public static void ContextPSGetShaderResources(nint ctx, uint startSlot, uint numViews, nint* srvs) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VtblSlot(ctx, 73))(ctx, startSlot, numViews, srvs);

    public static void ContextPSGetShader(nint ctx, nint* ps, nint* classInstances, uint* numClassInstances) =>
        ((delegate* unmanaged[Stdcall]<nint, nint*, nint*, uint*, void>)VtblSlot(ctx, 74))(ctx, ps, classInstances, numClassInstances);

    public static void ContextPSGetSamplers(nint ctx, uint startSlot, uint numSamplers, nint* samplers) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VtblSlot(ctx, 75))(ctx, startSlot, numSamplers, samplers);

    public static void ContextVSGetShader(nint ctx, nint* vs, nint* classInstances, uint* numClassInstances) =>
        ((delegate* unmanaged[Stdcall]<nint, nint*, nint*, uint*, void>)VtblSlot(ctx, 76))(ctx, vs, classInstances, numClassInstances);

    public static void ContextPSGetConstantBuffers(nint ctx, uint startSlot, uint numBuffers, nint* buffers) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VtblSlot(ctx, 77))(ctx, startSlot, numBuffers, buffers);

    public static void ContextIAGetInputLayout(nint ctx, nint* inputLayout) =>
        ((delegate* unmanaged[Stdcall]<nint, nint*, void>)VtblSlot(ctx, 78))(ctx, inputLayout);

    public static void ContextIAGetVertexBuffers(nint ctx, uint startSlot, uint numBuffers, nint* buffers, uint* strides, uint* offsets) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, uint*, uint*, void>)VtblSlot(ctx, 79))(ctx, startSlot, numBuffers, buffers, strides, offsets);

    public static void ContextIAGetIndexBuffer(nint ctx, nint* indexBuffer, uint* format, uint* offset) =>
        ((delegate* unmanaged[Stdcall]<nint, nint*, uint*, uint*, void>)VtblSlot(ctx, 80))(ctx, indexBuffer, format, offset);

    public static void ContextGSGetShader(nint ctx, nint* gs, nint* classInstances, uint* numClassInstances) =>
        ((delegate* unmanaged[Stdcall]<nint, nint*, nint*, uint*, void>)VtblSlot(ctx, 82))(ctx, gs, classInstances, numClassInstances);

    public static void ContextIAGetPrimitiveTopology(nint ctx, uint* topology) =>
        ((delegate* unmanaged[Stdcall]<nint, uint*, void>)VtblSlot(ctx, 83))(ctx, topology);

    public static void ContextVSGetShaderResources(nint ctx, uint startSlot, uint numViews, nint* srvs) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VtblSlot(ctx, 84))(ctx, startSlot, numViews, srvs);

    public static void ContextVSGetSamplers(nint ctx, uint startSlot, uint numSamplers, nint* samplers) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)VtblSlot(ctx, 85))(ctx, startSlot, numSamplers, samplers);

    public static void ContextOMGetRenderTargets(nint ctx, uint numViews, nint* rtvs, nint* dsv) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, nint*, nint*, void>)VtblSlot(ctx, 89))(ctx, numViews, rtvs, dsv);

    public static void ContextOMGetBlendState(nint ctx, nint* blendState, float* blendFactor, uint* sampleMask) =>
        ((delegate* unmanaged[Stdcall]<nint, nint*, float*, uint*, void>)VtblSlot(ctx, 91))(ctx, blendState, blendFactor, sampleMask);

    public static void ContextOMGetDepthStencilState(nint ctx, nint* depthStencilState, uint* stencilRef) =>
        ((delegate* unmanaged[Stdcall]<nint, nint*, uint*, void>)VtblSlot(ctx, 92))(ctx, depthStencilState, stencilRef);

    public static void ContextRSGetState(nint ctx, nint* rasterizerState) =>
        ((delegate* unmanaged[Stdcall]<nint, nint*, void>)VtblSlot(ctx, 94))(ctx, rasterizerState);

    public static void ContextRSGetViewports(nint ctx, uint* numViewports, D3D11Viewport* viewports) =>
        ((delegate* unmanaged[Stdcall]<nint, uint*, D3D11Viewport*, void>)VtblSlot(ctx, 95))(ctx, numViewports, viewports);

    public static void ContextRSGetScissorRects(nint ctx, uint* numRects, D3D11Rect* rects) =>
        ((delegate* unmanaged[Stdcall]<nint, uint*, D3D11Rect*, void>)VtblSlot(ctx, 96))(ctx, numRects, rects);

    public static void ContextHSGetShader(nint ctx, nint* hs, nint* classInstances, uint* numClassInstances) =>
        ((delegate* unmanaged[Stdcall]<nint, nint*, nint*, uint*, void>)VtblSlot(ctx, 98))(ctx, hs, classInstances, numClassInstances);

    public static void ContextDSGetShader(nint ctx, nint* ds, nint* classInstances, uint* numClassInstances) =>
        ((delegate* unmanaged[Stdcall]<nint, nint*, nint*, uint*, void>)VtblSlot(ctx, 102))(ctx, ds, classInstances, numClassInstances);

    public static nint BlobGetBufferPointer(nint blob) =>
        ((delegate* unmanaged[Stdcall]<nint, nint>)VtblSlot(blob, 3))(blob);

    public static nuint BlobGetBufferSize(nint blob) =>
        ((delegate* unmanaged[Stdcall]<nint, nuint>)VtblSlot(blob, 4))(blob);

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true)]
    public static extern int D3DCompile(
        nint pSrcData,
        nuint srcDataSize,
        [MarshalAs(UnmanagedType.LPStr)] string? pSourceName,
        nint pDefines,
        nint pInclude,
        [MarshalAs(UnmanagedType.LPStr)] string pEntrypoint,
        [MarshalAs(UnmanagedType.LPStr)] string pTarget,
        uint flags1,
        uint flags2,
        out nint ppCode,
        out nint ppErrorMsgs);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    public static extern int D3D11CreateDevice(
        nint pAdapter,
        uint driverType,
        nint software,
        uint flags,
        uint* pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out nint ppDevice,
        out uint pFeatureLevel,
        out nint ppImmediateContext);
}

/// <summary>
/// Captures the D3D11 pipeline slots touched by the fullscreen god-ray passes and restores + releases every COM reference on exit.
/// </summary>
internal unsafe struct D3D11StateBackup
{
    private const int MaxRtvs = 8;
    private const int MaxViewports = 16;
    private const int MaxClassInstances = 16;
    // The passes bind up to ten and clear them after.
    private const int SavedSrvs = 16;
    private const int SavedSamplers = 2;
    private const int SavedCbs = 2;
    private const int SavedVsSlots = 2;

    private fixed long rtvs[MaxRtvs];
    private nint dsv;
    private nint blendState;
    private fixed float blendFactor[4];
    private uint sampleMask;
    private nint depthStencilState;
    private uint stencilRef;
    private nint rasterizerState;
    private uint viewportCount;
    private fixed float viewports[MaxViewports * 6];
    private uint scissorCount;
    private fixed int scissors[MaxViewports * 4];
    private nint inputLayout;
    private uint topology;

    private nint vs;
    private fixed long vsCi[MaxClassInstances];
    private uint vsCiCount;
    private nint ps;
    private fixed long psCi[MaxClassInstances];
    private uint psCiCount;
    private nint gs;
    private fixed long gsCi[MaxClassInstances];
    private uint gsCiCount;
    private nint hs;
    private fixed long hsCi[MaxClassInstances];
    private uint hsCiCount;
    private nint ds;
    private fixed long dsCi[MaxClassInstances];
    private uint dsCiCount;

    private fixed long psSrvs[SavedSrvs];
    private fixed long psSamplers[SavedSamplers];
    private fixed long psCbs[SavedCbs];
    private fixed long vsSrvs[SavedVsSlots];
    private fixed long vsSamplers[SavedVsSlots];
    private fixed long vsCbs[SavedVsSlots];

    public static D3D11StateBackup Capture(nint ctx)
    {
        var b = new D3D11StateBackup
        {
            viewportCount = MaxViewports,
            scissorCount = MaxViewports,
            vsCiCount = MaxClassInstances,
            psCiCount = MaxClassInstances,
            gsCiCount = MaxClassInstances,
            hsCiCount = MaxClassInstances,
            dsCiCount = MaxClassInstances,
        };

        D3D11Interop.ContextOMGetRenderTargets(ctx, MaxRtvs, (nint*)b.rtvs, &b.dsv);
        D3D11Interop.ContextOMGetBlendState(ctx, &b.blendState, b.blendFactor, &b.sampleMask);
        D3D11Interop.ContextOMGetDepthStencilState(ctx, &b.depthStencilState, &b.stencilRef);
        D3D11Interop.ContextRSGetState(ctx, &b.rasterizerState);
        D3D11Interop.ContextRSGetViewports(ctx, &b.viewportCount, (D3D11Interop.D3D11Viewport*)b.viewports);
        D3D11Interop.ContextRSGetScissorRects(ctx, &b.scissorCount, (D3D11Interop.D3D11Rect*)b.scissors);
        D3D11Interop.ContextIAGetInputLayout(ctx, &b.inputLayout);
        D3D11Interop.ContextIAGetPrimitiveTopology(ctx, &b.topology);

        D3D11Interop.ContextVSGetShader(ctx, &b.vs, (nint*)b.vsCi, &b.vsCiCount);
        D3D11Interop.ContextPSGetShader(ctx, &b.ps, (nint*)b.psCi, &b.psCiCount);
        D3D11Interop.ContextGSGetShader(ctx, &b.gs, (nint*)b.gsCi, &b.gsCiCount);
        D3D11Interop.ContextHSGetShader(ctx, &b.hs, (nint*)b.hsCi, &b.hsCiCount);
        D3D11Interop.ContextDSGetShader(ctx, &b.ds, (nint*)b.dsCi, &b.dsCiCount);

        D3D11Interop.ContextPSGetShaderResources(ctx, 0, SavedSrvs, (nint*)b.psSrvs);
        D3D11Interop.ContextPSGetSamplers(ctx, 0, SavedSamplers, (nint*)b.psSamplers);
        D3D11Interop.ContextPSGetConstantBuffers(ctx, 0, SavedCbs, (nint*)b.psCbs);
        D3D11Interop.ContextVSGetShaderResources(ctx, 0, SavedVsSlots, (nint*)b.vsSrvs);
        D3D11Interop.ContextVSGetSamplers(ctx, 0, SavedVsSlots, (nint*)b.vsSamplers);
        D3D11Interop.ContextVSGetConstantBuffers(ctx, 0, SavedVsSlots, (nint*)b.vsCbs);

        return b;
    }

    public void RestoreAndRelease(nint ctx)
    {
        fixed (long* pRtvs = rtvs)
        {
            D3D11Interop.ContextOMSetRenderTargets(ctx, MaxRtvs, (nint*)pRtvs, dsv);
            for (var i = 0; i < MaxRtvs; i++)
            {
                var p = (nint)pRtvs[i];
                D3D11Interop.SafeRelease(ref p);
                pRtvs[i] = 0;
            }
        }
        D3D11Interop.SafeRelease(ref dsv);

        fixed (float* pBf = blendFactor)
            D3D11Interop.ContextOMSetBlendState(ctx, blendState, pBf, sampleMask);
        D3D11Interop.SafeRelease(ref blendState);

        D3D11Interop.ContextOMSetDepthStencilState(ctx, depthStencilState, stencilRef);
        D3D11Interop.SafeRelease(ref depthStencilState);

        D3D11Interop.ContextRSSetState(ctx, rasterizerState);
        D3D11Interop.SafeRelease(ref rasterizerState);

        fixed (float* pVp = viewports)
            D3D11Interop.ContextRSSetViewports(ctx, viewportCount, (D3D11Interop.D3D11Viewport*)pVp);
        fixed (int* pSc = scissors)
            D3D11Interop.ContextRSSetScissorRects(ctx, scissorCount, (D3D11Interop.D3D11Rect*)pSc);

        D3D11Interop.ContextIASetInputLayout(ctx, inputLayout);
        D3D11Interop.SafeRelease(ref inputLayout);
        D3D11Interop.ContextIASetPrimitiveTopology(ctx, topology);

        fixed (long* pCi = vsCi)
            RestoreStage(ctx, vs, pCi, vsCiCount, &D3D11Interop.ContextVSSetShader);
        D3D11Interop.SafeRelease(ref vs);

        fixed (long* pCi = psCi)
            RestoreStage(ctx, ps, pCi, psCiCount, &D3D11Interop.ContextPSSetShader);
        D3D11Interop.SafeRelease(ref ps);

        fixed (long* pCi = gsCi)
            RestoreStage(ctx, gs, pCi, gsCiCount, &D3D11Interop.ContextGSSetShader);
        D3D11Interop.SafeRelease(ref gs);

        fixed (long* pCi = hsCi)
            RestoreStage(ctx, hs, pCi, hsCiCount, &D3D11Interop.ContextHSSetShader);
        D3D11Interop.SafeRelease(ref hs);

        fixed (long* pCi = dsCi)
            RestoreStage(ctx, ds, pCi, dsCiCount, &D3D11Interop.ContextDSSetShader);
        D3D11Interop.SafeRelease(ref ds);

        fixed (long* pSrvs = psSrvs)
        {
            D3D11Interop.ContextPSSetShaderResources(ctx, 0, SavedSrvs, (nint*)pSrvs);
            for (var i = 0; i < SavedSrvs; i++)
            {
                var p = (nint)pSrvs[i];
                D3D11Interop.SafeRelease(ref p);
                pSrvs[i] = 0;
            }
        }
        fixed (long* pSmp = psSamplers)
        {
            D3D11Interop.ContextPSSetSamplers(ctx, 0, SavedSamplers, (nint*)pSmp);
            for (var i = 0; i < SavedSamplers; i++)
            {
                var p = (nint)pSmp[i];
                D3D11Interop.SafeRelease(ref p);
                pSmp[i] = 0;
            }
        }
        fixed (long* pCbs = psCbs)
        {
            D3D11Interop.ContextPSSetConstantBuffers(ctx, 0, SavedCbs, (nint*)pCbs);
            for (var i = 0; i < SavedCbs; i++)
            {
                var p = (nint)pCbs[i];
                D3D11Interop.SafeRelease(ref p);
                pCbs[i] = 0;
            }
        }
        fixed (long* pVsSrvs = vsSrvs)
        {
            D3D11Interop.ContextVSSetShaderResources(ctx, 0, SavedVsSlots, (nint*)pVsSrvs);
            for (var i = 0; i < SavedVsSlots; i++)
            {
                var p = (nint)pVsSrvs[i];
                D3D11Interop.SafeRelease(ref p);
                pVsSrvs[i] = 0;
            }
        }
        fixed (long* pVsSmp = vsSamplers)
        {
            D3D11Interop.ContextVSSetSamplers(ctx, 0, SavedVsSlots, (nint*)pVsSmp);
            for (var i = 0; i < SavedVsSlots; i++)
            {
                var p = (nint)pVsSmp[i];
                D3D11Interop.SafeRelease(ref p);
                pVsSmp[i] = 0;
            }
        }
        fixed (long* pVsCbs = vsCbs)
        {
            D3D11Interop.ContextVSSetConstantBuffers(ctx, 0, SavedVsSlots, (nint*)pVsCbs);
            for (var i = 0; i < SavedVsSlots; i++)
            {
                var p = (nint)pVsCbs[i];
                D3D11Interop.SafeRelease(ref p);
                pVsCbs[i] = 0;
            }
        }
    }

    private static void RestoreStage(nint ctx, nint shader, long* classInstances, uint count, delegate*<nint, nint, nint*, uint, void> setter)
    {
        var safeCount = Math.Min(count, (uint)MaxClassInstances);
        setter(ctx, shader, (nint*)classInstances, safeCount);
        for (var i = 0; i < safeCount; i++)
        {
            var p = (nint)classInstances[i];
            D3D11Interop.SafeRelease(ref p);
            classInstances[i] = 0;
        }
    }
}
