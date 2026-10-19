using System.Buffers.Binary;
using System.Numerics;
using System.Reflection;
using BfresLibrary;
using BfresLibrary.Helpers;
using EffectLibrary.EFT2;

namespace OdysseyParticleStudio.Vfx;

public enum PrimitiveKind
{
    /// <summary>A model inside the G3PR embedded BFRES.</summary>
    Bfres,
    /// <summary>A PRIM section with raw float vertex arrays.</summary>
    Legacy,
}

/// <summary>Triangle mesh data extracted from a primitive, for previewing.</summary>
public sealed class PrimitiveMesh
{
    public required Vector3[] Positions { get; init; }
    public required Vector3[] Normals { get; init; }
    public required Vector2[] TexCoords { get; init; }
    public required Vector4[] Colors { get; init; }
    public required uint[] Indices { get; init; }

    public Vector3 BoundsMin { get; init; }
    public Vector3 BoundsMax { get; init; }
    public Vector3 Center => (BoundsMin + BoundsMax) * 0.5f;
    public float Radius => Vector3.Distance(BoundsMin, BoundsMax) * 0.5f;
    public int TriangleCount => Indices.Length / 3;

    internal static Vector3 Min(Vector3[] p) => p.Length == 0 ? Vector3.Zero : p.Aggregate(Vector3.Min);
    internal static Vector3 Max(Vector3[] p) => p.Length == 0 ? Vector3.Zero : p.Aggregate(Vector3.Max);
}

/// <summary>A primitive (particle mesh / emitter volume shape) referenced by emitters through a 64-bit id.</summary>
public sealed class PrimitiveEntry
{
    private static readonly FieldInfo? LegacyRawField = typeof(Primtitive).GetField("Raw", BindingFlags.NonPublic | BindingFlags.Instance);

    private readonly Model? _model;
    private readonly byte[]? _legacyRaw;
    private PrimitiveMesh? _mesh;

    public PtclResource Resource { get; }
    public int Index { get; }
    public ulong Id { get; }
    public string Name { get; }
    public PrimitiveKind Kind { get; }

    /// <summary>The BFRES model for <see cref="PrimitiveKind.Bfres"/> primitives.</summary>
    public Model? Model => _model;

    private PrimitiveEntry(PtclResource resource, int index, ulong id, string name, PrimitiveKind kind, Model? model, byte[]? legacyRaw)
    {
        Resource = resource;
        Index = index;
        Id = id;
        Name = name;
        Kind = kind;
        _model = model;
        _legacyRaw = legacyRaw;
    }

    internal static PrimitiveEntry FromModel(PtclResource resource, int index, ulong id, Model model) =>
        new(resource, index, id, model.Name, PrimitiveKind.Bfres, model, null);

    internal static PrimitiveEntry? FromLegacy(PtclResource resource, int index, Primtitive prim)
    {
        // EffectLibrary keeps legacy PRIM data raw (its parser is disabled), so read the id from the payload ourselves.
        if (LegacyRawField?.GetValue(prim) is not byte[] raw || raw.Length < 8)
            return null;
        ulong id = BinaryPrimitives.ReadUInt64LittleEndian(raw);
        return new PrimitiveEntry(resource, index, id, $"PRIM_{id:X16}", PrimitiveKind.Legacy, null, raw);
    }

    /// <summary>Extracts (and caches) triangle data. Throws if the primitive cannot be decoded.</summary>
    public PrimitiveMesh GetMesh() => _mesh ??= Kind == PrimitiveKind.Bfres ? ReadBfresMesh(_model!) : ReadLegacyMesh(_legacyRaw!);

    private static PrimitiveMesh ReadBfresMesh(Model model)
    {
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var colors = new List<Vector4>();
        var indices = new List<uint>();

        foreach (var shape in model.Shapes.Values)
        {
            var helper = new VertexBufferHelper(model.VertexBuffers[shape.VertexBufferIndex], Syroot.BinaryData.ByteOrder.LittleEndian);
            Vector4[] Attr(string name) => helper.Contains(name)
                ? helper[name].Data.Select(v => new Vector4(v.X, v.Y, v.Z, v.W)).ToArray()
                : [];

            var p = Attr("_p0");
            var n = Attr("_n0");
            var u = Attr("_u0");
            var c = Attr("_c0");
            uint baseVertex = (uint)positions.Count;

            for (int i = 0; i < p.Length; i++)
            {
                positions.Add(new Vector3(p[i].X, p[i].Y, p[i].Z));
                normals.Add(i < n.Length ? new Vector3(n[i].X, n[i].Y, n[i].Z) : Vector3.UnitY);
                uvs.Add(i < u.Length ? new Vector2(u[i].X, u[i].Y) : Vector2.Zero);
                colors.Add(i < c.Length ? c[i] : Vector4.One);
            }

            var mesh = shape.Meshes[0];
            foreach (var idx in mesh.GetIndices())
                indices.Add(baseVertex + idx + mesh.FirstVertex);
        }

        var pos = positions.ToArray();
        return new PrimitiveMesh
        {
            Positions = pos,
            Normals = normals.ToArray(),
            TexCoords = uvs.ToArray(),
            Colors = colors.ToArray(),
            Indices = indices.ToArray(),
            BoundsMin = PrimitiveMesh.Min(pos),
            BoundsMax = PrimitiveMesh.Max(pos),
        };
    }

    /// <summary>
    /// PRIM payload: u64 id, six (count, components) pairs for position/normal/tangent/color/uv0/uv1,
    /// index count, then offsets to the attribute arrays (vec4 floats) and the u32 index buffer.
    /// </summary>
    private static PrimitiveMesh ReadLegacyMesh(byte[] raw)
    {
        int I32(int o) => BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(o));
        float F32(int o) => BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(o));

        int posCount = I32(8), nrmCount = I32(16), colCount = I32(32), uvCount = I32(40);
        int indexCount = I32(56);
        int posOffset = I32(60), nrmOffset = I32(64), colOffset = I32(72), uvOffset = I32(76), indexOffset = I32(80);

        Vector4 Vec4(int offset, int i) => new(F32(offset + i * 16), F32(offset + i * 16 + 4), F32(offset + i * 16 + 8), F32(offset + i * 16 + 12));

        var positions = new Vector3[posCount];
        var normals = new Vector3[posCount];
        var uvs = new Vector2[posCount];
        var colors = new Vector4[posCount];
        for (int i = 0; i < posCount; i++)
        {
            var p = Vec4(posOffset, i);
            positions[i] = new Vector3(p.X, p.Y, p.Z);
            if (i < nrmCount) { var n = Vec4(nrmOffset, i); normals[i] = new Vector3(n.X, n.Y, n.Z); } else normals[i] = Vector3.UnitY;
            if (i < uvCount) { var u = Vec4(uvOffset, i); uvs[i] = new Vector2(u.X, u.Y); }
            colors[i] = i < colCount ? Vec4(colOffset, i) : Vector4.One;
        }

        var indices = new uint[indexCount];
        for (int i = 0; i < indexCount; i++)
            indices[i] = (uint)I32(indexOffset + i * 4);

        return new PrimitiveMesh
        {
            Positions = positions,
            Normals = normals,
            TexCoords = uvs,
            Colors = colors,
            Indices = indices,
            BoundsMin = PrimitiveMesh.Min(positions),
            BoundsMax = PrimitiveMesh.Max(positions),
        };
    }

    public override string ToString() => Name;
}
