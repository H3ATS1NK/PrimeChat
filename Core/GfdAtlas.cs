// Pure. Parses FFXIV's common/font/gfdata.gfd bitmap font icon table (2026-12-12).
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace PrimeChat.Core;

public readonly record struct GlyphRect(float U0, float V0, float U1, float V1, float Aspect);

/// <summary>
/// Bitmap icon atlas parsed from common/font/gfdata.gfd ("gftd0100" header: 8-byte magic, uint32 entryCount,
/// uint32 reserved, then 16-byte entries: uint16 id, u, v, w, h, 3x uint16 padding). GFD pixel coordinates live on a
/// 256x512 virtual canvas mapped to the [0,1] UV space of fonticon_ps5.tex / fonticon_xinput.tex. Never throws.
/// </summary>
public sealed class GfdAtlas
{
    public const float VirtualWidth = 256f;
    public const float VirtualHeight = 512f;

    public static GfdAtlas Empty { get; } = new(new Dictionary<uint, GlyphRect>());

    private readonly Dictionary<uint, GlyphRect> map;

    private GfdAtlas(Dictionary<uint, GlyphRect> map) => this.map = map;

    public int Count => map.Count;

    public bool TryGet(uint id, out GlyphRect rect) => map.TryGetValue(id, out rect);

    public static GfdAtlas Parse(ReadOnlySpan<byte> bytes, float atlasWidth = VirtualWidth, float atlasHeight = VirtualHeight)
    {
        if (bytes.Length < 16 || atlasWidth <= 0f || atlasHeight <= 0f) return Empty;
        if (Encoding.ASCII.GetString(bytes.Slice(0, 8)) != "gftd0100") return Empty;
        var count = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(8, 4));
        var maxPossible = (uint)((bytes.Length - 16) / 16);
        var n = (int)Math.Min(count, maxPossible);
        if (n <= 0) return Empty;

        var dict = new Dictionary<uint, GlyphRect>(n);
        for (var i = 0; i < n; i++)
        {
            var o = 16 + i * 16;
            var id = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(o, 2));
            var u = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(o + 2, 2));
            var v = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(o + 4, 2));
            var w = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(o + 6, 2));
            var h = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(o + 8, 2));
            if (id == 0 || w == 0 || h == 0) continue;
            var u0 = u / atlasWidth;
            var v0 = v / atlasHeight;
            var u1 = (u + w) / atlasWidth;
            var v1 = (v + h) / atlasHeight;
            dict[id] = new GlyphRect(u0, v0, u1, v1, w / (float)h);
        }
        return dict.Count == 0 ? Empty : new GfdAtlas(dict);
    }
}
