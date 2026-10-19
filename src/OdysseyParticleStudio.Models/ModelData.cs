using System.Numerics;
using BfresLibrary;
using BfresLibrary.Helpers;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.Models;

/// <summary>A bone's local transform. Matrices are row-vector (System.Numerics): v' = v · M.</summary>
public struct BoneTransform
{
    public Vector3 Scale;
    public Quaternion Rotation;
    public Vector3 Translation;

    public static BoneTransform Identity => new() { Scale = Vector3.One, Rotation = Quaternion.Identity };

    public readonly Matrix4x4 ToMatrix() =>
        Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation) * Matrix4x4.CreateTranslation(Translation);

    /// <summary>nn::g3d Euler XYZ (radians): X is applied first, then Y, then Z.</summary>
    public static Quaternion FromEulerXyz(Vector3 euler) =>
        Quaternion.Concatenate(Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitX, euler.X),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, euler.Y)), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, euler.Z));
}

public sealed record BoneData(int Index, string Name, int Parent, BoneTransform Bind, bool Visible);

public sealed class SkeletonData
{
    private readonly Dictionary<string, int> _byName;

    public SkeletonData(IReadOnlyList<BoneData> bones)
    {
        Bones = bones;
        _byName = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var bone in bones)
            _byName.TryAdd(bone.Name, bone.Index);

        BindWorld = new Matrix4x4[bones.Count];
        InverseBindWorld = new Matrix4x4[bones.Count];
        for (int i = 0; i < bones.Count; i++)
        {
            var local = bones[i].Bind.ToMatrix();
            BindWorld[i] = bones[i].Parent >= 0 ? local * BindWorld[bones[i].Parent] : local;
            Matrix4x4.Invert(BindWorld[i], out InverseBindWorld[i]);
        }
    }

    /// <summary>Bones in parent-first order (every parent index is smaller than its children's).</summary>
    public IReadOnlyList<BoneData> Bones { get; }

    public Matrix4x4[] BindWorld { get; }
    public Matrix4x4[] InverseBindWorld { get; }

    public int IndexOf(string name) => _byName.GetValueOrDefault(name, -1);
}

/// <summary>
/// One drawable piece (a shape's first LOD). Positions and normals are in bind-pose model space for every vertex, so
/// skinning is uniform: v · InverseBindWorld[b] · World[b], blended over up to four bones.
/// </summary>
public sealed class MeshData
{
    public required string Name { get; init; }
    public required int MaterialIndex { get; init; }
    public required int Bone { get; init; }
    public required Vector3[] Positions { get; init; }
    public required Vector3[] Normals { get; init; }
    public required Vector2[] TexCoords { get; init; }

    /// <summary>Four bone indices per vertex (skeleton bone indices).</summary>
    public required int[] BoneIndices { get; init; }

    /// <summary>Four weights per vertex, summing to 1.</summary>
    public required float[] BoneWeights { get; init; }

    public required uint[] Indices { get; init; }

    /// <summary>The BFRES shape, for drawing with the game's own material shaders (raw vertex buffers).</summary>
    public Shape? Source { get; init; }
}

public enum FaceCulling { Back, Front, None }

public sealed class MaterialData
{
    public required string Name { get; init; }
    public TextureEntry? Albedo { get; init; }
    public FaceCulling Culling { get; init; }
}

/// <summary>A BFRES model ready for previewing.</summary>
public sealed class ModelData
{
    public required string Name { get; init; }
    public required SkeletonData Skeleton { get; init; }
    public required IReadOnlyList<MeshData> Meshes { get; init; }
    public required IReadOnlyList<MaterialData> Materials { get; init; }
    public required Vector3 BoundsMin { get; init; }
    public required Vector3 BoundsMax { get; init; }

    /// <summary>The BFRES model, for drawing with the game's own material shaders (parameters, options, matrix palette).</summary>
    public Model? Source { get; init; }

    /// <summary>Resolves a texture by name (as given to <see cref="Load"/>).</summary>
    public Func<string, TextureEntry?> FindTexture { get; init; } = _ => null;

    /// <param name="findTexture">Resolves a texture name (the model's own BNTX first, then any external texture archive).</param>
    public static ModelData Load(Model model, Func<string, TextureEntry?> findTexture)
    {
        var skeleton = LoadSkeleton(model.Skeleton);
        var matrixToBone = model.Skeleton.MatrixToBoneList?.Select(b => (int)b).ToArray() ?? [];

        var materials = model.Materials.Values.Select(m => LoadMaterial(m, findTexture)).ToList();
        var meshes = new List<MeshData>();
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var shape in model.Shapes.Values)
        {
            var mesh = LoadMesh(model, shape, skeleton, matrixToBone);
            meshes.Add(mesh);
            foreach (var p in mesh.Positions)
            {
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
        }
        if (meshes.Count == 0 || min.X > max.X)
            min = max = Vector3.Zero;

        return new ModelData
        {
            Name = model.Name,
            Skeleton = skeleton,
            Meshes = meshes,
            Materials = materials,
            BoundsMin = min,
            BoundsMax = max,
            Source = model,
            FindTexture = findTexture,
        };
    }

    private static SkeletonData LoadSkeleton(Skeleton skeleton)
    {
        var bones = new List<BoneData>();
        int index = 0;
        foreach (var bone in skeleton.Bones.Values)
        {
            var r = bone.Rotation;
            var rotation = bone.FlagsRotation == BoneFlagsRotation.EulerXYZ
                ? BoneTransform.FromEulerXyz(new Vector3(r.X, r.Y, r.Z))
                : Quaternion.Normalize(new Quaternion(r.X, r.Y, r.Z, r.W));
            var bind = new BoneTransform
            {
                Scale = new Vector3(bone.Scale.X, bone.Scale.Y, bone.Scale.Z),
                Rotation = rotation,
                Translation = new Vector3(bone.Position.X, bone.Position.Y, bone.Position.Z),
            };
            bones.Add(new BoneData(index++, bone.Name, bone.ParentIndex, bind, bone.Visible));
        }
        return new SkeletonData(bones);
    }

    private static MaterialData LoadMaterial(Material material, Func<string, TextureEntry?> findTexture)
    {
        string? albedoName = null;
        // The shader's albedo sampler (_a0) points at one of the material's samplers; texture refs follow sampler order.
        if (material.ShaderAssign?.SamplerAssigns is { } assigns)
        {
            for (int i = 0; i < assigns.Count; i++)
            {
                if (assigns.GetKey(i) != "_a0")
                    continue;
                string samplerName = assigns[i].ToString();
                int samplerIndex = material.Samplers.IndexOf(samplerName);
                if (samplerIndex >= 0 && samplerIndex < material.TextureRefs.Count)
                    albedoName = material.TextureRefs[samplerIndex].Name;
            }
        }
        albedoName ??= material.TextureRefs.FirstOrDefault(t => t.Name.Contains("_alb", StringComparison.Ordinal))?.Name
                       ?? material.TextureRefs.FirstOrDefault()?.Name;

        string? RenderInfo(string name) =>
            material.RenderInfos.TryGetValue(name, out var info) && info.Type == RenderInfoType.String ? info.GetValueStrings().FirstOrDefault() : null;

        return new MaterialData
        {
            Name = material.Name,
            Albedo = albedoName != null ? findTexture(albedoName) : null,
            Culling = RenderInfo("display_face") switch
            {
                "back" => FaceCulling.Front,
                "both" => FaceCulling.None,
                _ => FaceCulling.Back,
            },
        };
    }

    private static MeshData LoadMesh(Model model, Shape shape, SkeletonData skeleton, int[] matrixToBone)
    {
        var helper = new VertexBufferHelper(model.VertexBuffers[shape.VertexBufferIndex], Syroot.BinaryData.ByteOrder.LittleEndian);
        Syroot.Maths.Vector4F[] Attr(string name) => helper.Contains(name) ? helper[name].Data : [];

        var p = Attr("_p0");
        var n = Attr("_n0");
        var u = Attr("_u0");
        var i0 = Attr("_i0");
        var w0 = Attr("_w0");
        int skinCount = Math.Min((int)shape.VertexSkinCount, 4);

        int count = p.Length;
        var positions = new Vector3[count];
        var normals = new Vector3[count];
        var uvs = new Vector2[count];
        var boneIndices = new int[count * 4];
        var boneWeights = new float[count * 4];

        int BoneOf(float matrixIndex)
        {
            int m = (int)matrixIndex;
            return m >= 0 && m < matrixToBone.Length ? matrixToBone[m] : shape.BoneIndex;
        }

        for (int v = 0; v < count; v++)
        {
            var position = new Vector3(p[v].X, p[v].Y, p[v].Z);
            var normal = v < n.Length ? new Vector3(n[v].X, n[v].Y, n[v].Z) : Vector3.UnitY;

            if (skinCount <= 1)
            {
                // Rigid (one influence) and unskinned vertices are stored in their bone's space: bring them to bind-pose
                // model space so every vertex skins the same way.
                int bone = skinCount == 1 && v < i0.Length ? BoneOf(i0[v].X) : shape.BoneIndex;
                var bind = skeleton.BindWorld[bone];
                position = Vector3.Transform(position, bind);
                normal = Vector3.TransformNormal(normal, bind);
                boneIndices[v * 4] = bone;
                boneWeights[v * 4] = 1;
            }
            else
            {
                float total = 0;
                for (int k = 0; k < skinCount; k++)
                {
                    float weight = v < w0.Length ? k switch { 0 => w0[v].X, 1 => w0[v].Y, 2 => w0[v].Z, _ => w0[v].W } : 1f / skinCount;
                    float index = k switch { 0 => i0[v].X, 1 => i0[v].Y, 2 => i0[v].Z, _ => i0[v].W };
                    boneIndices[v * 4 + k] = BoneOf(index);
                    boneWeights[v * 4 + k] = weight;
                    total += weight;
                }
                if (total > 0)
                    for (int k = 0; k < skinCount; k++)
                        boneWeights[v * 4 + k] /= total;
            }

            positions[v] = position;
            normals[v] = normal.LengthSquared() > 0 ? Vector3.Normalize(normal) : Vector3.UnitY;
            uvs[v] = v < u.Length ? new Vector2(u[v].X, u[v].Y) : Vector2.Zero;
        }

        var mesh = shape.Meshes[0];
        var indices = mesh.GetIndices().Select(i => i + mesh.FirstVertex).ToArray();

        return new MeshData
        {
            Name = shape.Name,
            MaterialIndex = shape.MaterialIndex,
            Bone = shape.BoneIndex,
            Positions = positions,
            Normals = normals,
            TexCoords = uvs,
            BoneIndices = boneIndices,
            BoneWeights = boneWeights,
            Indices = indices,
            Source = shape,
        };
    }
}
