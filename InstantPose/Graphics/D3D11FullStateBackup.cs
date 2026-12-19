namespace InstantPose.Graphics;

/// <summary>
/// The pipeline state a draw in the middle of the game's frame can disturb, taken before it and put back after: IA input
/// layout, topology, vertex buffers 0-3 and index buffer; VS, PS, GS, HS and DS shaders; VS and PS constant buffers 0-13,
/// samplers 0-15 and shader resources 0-15; rasterizer state, viewports and scissor rects; blend state, factor and sample
/// mask; depth-stencil state and stencil ref. <see cref="D3D11StateBackup"/> (end of frame) keeps fewer slots and the render
/// targets. Render targets aren't kept here: the restore unbinds ours first (so the game's shader resources can go back on),
/// and the game's own OMSetRenderTargets right after binds its targets. Every reference the Get calls add is released.
/// </summary>
internal unsafe struct D3D11FullStateBackup
{
    private const int Cbs = 14;
    private const int Samplers = 16;
    private const int Srvs = 16;
    private const int VertexBuffers = 4;
    private const int MaxViewports = 16;
    private const int MaxClassInstances = 16;

    private nint inputLayout;
    private uint topology;
    private fixed long vertexBuffers[VertexBuffers];
    private fixed uint vertexStrides[VertexBuffers];
    private fixed uint vertexOffsets[VertexBuffers];
    private nint indexBuffer;
    private uint indexFormat;
    private uint indexOffset;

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

    private fixed long vsCbs[Cbs];
    private fixed long psCbs[Cbs];
    private fixed long vsSamplers[Samplers];
    private fixed long psSamplers[Samplers];
    private fixed long vsSrvs[Srvs];
    private fixed long psSrvs[Srvs];

    private nint rasterizerState;
    private uint viewportCount;
    private fixed float viewports[MaxViewports * 6];
    private uint scissorCount;
    private fixed int scissors[MaxViewports * 4];

    private nint blendState;
    private fixed float blendFactor[4];
    private uint sampleMask;
    private nint depthStencilState;
    private uint stencilRef;

    public static D3D11FullStateBackup Capture(nint ctx)
    {
        var b = new D3D11FullStateBackup
        {
            viewportCount = MaxViewports,
            scissorCount = MaxViewports,
            vsCiCount = MaxClassInstances,
            psCiCount = MaxClassInstances,
            gsCiCount = MaxClassInstances,
            hsCiCount = MaxClassInstances,
            dsCiCount = MaxClassInstances,
        };

        D3D11Interop.ContextIAGetInputLayout(ctx, &b.inputLayout);
        D3D11Interop.ContextIAGetPrimitiveTopology(ctx, &b.topology);
        D3D11Interop.ContextIAGetVertexBuffers(ctx, 0, VertexBuffers, (nint*)b.vertexBuffers, b.vertexStrides, b.vertexOffsets);
        D3D11Interop.ContextIAGetIndexBuffer(ctx, &b.indexBuffer, &b.indexFormat, &b.indexOffset);

        D3D11Interop.ContextVSGetShader(ctx, &b.vs, (nint*)b.vsCi, &b.vsCiCount);
        D3D11Interop.ContextPSGetShader(ctx, &b.ps, (nint*)b.psCi, &b.psCiCount);
        D3D11Interop.ContextGSGetShader(ctx, &b.gs, (nint*)b.gsCi, &b.gsCiCount);
        D3D11Interop.ContextHSGetShader(ctx, &b.hs, (nint*)b.hsCi, &b.hsCiCount);
        D3D11Interop.ContextDSGetShader(ctx, &b.ds, (nint*)b.dsCi, &b.dsCiCount);

        D3D11Interop.ContextVSGetConstantBuffers(ctx, 0, Cbs, (nint*)b.vsCbs);
        D3D11Interop.ContextPSGetConstantBuffers(ctx, 0, Cbs, (nint*)b.psCbs);
        D3D11Interop.ContextVSGetSamplers(ctx, 0, Samplers, (nint*)b.vsSamplers);
        D3D11Interop.ContextPSGetSamplers(ctx, 0, Samplers, (nint*)b.psSamplers);
        D3D11Interop.ContextVSGetShaderResources(ctx, 0, Srvs, (nint*)b.vsSrvs);
        D3D11Interop.ContextPSGetShaderResources(ctx, 0, Srvs, (nint*)b.psSrvs);

        D3D11Interop.ContextRSGetState(ctx, &b.rasterizerState);
        D3D11Interop.ContextRSGetViewports(ctx, &b.viewportCount, (D3D11Interop.D3D11Viewport*)b.viewports);
        D3D11Interop.ContextRSGetScissorRects(ctx, &b.scissorCount, (D3D11Interop.D3D11Rect*)b.scissors);

        D3D11Interop.ContextOMGetBlendState(ctx, &b.blendState, b.blendFactor, &b.sampleMask);
        D3D11Interop.ContextOMGetDepthStencilState(ctx, &b.depthStencilState, &b.stencilRef);
        return b;
    }

    public void RestoreAndRelease(nint ctx)
    {
        // Ours off first: a texture still bound as a render target can't go back on as a shader resource.
        D3D11Interop.ContextOMSetRenderTargets(ctx, 0, null, 0);

        D3D11Interop.ContextIASetInputLayout(ctx, inputLayout);
        D3D11Interop.SafeRelease(ref inputLayout);
        D3D11Interop.ContextIASetPrimitiveTopology(ctx, topology);
        fixed (long* pVb = vertexBuffers)
        fixed (uint* pStrides = vertexStrides)
        fixed (uint* pOffsets = vertexOffsets)
        {
            D3D11Interop.ContextIASetVertexBuffers(ctx, 0, VertexBuffers, (nint*)pVb, pStrides, pOffsets);
            ReleaseAll(pVb, VertexBuffers);
        }
        D3D11Interop.ContextIASetIndexBuffer(ctx, indexBuffer, indexFormat, indexOffset);
        D3D11Interop.SafeRelease(ref indexBuffer);

        fixed (long* pCi = vsCi)
            RestoreStage(ctx, ref vs, pCi, vsCiCount, &D3D11Interop.ContextVSSetShader);
        fixed (long* pCi = psCi)
            RestoreStage(ctx, ref ps, pCi, psCiCount, &D3D11Interop.ContextPSSetShader);
        fixed (long* pCi = gsCi)
            RestoreStage(ctx, ref gs, pCi, gsCiCount, &D3D11Interop.ContextGSSetShader);
        fixed (long* pCi = hsCi)
            RestoreStage(ctx, ref hs, pCi, hsCiCount, &D3D11Interop.ContextHSSetShader);
        fixed (long* pCi = dsCi)
            RestoreStage(ctx, ref ds, pCi, dsCiCount, &D3D11Interop.ContextDSSetShader);

        fixed (long* p = vsCbs)
            RestoreSlots(ctx, p, Cbs, &D3D11Interop.ContextVSSetConstantBuffers);
        fixed (long* p = psCbs)
            RestoreSlots(ctx, p, Cbs, &D3D11Interop.ContextPSSetConstantBuffers);
        fixed (long* p = vsSamplers)
            RestoreSlots(ctx, p, Samplers, &D3D11Interop.ContextVSSetSamplers);
        fixed (long* p = psSamplers)
            RestoreSlots(ctx, p, Samplers, &D3D11Interop.ContextPSSetSamplers);
        fixed (long* p = vsSrvs)
            RestoreSlots(ctx, p, Srvs, &D3D11Interop.ContextVSSetShaderResources);
        fixed (long* p = psSrvs)
            RestoreSlots(ctx, p, Srvs, &D3D11Interop.ContextPSSetShaderResources);

        D3D11Interop.ContextRSSetState(ctx, rasterizerState);
        D3D11Interop.SafeRelease(ref rasterizerState);
        fixed (float* pVp = viewports)
            D3D11Interop.ContextRSSetViewports(ctx, Math.Min(viewportCount, (uint)MaxViewports), (D3D11Interop.D3D11Viewport*)pVp);
        fixed (int* pSc = scissors)
            D3D11Interop.ContextRSSetScissorRects(ctx, Math.Min(scissorCount, (uint)MaxViewports), (D3D11Interop.D3D11Rect*)pSc);

        fixed (float* pBf = blendFactor)
            D3D11Interop.ContextOMSetBlendState(ctx, blendState, pBf, sampleMask);
        D3D11Interop.SafeRelease(ref blendState);
        D3D11Interop.ContextOMSetDepthStencilState(ctx, depthStencilState, stencilRef);
        D3D11Interop.SafeRelease(ref depthStencilState);
    }

    private static void RestoreStage(nint ctx, ref nint shader, long* classInstances, uint count, delegate*<nint, nint, nint*, uint, void> setter)
    {
        var safeCount = Math.Min(count, (uint)MaxClassInstances);
        setter(ctx, shader, (nint*)classInstances, safeCount);
        D3D11Interop.SafeRelease(ref shader);
        ReleaseAll(classInstances, (int)safeCount);
    }

    private static void RestoreSlots(nint ctx, long* items, int count, delegate*<nint, uint, uint, nint*, void> setter)
    {
        setter(ctx, 0, (uint)count, (nint*)items);
        ReleaseAll(items, count);
    }

    private static void ReleaseAll(long* items, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var p = (nint)items[i];
            D3D11Interop.SafeRelease(ref p);
            items[i] = 0;
        }
    }
}
