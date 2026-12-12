// Game bridge for FFXIV's inline bitmap font icons (common/font/gfdata.gfd + fonticon_ps5.tex).
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using PrimeChat.Core;

namespace PrimeChat.Game;

internal sealed class FontIconAtlas
{
    private const string GfdPath = "common/font/gfdata.gfd";
    private const string TexPathPrimary = "common/font/fonticon_ps5.tex";
    private const string TexPathFallback = "common/font/fonticon_xinput.tex";

    private volatile GfdAtlas atlas = GfdAtlas.Empty;
    private ISharedImmediateTexture? sharedTex;
    private bool loadStarted;

    public bool Ready => atlas.Count > 0 && TryResolveTexture(out _);

    public void StartLoad()
    {
        if (loadStarted) return;
        loadStarted = true;
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var gfd = Svc.Data.GetFile(GfdPath);
                if (gfd?.Data is { Length: > 16 } data)
                    atlas = GfdAtlas.Parse(data);
            }
            catch (Exception ex)
            {
                BridgeLog.Warn(ex, "font icon atlas");
            }
        });
    }

    public float AspectOf(uint iconId) =>
        Ready && atlas.TryGet(iconId, out var rect) ? rect.Aspect : 0f;

    public bool TryGet(uint iconId, out ImTextureID tex, out Vector2 uv0, out Vector2 uv1, out float aspect)
    {
        tex = default;
        uv0 = default;
        uv1 = default;
        aspect = 0f;
        try
        {
            if (!atlas.TryGet(iconId, out var rect)) return false;
            if (!TryResolveTexture(out var wrap) || wrap == null) return false;
            tex = wrap.Handle;
            uv0 = new Vector2(rect.U0, rect.V0);
            uv1 = new Vector2(rect.U1, rect.V1);
            aspect = rect.Aspect;
            return true;
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "font icon texture");
            return false;
        }
    }

    private bool TryResolveTexture(out IDalamudTextureWrap? wrap)
    {
        wrap = null;
        try
        {
            sharedTex ??= Svc.Data.FileExists(TexPathPrimary)
                ? Svc.Textures.GetFromGame(TexPathPrimary)
                : Svc.Textures.GetFromGame(TexPathFallback);
            return sharedTex != null && sharedTex.TryGetWrap(out wrap, out _);
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "font icon sheet");
            return false;
        }
    }
}
