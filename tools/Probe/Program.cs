using System.Text.RegularExpressions;
using OdysseyParticleStudio.Smo;
using OdysseyParticleStudio.Vfx;
using OdysseyParticleStudio.Vfx.Shaders;

// Usage:
//   Probe <romfs> shader <Set/Emitter[/Child]> [vertex|fragment]   – print annotated GLSL for an emitter's main shader
//   Probe <romfs> features                                          – shader-feature table per billboard type
//   Probe <romfs> combiner                                          – combiner field distributions
//   Probe <romfs> set <SetName> | emitter <path> | static <path> <rows> | textures <path>  – one effect's data and uploaded block rows
//   Probe <romfs> actor <ObjectData archive> [full] | actorvis <Actor> <action> <frame> [part] – actor models, animations, effect bindings
//   Probe <romfs> matinfo <archive> | matanim <archive> [material] | vissurvey [list] – model materials, material animations, visibility states
//   Probe <romfs> fluc | primscale | grep <regex> [count]          – distributions and shader text search
if (args.Length < 2)
{
    Console.Error.WriteLine("Probe <romfs> <command> [args]");
    return 1;
}
var romFs = GameRomFs.TryOpen(args[0], out var error) ?? throw new InvalidOperationException(error);
var catalog = EffectCatalog.Load(romFs);
var emitters = catalog.Resources.SelectMany(r => r.EmitterSets).SelectMany(s => s.AllEmitters).ToList();

switch (args[1])
{
    case "shader":
    {
        var emitter = emitters.First(e => e.Path == args[2]);
        // Probe <romfs> shader <path> [v|f|c]: c = the emitter's compute shader.
        bool computeStage = args.Length > 3 && args[3].StartsWith('c');
        var stage = computeStage ? ShaderStageKind.Compute : args.Length > 3 && args[3].StartsWith('f') ? ShaderStageKind.Fragment : ShaderStageKind.Vertex;
        var program = computeStage
            ? ShaderTranslator.TranslateCached(emitter.Set.Resource, emitter.Data.ShaderReferences.ComputeShaderIndex, compute: true)
            : ShaderTranslator.TranslateCached(emitter.Set.Resource, emitter.Data.ShaderReferences.ShaderIndex);
        Console.WriteLine(program.GetStage(stage)?.AnnotatedGlsl);
        break;
    }
    case "features":
    {
        // For a sample of emitters per billboard type, record which inputs/uniform rows the vertex shader uses.
        string[] probes = ["sysPosAttr", "sysNormalAttr", "sysLocalVecAttr.x", "sysViewUniformBlock.data[12]", "sysEmtMat0Attr", "sysInitRotateAttr", "sysEmitterDynamicUniformBlock.data[2].w"];
        foreach (var group in emitters.GroupBy(e => (e.Data.ParticleData.BillboardType, Mesh: e.ParticlePrimitive != null)).OrderBy(g => g.Key))
        {
            var sample = group.Where((_, i) => i % Math.Max(1, group.Count() / 6) == 0).Take(6).ToList();
            var hits = probes.ToDictionary(p => p, _ => 0);
            foreach (var e in sample)
            {
                var vs = ShaderTranslator.TranslateCached(e.Set.Resource, e.Data.ShaderReferences.ShaderIndex).GetStage(ShaderStageKind.Vertex)?.AnnotatedGlsl ?? "";
                var body = vs[(vs.IndexOf("void main()", StringComparison.Ordinal) + 1)..];
                foreach (var p in probes)
                    if (body.Contains(p, StringComparison.Ordinal)) hits[p]++;
            }
            Console.WriteLine($"bb {group.Key.BillboardType} mesh={group.Key.Mesh,-5} n={group.Count(),5} | " + string.Join("  ", probes.Select(p => $"{Short(p)}:{hits[p]}/{sample.Count}")) + $"  e.g. {sample[0].Path}");
        }
        break;
    }
    case "sample":
    {
        // Probe <romfs> sample <colorProcess> <alphaProcess> <shaderType>: emitters with a combiner configuration
        int cp = int.Parse(args[2]), ap = int.Parse(args[3]), st = int.Parse(args[4]);
        foreach (var e in emitters.Where(e => e.Data.Combiner is { } c && c.ColorCombinerProcess == cp && c.AlphaCombinerProcess == ap && c.ShaderType == st).Take(8))
            Console.WriteLine($"{e.Path}  textures={e.UsedSamplers().Count()} blend={e.Data.RenderState.BlendType} tex1Blend={e.Data.Combiner.Texture1ColorBlend} in0={e.Data.Combiner.TexColor0InputType}/{e.Data.Combiner.TexAlpha0InputType}");
        break;
    }
    case "texanim":
    {
        var withPattern = emitters.Where(e => e.Data.TextureAnim0.PatternAnimType != 0).ToList();
        void H<T>(string name, IEnumerable<EmitterNode> src, Func<EmitterNode, T> f) where T : notnull =>
            Console.WriteLine($"{name}: " + string.Join(", ", src.GroupBy(f).OrderByDescending(g => g.Count()).Take(12).Select(g => $"{g.Key}:{g.Count()}")));
        var st = (EmitterNode e) => e.Data.EmitterStatic;
        H("pat0 Num", withPattern, e => st(e).TexPatternAnim0.Num);
        H("pat0 Num(int)", withPattern, e => BitConverter.SingleToInt32Bits(st(e).TexPatternAnim0.Num));
        H("pat0 Frequency", withPattern, e => st(e).TexPatternAnim0.Frequency);
        H("pat0 NumRandom", withPattern, e => st(e).TexPatternAnim0.NumRandom);
        H("pat0 table used", withPattern, e => st(e).TexPatternAnim0.Table.Count(v => v != 0));
        H("pat0 table head", withPattern, e => string.Join(" ", st(e).TexPatternAnim0.Table.Take(6)));
        H("pat0 type x div", withPattern, e => $"{e.Data.TextureAnim0.PatternAnimType}/{st(e).TexScrollAnim0.UVDivX}x{st(e).TexScrollAnim0.UVDivY}");
        H("anim0 flags scroll/rot/scale", emitters, e => $"{e.Data.TextureAnim0.IsScroll}/{e.Data.TextureAnim0.IsRotate}/{e.Data.TextureAnim0.IsScale}");
        H("anim0 repeat", emitters, e => e.Data.TextureAnim0.Repeat);
        H("anim0 invRand", emitters, e => $"{e.Data.TextureAnim0.InvRandU}/{e.Data.TextureAnim0.InvRandV}");
        H("anim0 loopRandom", withPattern, e => e.Data.TextureAnim0.IsPatAnimLoopRandom);
        H("scroll0 ScaleX (no IsScale)", emitters.Where(e => !e.Data.TextureAnim0.IsScale), e => st(e).TexScrollAnim0.ScaleX);
        H("scroll0 UVScaleX", emitters, e => st(e).TexScrollAnim0.UVScaleX);
        H("scroll0 ScrollAddX (IsScroll)", emitters.Where(e => e.Data.TextureAnim0.IsScroll), e => st(e).TexScrollAnim0.ScrollAddX);
        H("scroll0 RotationAdd (IsRotate)", emitters.Where(e => e.Data.TextureAnim0.IsRotate), e => st(e).TexScrollAnim0.RotationAdd);
        H("uvChannel1", emitters, e => e.Data.TextureAnim1.UvChannel);
        H("crossfade", emitters, e => e.Data.TextureAnim0.IsCrossfade);
        break;
    }
    case "where":
    {
        // Probe <romfs> where <bb|pat|shape|blend|mesh> <value>: emitter sets whose top-level emitters match.
        string field = args[2];
        int value = int.Parse(args[3]);
        bool Match(EmitterNode e) => field switch
        {
            "bb" => e.Data.ParticleData.BillboardType == value,
            "pat" => e.Data.TextureAnim0.PatternAnimType == value,
            "shape" => e.Data.ShapeInfo.VolumeType == value,
            "blend" => e.Data.RenderState.BlendType == value,
            "mesh" => (e.ParticlePrimitive != null) == (value != 0),
            _ => false,
        };
        foreach (var set in catalog.Base.EmitterSets.Where(s => s.Emitters.Count <= 4 && s.Emitters.All(Match)).Take(12))
            Console.WriteLine($"{set.Name}  ({string.Join(", ", set.Emitters.Select(e => e.Name))})");
        break;
    }
    case "usage":
    {
        // Probe <romfs> usage [samples]: which inputs, samplers, blocks and block indices the game's shaders use.
        int samples = args.Length > 2 ? int.Parse(args[2]) : 300;
        var picked = emitters.GroupBy(e => (e.Set.Resource, e.Data.ShaderReferences.ShaderIndex)).Select(g => g.First())
            .Where((_, i) => i % 7 == 0).Take(samples).ToList();
        var inputs = new Dictionary<string, int>();
        var symbols = new Dictionary<string, int>();
        var indices = new SortedDictionary<string, SortedSet<string>>();
        int failed = 0;
        foreach (var e in picked)
        {
            var program = ShaderTranslator.TranslateCached(e.Set.Resource, e.Data.ShaderReferences.ShaderIndex);
            foreach (var stage in program.Stages)
            {
                if (stage.Error != null) { failed++; continue; }
                foreach (var s in stage.Symbols)
                {
                    string key = $"{stage.Stage}:{s.Kind}:{s.Name}";
                    symbols[key] = symbols.GetValueOrDefault(key) + 1;
                }
                foreach (Match m in Regex.Matches(stage.AnnotatedGlsl, @"(sys\w+UniformBlock\w*|HDRTranslate|support_buffer)\.(data\[(\d+)\]\.?([xyzw])?|\w+)"))
                {
                    string block = m.Groups[1].Value;
                    if (block == "sysEmitterStaticUniformBlock") continue;
                    if (!indices.TryGetValue(block, out var set)) indices[block] = set = new SortedSet<string>(StringComparer.Ordinal);
                    set.Add(m.Groups[3].Success ? $"{int.Parse(m.Groups[3].Value):D3}{m.Groups[4].Value}" : m.Groups[2].Value);
                }
            }
        }
        Console.WriteLine($"{picked.Count} programs, {failed} failed stages");
        foreach (var kv in symbols.OrderBy(k => k.Key)) Console.WriteLine($"  {kv.Key}: {kv.Value}");
        foreach (var kv in indices) Console.WriteLine($"{kv.Key}: {string.Join(" ", kv.Value)}");
        break;
    }
    case "find-symbol":
    {
        // Probe <romfs> find-symbol <name> [count]: emitters whose main shader references a reflection symbol.
        int count = args.Length > 3 ? int.Parse(args[3]) : 6;
        int found = 0;
        foreach (var e in emitters.GroupBy(e => (e.Set.Resource, e.Data.ShaderReferences.ShaderIndex)).Select(g => g.First()))
        {
            var program = ShaderTranslator.TranslateCached(e.Set.Resource, e.Data.ShaderReferences.ShaderIndex);
            if (!program.Stages.Any(st => st.Symbols.Any(sym => sym.Name == args[2])))
                continue;
            Console.WriteLine($"{e.Path}  bb={e.Data.ParticleData.BillboardType} blend={e.Data.RenderState.BlendType} shaderType={e.Data.Combiner?.ShaderType} depth={e.Data.RenderState.IsDepthTest}/{e.Data.RenderState.IsDepthMask} mesh={e.ParticlePrimitive != null}");
            if (++found >= count) break;
        }
        break;
    }
    case "grep":
    {
        // Probe <romfs> grep <regex> [count]: lines of translated shaders (main shader, both stages) matching a regex.
        var regex = new Regex(args[2]);
        int count = args.Length > 3 ? int.Parse(args[3]) : 10, found = 0;
        foreach (var e in emitters.GroupBy(e => (e.Set.Resource, e.Data.ShaderReferences.ShaderIndex)).Select(g => g.First()))
        {
            foreach (var stage in ShaderTranslator.TranslateCached(e.Set.Resource, e.Data.ShaderReferences.ShaderIndex).Stages)
            {
                foreach (var line in stage.AnnotatedGlsl.Split('\n').Where(l => regex.IsMatch(l) && !l.Contains("uniform ")))
                {
                    Console.WriteLine($"{e.Path} [{stage.Stage}]: {line.Trim()}");
                    if (++found >= count) return 0;
                }
            }
        }
        break;
    }
    case "emitter":
    {
        // Probe <romfs> emitter <Set/Emitter[/Child]>: appearance-related fields of one emitter.
        var e = emitters.First(x => x.Path == args[2]);
        var d = e.Data; var st = d.EmitterStatic; var pc = d.ParticleColor;
        Console.WriteLine($"calc={d.EmitterInfo.CalcType} shaderType={d.Combiner?.ShaderType} bb={d.ParticleData.BillboardType} mesh={e.ParticlePrimitive?.Name}");
        Console.WriteLine($"color0 {pc.Color0Type} keys={st.NumColor0Keys} const=({pc.Color0R},{pc.Color0G},{pc.Color0B}) | alpha0 {pc.Alpha0Type} keys={st.NumAlpha0Keys} const={pc.Alpha0}");
        Console.WriteLine($"color1 {pc.Color1Type} keys={st.NumColor1Keys} | alpha1 {pc.Alpha1Type} keys={st.NumAlpha1Keys} const={pc.Alpha1}");
        Console.WriteLine("alpha0 table: " + string.Join(" ", st.Alpha0.Keys.Take(4).Select(k => $"({k.Time}:{k.X})")));
        Console.WriteLine($"soft={pc.IsSoftParticle} softDist={st.SoftPartcileDist} softVol={st.SoftParticleVolume} alphaThreshold={st.AlphaThreshold} rsAlphaTest={d.RenderState.IsAlphaTest}/{d.RenderState.AlphaThreshold} colorScale={st.ColorScale}");
        Console.WriteLine($"fresnel={pc.IsFresnelAlpha} ({st.FresnelAlphaParam1},{st.FresnelAlphaParam2}) near={pc.IsNearDistAlpha} ({st.NearDistAlphaParam1},{st.NearDistAlphaParam2}) far={pc.IsFarDistAlpha} ({st.FarDistAlphaParam1},{st.FarDistAlphaParam2})");
        Console.WriteLine("CSDP: " + string.Join(", ", (e.SubSections.FirstOrDefault(x => x.Magic == "CSDP")?.Section.Data ?? []).Chunk(4).Where(c => c.Length == 4).Select(c => BitConverter.ToSingle(c))));
        var ei = d.EmitterInfo; var ps = d.ParticleScale;
        Console.WriteLine($"emitter scale ({ei.ScaleX},{ei.ScaleY},{ei.ScaleZ}) particle scale ({ps.ScaleX},{ps.ScaleY},{ps.ScaleZ}) min/max {ps.ScaleMin}/{ps.ScaleMax} camNear/Far {ps.EnableScalingByCameraDistNear}/{ps.EnableScalingByCameraDistFar} addY {ps.EnableAddScaleY} fovy {ps.EnableLinkFovyToScaleValue} primScaleType {d.ParticleData.PrimitiveScaleType} limitDist {d.EmitterStatic.ScaleLimitDistNear}/{d.EmitterStatic.ScaleLimitDistFar}");
        Console.WriteLine("subsections: " + string.Join(",", e.SubSections.Select(x => x.Magic)));
        var definition = new OdysseyParticleStudio.Sim.EmitterDefinition(e);
        foreach (var (role, curve) in definition.Animations)
            Console.WriteLine($"anim {role}: f0 {curve.Evaluate(0, 0)} f10 {curve.Evaluate(10, 0)}");
        foreach (var usage in catalog.GetUsages(e.Set.Name).Take(4))
            Console.WriteLine($"used by {usage}");
        break;
    }
    case "static":
    {
        // Probe <romfs> static <Set/Emitter[/Child]> <row,row,...>: rows of the uploaded sysEmitterStaticUniformBlock.
        var e = emitters.First(x => x.Path == args[2]);
        var block = OdysseyParticleStudio.Sim.GameUniforms.EmitterStatic(e);
        foreach (var row in args[3].Split(',').Select(int.Parse))
            Console.WriteLine($"data[{row}] = " + string.Join(", ", Enumerable.Range(0, 4).Select(i => BitConverter.ToSingle(block, row * 16 + i * 4).ToString("G5"))));
        var d = e.Data; var st = d.EmitterStatic; var ps = d.ParticleScale; var pd = d.ParticleData;
        Console.WriteLine($"scale=({ps.ScaleX},{ps.ScaleY},{ps.ScaleZ}) rnd=({ps.ScaleRandomX},{ps.ScaleRandomY}) scaleKeys={st.NumScaleKeys} loop={pd.ScaleLoop}");
        Console.WriteLine("scale table: " + string.Join(" ", st.ScaleAnim.Keys.Take(4).Select(k => $"({k.Time}:{k.X},{k.Y})")));
        Console.WriteLine($"rotate x/y/z={pd.IsRotateX}/{pd.IsRotateY}/{pd.IsRotateZ} init=({st.RotateInitX},{st.RotateInitY},{st.RotateInitZ}) rand=({st.RotateInitRandX},{st.RotateInitRandY},{st.RotateInitRandZ}) add=({st.RotateAddX},{st.RotateAddY},{st.RotateAddZ}) regist={st.RotateRegist}");
        break;
    }
    case "actor":
    {
        // Probe <romfs> actor <ObjectData archive name>: what the actor's bfres holds and how its effects bind.
        var sarc = OdysseyParticleStudio.Formats.SarcArchive.Open(Path.Combine(romFs.ObjectDataDirectory, args[2] + ".szs"));
        Console.WriteLine("files: " + string.Join(", ", sarc.Entries.Select(e => $"{e.Name} ({e.Data.Length})")));
        foreach (var entry in sarc.Entries.Where(e => e.Name.EndsWith(".bfres")))
        {
            var res = new BfresLibrary.ResFile(new MemoryStream(entry.Data.ToArray()));
            Console.WriteLine($"{entry.Name}: version {res.VersionMajor}.{res.VersionMajor2}.{res.VersionMinor}.{res.VersionMinor2} models={res.Models.Count} textures={res.Textures?.Count} externalFiles={res.ExternalFiles?.Count}");
            foreach (var model in res.Models.Values)
            {
                Console.WriteLine($"  model {model.Name}: bones={model.Skeleton.Bones.Count} shapes={model.Shapes.Count} materials={model.Materials.Count} matrixToBone={model.Skeleton.MatrixToBoneList?.Count}");
                foreach (var shape in model.Shapes.Values.Take(6))
                {
                    var vb = model.VertexBuffers[shape.VertexBufferIndex];
                    Console.WriteLine($"    shape {shape.Name}: mat={model.Materials[shape.MaterialIndex].Name} bone={model.Skeleton.Bones[shape.BoneIndex].Name} skin={shape.VertexSkinCount} verts={vb.VertexCount} attrs={string.Join(",", vb.Attributes.Keys)} lods={shape.Meshes.Count}");
                }
                foreach (var mat in model.Materials.Values.Take(args.Length > 3 ? 99 : 4))
                {
                    if (args.Length > 3)
                        Console.WriteLine($"    {mat.Name} renderinfo: " + string.Join("; ", mat.RenderInfos.Values.Select(r => r.Name + "=" + string.Join(",", r.Type == BfresLibrary.RenderInfoType.String ? r.GetValueStrings() : r.Type == BfresLibrary.RenderInfoType.Int32 ? r.GetValueInt32s().Select(v => v.ToString()) : r.GetValueSingles().Select(v => v.ToString())))));
                }
                foreach (var mat in model.Materials.Values.Take(4))
                    Console.WriteLine($"    material {mat.Name}: shader={mat.ShaderAssign?.ShaderArchiveName}/{mat.ShaderAssign?.ShadingModelName} textures={string.Join(",", mat.TextureRefs.Select(t => t.Name))} samplers={string.Join(",", mat.ShaderAssign?.SamplerAssigns.Keys.Zip(mat.ShaderAssign.SamplerAssigns.Values.Select(v => v.ToString())).Select(p => p.First + "=" + p.Second) ?? [])}");
                Console.WriteLine("    bones: " + string.Join(" ", model.Skeleton.Bones.Values.Take(40).Select(b => b.Name)));
            }
            Console.WriteLine($"  skeletal anims ({res.SkeletalAnims.Count}): " + string.Join(", ", res.SkeletalAnims.Values.Select(a => $"{a.Name}[{a.FrameCount}{(a.Loop ? " loop" : "")}]")));
            Console.WriteLine("  bone vis anims: " + string.Join(", ", res.BoneVisibilityAnims.Values.Take(12).Select(v => $"{v.Name}[{v.Names?.Count} bones: {string.Join("/", v.Names?.Take(6) ?? [])}]")));
            Console.WriteLine($"  tex pattern {res.TexPatternAnims.Count}, tex srt {res.TexSrtAnims.Count}, colour {res.ColorAnims.Count}, shader param {res.ShaderParamAnims.Count}, bone vis {res.BoneVisibilityAnims.Count}, mat vis {res.MatVisibilityAnims.Count}, shape {res.ShapeAnims.Count}");
            if (res.ExternalFiles != null)
                Console.WriteLine("  external: " + string.Join(", ", res.ExternalFiles.Keys));
        }
        var init = sarc.Find("InitEffect.byml");
        string? table = init != null && OdysseyParticleStudio.Formats.BymlReader.Parse(init.Data.ToArray()) is IReadOnlyDictionary<string, object?> h ? h.GetValueOrDefault("Name") as string : null;
        var effects = catalog.Database.Actors.FirstOrDefault(a => a.ActorName == table);
        Console.WriteLine($"effect table: {table} ({effects?.Effects.Count ?? 0} effects)");
        foreach (var effect in effects?.Effects ?? [])
            Console.WriteLine($"  {effect.Name}: {string.Join("+", effect.Resources.Select(r => r.ResourceName))} joint={effect.JointName} offset={effect.PosOffset} actions={string.Join(",", effect.Actions.Select(a => $"{a.ActionName}@{a.StartFrame}{(a.EndFrame is { } end ? "-" + end : "")}{(a.KeepEmitter ? " keep" : "")}"))}");
        break;
    }
    case "matinfo":
    {
        // Probe <romfs> matinfo <ObjectData archive>: each material's options, samplers (wrap modes) and texture SRT parameters.
        var sarc = OdysseyParticleStudio.Formats.SarcArchive.Open(Path.Combine(romFs.ObjectDataDirectory, args[2] + ".szs"));
        foreach (var entry in sarc.Entries.Where(e => e.Name.EndsWith(".bfres")))
        {
            var res = new BfresLibrary.ResFile(new MemoryStream(entry.Data.ToArray()));
            foreach (var model in res.Models.Values)
            {
                foreach (var shape in model.Shapes.Values)
                {
                    var bone = model.Skeleton.Bones[shape.BoneIndex];
                    Console.WriteLine($"shape {shape.Name}: mat={model.Materials[shape.MaterialIndex].Name} bone={bone.Name} skin={shape.VertexSkinCount} attrs={string.Join(",", model.VertexBuffers[shape.VertexBufferIndex].Attributes.Keys)}");
                }
                foreach (var b in model.Skeleton.Bones.Values)
                    Console.WriteLine($"bone {b.Name} parent={b.ParentIndex} S=({b.Scale.X},{b.Scale.Y},{b.Scale.Z}) R=({b.Rotation.X:0.###},{b.Rotation.Y:0.###},{b.Rotation.Z:0.###},{b.Rotation.W:0.###}) T=({b.Position.X:0.##},{b.Position.Y:0.##},{b.Position.Z:0.##}) vis={b.Visible} billboard={b.FlagsBillboard} rot={b.FlagsRotation}");
                Console.WriteLine($"skeleton scaling={model.Skeleton.FlagsScaling} rotation={model.Skeleton.FlagsRotation}");
            }
            foreach (var mat in res.Models.Values.SelectMany(m => m.Materials.Values))
            {
                Console.WriteLine($"{mat.Name}: options " + string.Join(" ", mat.ShaderAssign.ShaderOptions.Keys.Zip(mat.ShaderAssign.ShaderOptions.Values).Where(o => o.Second != "0").Select(o => o.First + "=" + o.Second)));
                Console.WriteLine("   renderinfo " + string.Join("; ", mat.RenderInfos.Values.Select(r => r.Name + "=" + string.Join(",", r.Type == BfresLibrary.RenderInfoType.String ? r.GetValueStrings() : r.Type == BfresLibrary.RenderInfoType.Int32 ? r.GetValueInt32s().Select(v => v.ToString()) : r.GetValueSingles().Select(v => v.ToString())))));
                Console.WriteLine("   assigns " + string.Join(" ", mat.ShaderAssign.SamplerAssigns.Keys.Zip(mat.ShaderAssign.SamplerAssigns.Values.Select(v => v.ToString())).Select(x => x.First + "=" + x.Second)));
                Console.WriteLine("   attribs " + string.Join(" ", mat.ShaderAssign.AttribAssigns.Keys.Zip(mat.ShaderAssign.AttribAssigns.Values.Select(v => v.ToString())).Select(x => x.First + "=" + x.Second)));
                for (int i = 0; i < mat.Samplers.Count; i++)
                {
                    var smp = mat.Samplers[i];
                    var ts = smp.TexSampler;
                    Console.WriteLine($"   sampler {mat.Samplers.GetKey(i)} tex={(i < mat.TextureRefs.Count ? mat.TextureRefs[i].Name : "-")} clamp={ts.ClampX}/{ts.ClampY} border={ts.BorderType}");
                    foreach (var o in new object?[] { ts, smp.GetType().GetProperty("ShaderSampler")?.GetValue(smp) }.OfType<object>())
                        Console.WriteLine("      " + o.GetType().Name + ": " + string.Join(" ", o.GetType().GetProperties().Where(pp => pp.GetIndexParameters().Length == 0).Select(pp => { try { return pp.Name + "=" + pp.GetValue(o); } catch { return pp.Name + "=?"; } })));
                }
                foreach (var param in mat.ShaderParams.Values.Where(pp => pp.DataValue is BfresLibrary.TexSrt || pp.DataValue is BfresLibrary.Srt2D))
                    Console.WriteLine($"   param {param.Name} {param.Type}: " + (param.DataValue is BfresLibrary.TexSrt t ? $"mode {t.Mode} S {t.Scaling} R {t.Rotation} T {t.Translation}" : param.DataValue.ToString()));
            }
            Console.WriteLine($"  tex pattern {res.TexPatternAnims.Count}, tex srt {res.TexSrtAnims.Count}, colour {res.ColorAnims.Count}, shader param {res.ShaderParamAnims.Count}, mat vis {res.MatVisibilityAnims.Count}, bone vis {res.BoneVisibilityAnims.Count}");
        }
        break;
    }
    case "matanim":
    {
        // Probe <romfs> matanim <archive> [material]: material parameter values, and every material animation's targets.
        var sarc = OdysseyParticleStudio.Formats.SarcArchive.Open(Path.Combine(romFs.ObjectDataDirectory, args[2] + ".szs"));
        string? only = args.Length > 3 ? args[3] : null;
        foreach (var entry in sarc.Entries.Where(e => e.Name.EndsWith(".bfres")))
        {
            var res = new BfresLibrary.ResFile(new MemoryStream(entry.Data.ToArray()));
            foreach (var mat in res.Models.Values.SelectMany(m => m.Materials.Values).Where(m => only == null || m.Name == only))
            {
                Console.WriteLine($"material {mat.Name}");
                foreach (var param in mat.ShaderParams.Values)
                {
                    string value = param.DataValue switch
                    {
                        float[] fs => string.Join(",", fs.Select(f => f.ToString("0.###"))),
                        float f => f.ToString("0.###"),
                        BfresLibrary.TexSrt t => $"srt {t.Mode} S({t.Scaling.X},{t.Scaling.Y}) R{t.Rotation} T({t.Translation.X},{t.Translation.Y})",
                        _ => param.DataValue?.ToString() ?? "",
                    };
                    Console.WriteLine($"   {param.Name} @{param.DataOffset} {param.Type} = {value}");
                }
            }
            void Dump(string kind, IEnumerable<BfresLibrary.MaterialAnim> anims)
            {
                foreach (var anim in anims)
                {
                    Console.WriteLine($"{kind} {anim.Name}[{anim.FrameCount}{(anim.Loop ? " loop" : "")}] textures={string.Join(",", anim.TextureNames?.Keys ?? [])}");
                    foreach (var m in anim.MaterialAnimDataList.Where(m => only == null || m.Name == only))
                    {
                        foreach (var info in m.ParamAnimInfos)
                        {
                            var consts = m.Constants?.Skip(info.BeginConstant).Take(info.ConstantCount).Select(c => $"@{c.AnimDataOffset}={c.Value}") ?? [];
                            var curves = m.Curves.Skip(info.BeginCurve).Take(info.FloatCurveCount + info.IntCurveCount)
                                .Select(c => { var ac = OdysseyParticleStudio.Models.AnimationCurve.FromBfres(c); return $"@{c.AnimDataOffset}[{c.Frames.Length} keys: {string.Join(" ", Enumerable.Range(0, Math.Min(6, c.Frames.Length)).Select(k => $"{c.Frames[k]}:{ac.Evaluate(c.Frames[k]):0.###}"))}]"; });
                            Console.WriteLine($"   {m.Name}.{info.Name}: consts {string.Join(" ", consts)} curves {string.Join(" ", curves)}");
                        }
                        foreach (var info in m.PatternAnimInfos)
                            Console.WriteLine($"   {m.Name} pattern {info.Name} curve={info.CurveIndex} beginConst={info.BeginConstant} base={string.Join(",", m.BaseDataList ?? [])}");
                    }
                }
            }
            Dump("shaderparam", res.ShaderParamAnims.Values);
            Dump("texsrt", res.TexSrtAnims.Values);
            Dump("color", res.ColorAnims.Values);
            Dump("texpattern", res.TexPatternAnims.Values);
            Dump("matvis", res.MatVisibilityAnims.Values);
        }
        break;
    }
    case "vissurvey":
    {
        // Probe <romfs> vissurvey: bone visibility animations across ObjectData; whether each shares a skeletal animation's name.
        int files = 0, matching = 0, standalone = 0;
        var names = new Dictionary<string, int>();
        foreach (var path in Directory.EnumerateFiles(romFs.ObjectDataDirectory, "*.szs"))
        {
            OdysseyParticleStudio.Formats.SarcArchive sarc;
            try { sarc = OdysseyParticleStudio.Formats.SarcArchive.Open(path); } catch { continue; }
            foreach (var entry in sarc.Entries.Where(e => e.Name.EndsWith(".bfres")))
            {
                BfresLibrary.ResFile res;
                try { res = new BfresLibrary.ResFile(new MemoryStream(entry.Data.ToArray())); } catch { continue; }
                if (res.BoneVisibilityAnims.Count == 0) continue;
                files++;
                var skeletal = res.SkeletalAnims.Keys.ToHashSet();
                var lone = new List<string>();
                foreach (var vis in res.BoneVisibilityAnims.Values)
                {
                    if (skeletal.Contains(vis.Name)) matching++;
                    else { standalone++; lone.Add($"{vis.Name}[{vis.FrameCount}{(vis.Loop ? "L" : "")}:{vis.Names?.Count}b {string.Join("/", vis.Names?.Take(3) ?? [])}]"); names[vis.Name] = names.GetValueOrDefault(vis.Name) + 1; }
                }
                if (lone.Count > 0 && args.Length > 2)
                    Console.WriteLine($"{Path.GetFileNameWithoutExtension(path)} (models {res.Models.Count}, skeletal {res.SkeletalAnims.Count}): {string.Join(", ", lone.Take(8))}");
            }
        }
        Console.WriteLine($"files with bone vis anims {files}; named like a skeletal anim {matching}; standalone {standalone}");
        Console.WriteLine("most common standalone names: " + string.Join(", ", names.OrderByDescending(n => n.Value).Take(40).Select(n => $"{n.Key}×{n.Value}")));
        break;
    }
    case "effectraw":
    {
        // Probe <romfs> effectraw <Actor>: every EffectDataBase entry of an actor, as parsed BYML.
        static string Show(object? v) => v switch
        {
            IReadOnlyDictionary<string, object?> h => "{" + string.Join(", ", h.Select(kv => kv.Key + ": " + Show(kv.Value))) + "}",
            System.Collections.IEnumerable list and not string => "[" + string.Join(", ", list.Cast<object?>().Select(Show)) + "]",
            null => "null",
            _ => v.ToString()!,
        };
        foreach (var effect in catalog.Database.Actors.First(a => a.ActorName == args[2]).Effects)
            Console.WriteLine($"{effect.Name}: {Show(effect.Raw)}");
        break;
    }
    case "primscale":
    {
        // Probe <romfs> primscale: PrimitiveScaleType against the meshes' sizes, for emitters drawing primitives.
        foreach (var g in emitters.Where(e => e.ParticlePrimitive != null).GroupBy(e => e.Data.ParticleData.PrimitiveScaleType).OrderBy(g => g.Key))
        {
            var sizes = g.Select(e => { var m = e.ParticlePrimitive!.GetMesh(); return Vector3Max(m.BoundsMax - m.BoundsMin); }).ToList();
            Console.WriteLine($"PrimitiveScaleType={g.Key} n={g.Count()} mesh extent: min {sizes.Min():0.##} median {sizes.Order().ElementAt(sizes.Count / 2):0.##} max {sizes.Max():0.##}  e.g. " +
                string.Join(", ", g.Take(4).Select(e => $"{e.Path}({e.ParticlePrimitive!.Name}, scale {e.Data.ParticleScale.ScaleX})")));
        }
        // If the runtime normalised meshes, emitters on ~100-unit meshes would use the same particle scales as those on ~1-unit meshes.
        foreach (var bucket in emitters.Where(e => e.ParticlePrimitive != null)
                     .Select(e => (e, extent: Vector3Max(e.ParticlePrimitive!.GetMesh().BoundsMax - e.ParticlePrimitive!.GetMesh().BoundsMin)))
                     .GroupBy(x => x.extent < 5 ? "extent < 5" : x.extent < 50 ? "5 ≤ extent < 50" : "extent ≥ 50"))
        {
            var scales = bucket.Select(x => x.e.Data.ParticleScale.ScaleX).Order().ToList();
            Console.WriteLine($"  {bucket.Key}: n={scales.Count} particle scale p10 {scales[scales.Count / 10]:0.##} median {scales[scales.Count / 2]:0.##} p90 {scales[scales.Count * 9 / 10]:0.##}");
        }
        break;
        static float Vector3Max(System.Numerics.Vector3 v) => MathF.Max(v.X, MathF.Max(v.Y, v.Z));
    }
    case "actorvis":
    {
        // Probe <romfs> actorvis <Actor> <action> <frame>: bone visibility of the actor's body and parts for an action.
        var actor = OdysseyParticleStudio.Smo.Actors.ActorLoader.Load(romFs, catalog.Database, args[2]);
        float frame = float.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture);
        foreach (var (name, model) in new[] { (actor.Name, actor.Body) }.Concat(actor.Parts.Select(p => (p.Name, p.Model))))
        {
            var vis = new Dictionary<string, bool>();
            var anim = model.GetVisibilityAnimation(args[3]);
            anim?.Evaluate(frame, vis);
            Console.WriteLine($"{name}: vis anim {(anim != null ? $"{anim.Name}[{anim.FrameCount}] curves={anim.Curves.Count}" : "none")}, skeletal {(model.GetAnimation(args[3]) != null ? "yes" : "no")}, states [{string.Join(", ", actor.VisibilityStates(model))}] default {actor.DefaultVisibilityState(model) ?? "-"}");
            foreach (var bone in model.Model.Skeleton.Bones.Where(b => model.Model.Meshes.Any(m => m.Bone == b.Index)))
                Console.WriteLine($"   {bone.Name}: default {bone.Visible}, anim {(vis.TryGetValue(bone.Name, out var v) ? v.ToString() : "-")}");
            if (args.Length > 5 && args[5] == name && model.GetAnimation(args[3]) is { } skeletal)
            {
                var pose = new OdysseyParticleStudio.Models.Pose(model.Model.Skeleton);
                pose.Apply(skeletal, frame);
                Console.WriteLine($"   anim tracks: {skeletal.Tracks.Count}, quaternion={skeletal.Quaternion}");
                foreach (var bone in model.Model.Skeleton.Bones)
                {
                    var track = skeletal.Tracks.FirstOrDefault(t => t.BoneName == bone.Name);
                    System.Numerics.Matrix4x4.Decompose(pose.World[bone.Index], out var sc, out _, out var tr);
                    Console.WriteLine($"   {bone.Name,-20} bind S{bone.Bind.Scale} T{bone.Bind.Translation} | track {(track == null ? "-" : $"baseS {track.BaseScale} baseT {track.BaseTranslation} baseR {track.BaseRotation} curves {string.Join(",", track.Curves.Select(c => $"0x{c.Target:X}={c.Evaluate(frame):0.###}"))}")} | world S{sc} T{tr}");
                }
            }
        }
        break;
    }
    case "bfsha":
    {
        // Probe <romfs> bfsha <Actor archive> <material>: alRenderMaterial program for a model material, translated.
        var shaderSarc = OdysseyParticleStudio.Formats.SarcArchive.Open(Path.Combine(romFs.Root, "ShaderData", "alRenderMaterial.szs"));
        var bfshaEntry = shaderSarc.Find("alRenderMaterial.bfsha")!;
        var bfsha = new ShaderLibrary.BfshaFile(new MemoryStream(bfshaEntry.Data.ToArray()));
        foreach (var sm in bfsha.ShaderModels.Values)
            Console.WriteLine($"model {sm.Name}: programs {sm.Programs.Count}, variations {sm.BnshFile?.Variations.Count}, static options {sm.StaticOptions.Count}, dynamic {sm.DynamicOptions.Count}, blocks [{string.Join(", ", sm.UniformBlocks.Keys.Zip(sm.UniformBlocks.Values).Select(p => $"{p.First}({p.Second.Size}, {p.Second.Type})"))}], samplers [{string.Join(",", sm.Samplers.Keys)}], attributes [{string.Join(",", sm.Attributes.Keys.Zip(sm.Attributes.Values).Select(p => $"{p.First}@{p.Second.Location}"))}], block indices {string.Join("/", sm.BlockIndices)}");

        var actorSarc = OdysseyParticleStudio.Formats.SarcArchive.Open(Path.Combine(romFs.ObjectDataDirectory, args[2] + ".szs"));
        var res = new BfresLibrary.ResFile(new MemoryStream(actorSarc.Entries.First(e => e.Name.EndsWith(".bfres")).Data.ToArray()));
        var material = res.Models[0].Materials[args[3]];
        var shaderModel = bfsha.ShaderModels[material.ShaderAssign.ShadingModelName];
        var options = material.ShaderAssign.ShaderOptions.Keys.Zip(material.ShaderAssign.ShaderOptions.Values.Select(v => v.String)).ToDictionary(p => p.First, p => p.Second);
        Console.WriteLine($"material options: {string.Join(" ", options.Select(o => $"{o.Key}={o.Value}"))}");
        var shape = res.Models[0].Shapes.Values.First(s => res.Models[0].Materials[s.MaterialIndex] == material);
        options["cSkinWeightNum"] = shape.VertexSkinCount.ToString();
        foreach (var (k, v) in new[] { ("enable_compose_footprint", "0"), ("enable_compose_capture", "0"), ("enable_add_stain_proc_texture_3d", "0"), ("compose_prog_texture0", "0"), ("enable_parallax_cubemap", "0"), ("is_output_motion_vec", "0"), ("material_lod_level", "0"), ("system_id", "0") })
            options[k] = v;
        options = options.Where(o => shaderModel.StaticOptions.ContainsKey(o.Key) || shaderModel.DynamicOptions.ContainsKey(o.Key)).ToDictionary();
        int programIndex = shaderModel.GetProgramIndex(options);
        Console.WriteLine($"program index {programIndex}");
        if (programIndex < 0) break;
        var program = shaderModel.Programs[programIndex];
        Console.WriteLine("block locations: " + string.Join(", ", shaderModel.UniformBlocks.Keys.Select((k, i) => $"{k}=v{program.UniformBlockIndices[i].VertexLocation}/f{program.UniformBlockIndices[i].FragmentLocation}")));
        Console.WriteLine("sampler locations: " + string.Join(", ", shaderModel.Samplers.Keys.Select((k, i) => $"{k}=v{program.SamplerIndices[i].VertexLocation}/f{program.SamplerIndices[i].FragmentLocation}")));
        if (shaderModel.UniformBlocks.Values.FirstOrDefault(b => b.Type == ShaderLibrary.BfshaUniformBlock.BlockType.Material) is { } cMat)
        {
            var bytes = OdysseyParticleStudio.Smo.Actors.MaterialUniforms.Material(material, cMat);
            for (int u = 0; u < cMat.Uniforms.Count; u++)
            {
                int off = cMat.Uniforms[u].DataOffset - 1;
                if (off < 0 || off + 4 > bytes.Length) continue;
                Console.WriteLine($"   cMat {cMat.Uniforms.GetKey(u)} @{off} (data[{off / 16}].{"xyzw"[off % 16 / 4]}) = {BitConverter.ToSingle(bytes, off)}{(material.ShaderParams.ContainsKey(cMat.Uniforms.GetKey(u)) ? "" : " (not in material)")}");
            }
        }
        var translated = ShaderTranslator.Translate(shaderModel.GetVariation(program), programIndex, compute: false);
        foreach (var stage in translated.Stages)
        {
            Console.WriteLine($"--- {stage.Stage} {(stage.Error ?? "ok")}");
            foreach (var line in (stage.AnnotatedGlsl ?? "").Split('\n').Where(l => l.StartsWith("layout") || l.Contains(" in vec4 ") || l.Contains(" out vec4 ")))
                Console.WriteLine("   " + line.Trim());
        }
        if (args.Length > 4)
            File.WriteAllText(args[4], string.Join("\n// ======\n", translated.Stages.Select(s => s.AnnotatedGlsl)));
        break;
    }
    case "bfshasurvey":
    {
        // Probe <romfs> bfshasurvey <archive>...: translate the alRenderMaterial program of every material of these actors and
        // tally the GLSL resource names (blocks, samplers, outputs) and failures.
        var shaderSarc = OdysseyParticleStudio.Formats.SarcArchive.Open(Path.Combine(romFs.Root, "ShaderData", "alRenderMaterial.szs"));
        var bfsha = new ShaderLibrary.BfshaFile(new MemoryStream(shaderSarc.Find("alRenderMaterial.bfsha")!.Data.ToArray()));
        var tally = new Dictionary<string, int>();
        void Count(string key) => tally[key] = tally.GetValueOrDefault(key) + 1;
        int programs = 0, failed = 0;
        foreach (string archive in args.Skip(2))
        {
            var sarc = OdysseyParticleStudio.Formats.SarcArchive.Open(Path.Combine(romFs.ObjectDataDirectory, archive + ".szs"));
            var res = new BfresLibrary.ResFile(new MemoryStream(sarc.Entries.First(e => e.Name.EndsWith(".bfres")).Data.ToArray()));
            foreach (var shape in res.Models[0].Shapes.Values)
            {
                var material = res.Models[0].Materials[shape.MaterialIndex];
                if (!bfsha.ShaderModels.ContainsKey(material.ShaderAssign.ShadingModelName))
                {
                    Count($"! shader model {material.ShaderAssign.ShaderArchiveName}/{material.ShaderAssign.ShadingModelName}");
                    continue;
                }
                var sm = bfsha.ShaderModels[material.ShaderAssign.ShadingModelName];
                var options = material.ShaderAssign.ShaderOptions.Keys.Zip(material.ShaderAssign.ShaderOptions.Values.Select(v => v.String)).ToDictionary(p => p.First, p => p.Second);
                options["cSkinWeightNum"] = shape.VertexSkinCount.ToString();
                foreach (var (k, v) in new[] { ("enable_compose_footprint", "0"), ("enable_compose_capture", "0"), ("enable_add_stain_proc_texture_3d", "0"), ("compose_prog_texture0", "0"), ("enable_parallax_cubemap", "0"), ("is_output_motion_vec", "0"), ("material_lod_level", "0"), ("system_id", "0") })
                    options[k] = v;
                options = options.Where(o => sm.StaticOptions.ContainsKey(o.Key) || sm.DynamicOptions.ContainsKey(o.Key)).ToDictionary();
                int index;
                try { index = sm.GetProgramIndex(options); }
                catch (Exception ex) { Count($"! option error: {ex.Message}"); continue; }
                if (index < 0) { Count("! no program"); failed++; continue; }
                programs++;
                Count($"cRenderType={options.GetValueOrDefault("cRenderType", "?")}");
                var translated = ShaderTranslator.Translate(sm.GetVariation(index), index, compute: false);
                var program = sm.Programs[index];
                foreach (var stage in translated.Stages)
                {
                    if (stage.Error != null) { Count($"! {stage.Stage} error {stage.Error[..Math.Min(60, stage.Error.Length)]}"); failed++; continue; }
                    foreach (var symbol in stage.Symbols.Where(x => x.Kind is ReflectionKind.Sampler or ReflectionKind.UniformBlock))
                    {
                        var (names, locations) = symbol.Kind == ReflectionKind.Sampler
                            ? (sm.Samplers.Keys.ToList(), program.SamplerIndices)
                            : (sm.UniformBlocks.Keys.ToList(), program.UniformBlockIndices);
                        int i = locations.FindIndex(l => (stage.Stage == ShaderStageKind.Vertex ? l.VertexLocation : l.FragmentLocation) == symbol.Location);
                        Count($"map {stage.Stage} {symbol.Name} -> {(i >= 0 ? names[i] : "(none)")}");
                    }
                    foreach (Match m in Regex.Matches(stage.AnnotatedGlsl, @"uniform _(\w+)\b"))
                        Count($"{stage.Stage} block {m.Groups[1].Value}");
                    foreach (Match m in Regex.Matches(stage.AnnotatedGlsl, @"uniform (sampler\w+) (\w+);"))
                        Count($"{stage.Stage} {m.Groups[1].Value} {m.Groups[2].Value}");
                    foreach (Match m in Regex.Matches(stage.AnnotatedGlsl, @"layout \(location = (\d+)\) out vec4 (\w+);"))
                        if (stage.Stage == ShaderStageKind.Fragment) Count($"output {m.Groups[2].Value}@{m.Groups[1].Value}");
                    foreach (Match m in Regex.Matches(stage.AnnotatedGlsl, @"layout \(location = (\d+)\) in vec4 (a\w+);"))
                        Count($"input {m.Groups[2].Value}@{m.Groups[1].Value}");
                }
            }
        }
        Console.WriteLine($"{programs} programs, {failed} failures");
        foreach (var (key, n) in tally.OrderBy(k => k.Key))
            Console.WriteLine($"{n,5}  {key}");
        break;
    }
    case "children":
    {
        // Probe <romfs> children [count]: child emitters' emission fields next to their parent's particle life.
        int count = args.Length > 2 ? int.Parse(args[2]) : 12;
        var children = emitters.Where(e => e.IsChild).ToList();
        Console.WriteLine($"{children.Count} child emitters under {children.Select(c => c.Parent).Distinct().Count()} parents");
        Console.WriteLine($"  grandchildren (parent is itself a child): {children.Count(c => c.Parent!.IsChild)}");
        foreach (var g in new[] { ("isOneTime", (Func<EmitterNode, object>)(c => c.Data.Emission.isOneTime)), ("Start", c => c.Data.Emission.Start), ("Timing", c => c.Data.Emission.Timing), ("Duration", c => c.Data.Emission.Duration), ("Interval", c => c.Data.Emission.Interval), ("Rate", c => c.Data.Emission.Rate), ("EnableEmitterParticle", c => c.Data.ChildInheritance.EnableEmitterParticle) })
            Console.WriteLine($"  {g.Item1}: " + string.Join(", ", children.GroupBy(g.Item2).OrderByDescending(x => x.Count()).Take(8).Select(x => $"{x.Key}:{x.Count()}")));
        foreach (var c in children.Where((_, i) => i % Math.Max(1, children.Count / count) == 0).Take(count))
        {
            var e = c.Data.Emission; var inh = c.Data.ChildInheritance; var parent = c.Parent!.Data.ParticleData;
            Console.WriteLine($"{c.Path}: parent life {parent.Life}±{parent.LifeRandom} | oneTime={e.isOneTime} start={e.Start} timing={e.Timing} duration={e.Duration} rate={e.Rate} interval={e.Interval} | life {c.Data.ParticleData.Life} | inherit vel={inh.Velocity}@{inh.VelocityRate} scale={inh.Scale}@{inh.ScaleRate} rot={inh.Rotate} c0={inh.Color0} a0={inh.Alpha0} emitterParticle={inh.EnableEmitterParticle} | follow={c.Data.EmitterInfo.FollowType}");
        }
        break;
    }
    case "fields":
    {
        // Probe <romfs> fields [magic] [samples]: field and plugin payloads — sizes, then each 4-byte word as float/int across emitters.
        string? only = args.Length > 2 ? args[2] : null;
        int samples = args.Length > 3 ? int.Parse(args[3]) : 6;
        var subs = emitters.SelectMany(e => e.SubSections.Where(x => x.Description.Category is SectionCategory.Field or SectionCategory.Plugin).Select(x => (Emitter: e, Sub: x)))
            .Where(x => only == null || x.Sub.Magic == only).ToList();
        foreach (var g in subs.GroupBy(x => x.Sub.Magic).OrderByDescending(g => g.Count()))
        {
            Console.WriteLine($"== {g.Key}: {g.Count()} uses, sizes {string.Join(",", g.Select(x => x.Sub.DataSize).Distinct())}, calc {string.Join(",", g.GroupBy(x => x.Emitter.Data.EmitterInfo.CalcType).Select(c => $"{c.Key}:{c.Count()}"))}");
            int size = g.Max(x => x.Sub.DataSize);
            for (int o = 0; o + 4 <= size; o += 4)
            {
                var words = g.Where(x => x.Sub.DataSize >= o + 4).Select(x => BitConverter.ToUInt32(x.Sub.Section.Data, o)).ToList();
                string Fmt(uint w) { float f = BitConverter.UInt32BitsToSingle(w); return w < 0x10000 ? $"i{w}" : float.IsFinite(f) && MathF.Abs(f) < 1e7 ? $"{f:0.###}" : $"0x{w:X8}"; }
                Console.WriteLine($"  +{o:X2}: " + string.Join("  ", words.GroupBy(w => w).OrderByDescending(x => x.Count()).Take(8).Select(x => $"{Fmt(x.Key)}×{x.Count()}")));
            }
            foreach (var x in g.Where((_, i) => i % Math.Max(1, g.Count() / samples) == 0).Take(samples))
                Console.WriteLine($"  {x.Emitter.Path}: " + string.Join(" ", Enumerable.Range(0, x.Sub.DataSize / 4).Select(i => { uint w = BitConverter.ToUInt32(x.Sub.Section.Data, i * 4); float f = BitConverter.UInt32BitsToSingle(w); return w < 0x10000 ? $"i{w}" : $"{f:0.###}"; })));
        }
        break;
    }
    case "bounds":
    {
        // Probe <romfs> bounds <set> [frame]: per emitter, particle count and position range at a frame, plus its limitations.
        var set = catalog.Resources.SelectMany(r => r.EmitterSets).First(s => s.Name == args[2]);
        float at = args.Length > 3 ? float.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : 60;
        var sim = new OdysseyParticleStudio.Sim.EffectSimulation(set);
        var list = new List<OdysseyParticleStudio.Sim.SimParticle>();
        sim.Evaluate(at, list);
        foreach (var e in sim.Emitters)
        {
            var ps = list.Where(p => p.Emitter == e.Index).ToList();
            if (ps.Count == 0) { Console.WriteLine($"{e.Definition.Name}: none"); continue; }
            var min = ps.Aggregate(new System.Numerics.Vector3(float.MaxValue), (m, p) => System.Numerics.Vector3.Min(m, p.Position));
            var max = ps.Aggregate(new System.Numerics.Vector3(float.MinValue), (m, p) => System.Numerics.Vector3.Max(m, p.Position));
            Console.WriteLine($"{e.Definition.Name}: {ps.Count} particles, {min:0} .. {max:0}, scale ~{ps.Average(p => p.Scale.X):0.##}, a0 ~{ps.Average(p => p.Color0.W):0.##} | fields {string.Join(",", e.Definition.Fields.Select(f => f.GetType().Name))} | {string.Join("; ", e.Definition.Limitations)}");
        }
        break;
    }
    case "fieldtime":
    {
        // Probe <romfs> fieldtime [frame]: sets with fields, slowest first to evaluate at a frame from scratch.
        float at = args.Length > 2 ? float.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : 120;
        var list = new List<OdysseyParticleStudio.Sim.SimParticle>();
        var times = new List<(double Ms, string Name, int Count)>();
        foreach (var set in catalog.Resources.SelectMany(r => r.EmitterSets).Where(s => s.AllEmitters.Any(e => e.SubSections.Any(x => x.Description.Category == SectionCategory.Field))))
        {
            var sim = new OdysseyParticleStudio.Sim.EffectSimulation(set);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            sim.Evaluate(at, list);
            double first = sw.Elapsed.TotalMilliseconds;
            times.Add((first, set.Name, list.Count));
        }
        Console.WriteLine($"{times.Count} sets, total {times.Sum(t => t.Ms):0} ms");
        foreach (var t in times.OrderByDescending(t => t.Ms).Take(12))
            Console.WriteLine($"  {t.Ms,8:0.0} ms  {t.Count,6} particles  {t.Name}");
        break;
    }
    case "effectflags":
    {
        // Probe <romfs> effectflags: combinations of EffectDataBase flags, split by whether the effect names a joint.
        var effects = catalog.Database.Actors.SelectMany(a => a.Effects).ToList();
        foreach (var flag in effects.SelectMany(e => e.Flags).Distinct().Order())
            Console.WriteLine($"  flag {flag}: {effects.Count(e => e.Flags.Contains(flag))} effects, e.g. {string.Join(", ", effects.Where(e => e.Flags.Contains(flag)).Take(3))}");
        foreach (var g in effects.GroupBy(e => (Joint: e.JointName != null, Flags: string.Join("+", e.Flags.Order()))).OrderByDescending(g => g.Count()).Take(20))
            Console.WriteLine($"{g.Count(),5}  joint={g.Key.Joint,-5} {g.Key.Flags}   e.g. {string.Join(", ", g.Take(3))}");
        break;
    }
    case "fluc":
    {
        // Probe <romfs> fluc: fluctuation settings across emitters, and which wave bits their shaders test.
        foreach (var g in emitters.GroupBy(e => (e.Data.ParticleFluctuation.IsApplyAlpha, e.Data.ParticleFluctuation.IsApplayScale, e.Data.ParticleFluctuation.IsWaveType)).OrderByDescending(g => g.Count()))
        {
            var sample = g.First();
            var vs = ShaderTranslator.TranslateCached(sample.Set.Resource, sample.Data.ShaderReferences.ShaderIndex).GetStage(ShaderStageKind.Vertex)?.AnnotatedGlsl ?? "";
            bool Tests(string mask) => vs.Contains($"data[5].x) & {mask};") || vs.Contains($"{mask} & floatBitsToInt(sysEmitterStaticUniformBlock.data[5].x)");
            Console.WriteLine($"alpha={g.Key.IsApplyAlpha} scale={g.Key.IsApplayScale} wave={g.Key.IsWaveType} n={g.Count(),5}  tests 1/2/4: {Tests("1")}/{Tests("2")}/{Tests("4")}  e.g. {sample.Path}");
            foreach (var e in g.Take(3))
            {
                var f = e.Data.ParticleFluctuation; var st = e.Data.EmitterStatic;
                Console.WriteLine($"    {e.Path}: scaleY={f.IsApplayScaleY} phaseRnd={f.IsPhaseRandomX}/{f.IsPhaseRandomY} pad={f.padding1}/{f.padding2}/{f.padding3} amp=({st.AmplitudeX},{st.AmplitudeY}) cycle=({st.CycleX},{st.CycleY}) phase=({st.PhaseInitX},{st.PhaseRndX})");
            }
        }
        break;
    }
    case "set":
    {
        // Probe <romfs> set <SetName>: one line per emitter with the fields that pick the render path.
        foreach (var e in emitters.Where(x => x.Set.Name == args[2]))
        {
            var d = e.Data;
            Console.WriteLine($"{e.Path,-48} calc={d.EmitterInfo.CalcType} shader={d.Combiner?.ShaderType} cp={d.Combiner?.ColorCombinerProcess}/{d.Combiner?.AlphaCombinerProcess} blend={d.RenderState.BlendType} bb={d.ParticleData.BillboardType} mesh={e.ParticlePrimitive?.Name} tex={string.Join(",", e.UsedSamplers().Select(s => s.Texture?.Name))} variation={d.ShaderReferences.ShaderIndex}");
        }
        break;
    }
    case "textures":
    {
        // Probe <romfs> textures <Set/Emitter[/Child]>: an emitter's textures, and each one's middle row of texels.
        var e = emitters.First(x => x.Path == args[2]);
        foreach (var (slot, sampler, texture) in e.UsedSamplers())
        {
            Console.WriteLine($"slot {slot}: {texture?.Name} {texture?.Format} {texture?.Width}x{texture?.Height} map={string.Join("", texture?.ChannelMapping ?? [])} wrap={sampler.WrapU}/{sampler.WrapV}");
            if (texture == null) continue;
            var decoded = OdysseyParticleStudio.Vfx.Textures.TextureDecoder.Decode(texture, 64);
            var s = decoded.Surfaces[0];
            int bpp = s.Data.Length / (s.Width * s.Height);
            Console.WriteLine($"  decoded {s.Width}x{s.Height} {bpp} B/px; middle row: " + string.Join(" ",
                Enumerable.Range(0, 16).Select(i => i * s.Width / 16).Select(x => string.Join(",", s.Data.Skip(((s.Height / 2) * s.Width + x) * bpp).Take(bpp)))));
        }
        break;
    }
    case "presets":
    {
        // Probe <romfs> presets: one line per graphics preset (fog, height fog, tonemap, sky).
        var graphics = OdysseyParticleStudio.Smo.Graphics.GraphicsLibrary.Load(romFs);
        foreach (var name in graphics.PresetNames)
        {
            if (graphics.GetPreset(name) is not { } p) { Console.WriteLine($"(unreadable) {name}"); continue; }
            Console.WriteLine($"{p.Fog.Enabled,5} def={p.Fog.Deferred,-5} start={p.Fog.Start,8:0} slope={p.Fog.Slope,6:0.###} max={p.Fog.Max,4:0.##} sky={p.Fog.ApplySky,-5} | " +
                              $"y={p.YFog.Enabled,-5} def={p.YFog.Deferred,-5} start={p.YFog.Start,7:0} blend={p.YFog.BlendType} | tone={p.Hdr.ToneMapType} exp={p.Hdr.Exposure:0.##} toon={p.Hdr.ToonShadeRate:0.##} | {p.SkyName} | {name}");
        }
        break;
    }
    case "ccstages":
    {
        // Probe <romfs> ccstages: stage areas whose preset has a non-identity colour correction, with how far mid grey moves.
        var graphics = OdysseyParticleStudio.Smo.Graphics.GraphicsLibrary.Load(romFs);
        foreach (var stage in graphics.StageNames)
            foreach (var (area, i) in graphics.GetStageAreas(stage).Select((a, i) => (a, i)))
                if (graphics.GetColorCorrection(area.PresetName) is { IsIdentity: false } cc)
                {
                    var grey = cc.Apply(new System.Numerics.Vector3(0.5f));
                    Console.WriteLine($"{stage}/{i}  toy={cc.ToyCamera} grey→{grey} level1={cc.ToyLevel1} sat={cc.Saturation} gamma={cc.Gamma}");
                }
        break;
    }
    case "fogstages":
    {
        // Probe <romfs> fogstages [max start]: stage areas whose separate-pass distance fog starts within the given distance.
        var graphics = OdysseyParticleStudio.Smo.Graphics.GraphicsLibrary.Load(romFs);
        float maxStart = args.Length > 2 ? float.Parse(args[2]) : 2000;
        foreach (var stage in graphics.StageNames)
            foreach (var (area, i) in graphics.GetStageAreas(stage).Select((a, i) => (a, i)))
                if (graphics.GetPreset(area.PresetName) is { Fog: { Enabled: true, Deferred: false } fog } && fog.Start < maxStart)
                    Console.WriteLine($"{stage}/{i}  start={fog.Start:0} slope={fog.Slope:0.###} max={fog.Max:0.##} color={fog.Color}");
        break;
    }
    case "preset":
    {
        // Probe <romfs> preset <Stage[/area]|preset name>: a graphics preset's light, fog, HDR and light maps.
        var graphics = OdysseyParticleStudio.Smo.Graphics.GraphicsLibrary.Load(romFs);
        string name = args[2];
        var areas = graphics.GetStageAreas(name.Split('/')[0]);
        if (areas.Count > 0)
        {
            foreach (var (a, i) in areas.Select((a, i) => (a, i)))
                Console.WriteLine($"  area {i}: {a.AreaName} {a.Suffix} -> {a.PresetName} cube={a.CubeMapUnit} base={a.BaseAngle}");
            name = areas[name.Contains('/') ? int.Parse(name.Split('/')[1]) : 0].PresetName;
        }
        var p = graphics.GetPreset(name) ?? throw new InvalidOperationException($"no preset {name}");
        Console.WriteLine($"{p.Name}: light {p.LightColor} angle {p.LightAngle} dir {p.LightDirection} sky {p.SkyName}");
        Console.WriteLine($"  hdr {p.Hdr}");
        Console.WriteLine($"  fog {p.Fog}\n  yfog {p.YFog}");
        foreach (var c in p.Categories)
        {
            Console.WriteLine($"  category {c}");
            if (c.MapName != null && graphics.GetLightMap(c.MapName) is { } map)
                foreach (var l in map.Lights)
                    Console.WriteLine($"     light {l}");
        }
        break;
    }
    case "sharc":
    {
        // Probe <romfs> sharc <ShaderData archive> [program [vertex|fragment] [MACRO=value,...]]: agl source archive programs and
        // macros, or one stage's built GLSL.
        var sarc = OdysseyParticleStudio.Formats.SarcArchive.Open(Path.Combine(romFs.Root, "ShaderData", args[2] + ".szs"));
        var archive = AglShaderArchive.Read(sarc.Entries.First(e => e.Name.EndsWith(".sharc")).Data.Span);
        if (args.Length > 3)
        {
            var program = archive.FindProgram(args[3]) ?? throw new InvalidOperationException($"no program {args[3]}");
            var macros = args.Length > 5 ? args[5].Split(',').Select(m => m.Split('=')).ToDictionary(m => m[0], m => m[1]) : null;
            Console.WriteLine(archive.BuildStage(program, args.Length > 4 && args[4].StartsWith('f'), macros));
            break;
        }
        Console.WriteLine($"{archive.Name}: {archive.Programs.Count} programs, {archive.Sources.Count} sources");
        foreach (var program in archive.Programs)
            Console.WriteLine($"  {program.Name}: vs {Src(program.VertexSource)} fs {Src(program.FragmentSource)}  " +
                              string.Join("  ", program.Macros.Select(m => $"{m.Name}=[{string.Join(",", m.Values)}]")));
        string Src(int i) => i >= 0 && i < archive.Sources.Count ? archive.Sources[i].Name : i.ToString();
        break;
    }
    case "objfiles":
    {
        // Probe <romfs> objfiles [regex]: how many ObjectData archives contain each file name (matching the regex), with examples.
        var filter = new Regex(args.Length > 2 ? args[2] : ".");
        var hits = new Dictionary<string, List<string>>();
        foreach (var path in Directory.EnumerateFiles(romFs.ObjectDataDirectory, "*.szs"))
        {
            OdysseyParticleStudio.Formats.SarcArchive sarc;
            try { sarc = OdysseyParticleStudio.Formats.SarcArchive.Open(path); } catch { continue; }
            foreach (var entry in sarc.Entries.Where(e => filter.IsMatch(e.Name)))
            {
                if (!hits.TryGetValue(entry.Name, out var list)) hits[entry.Name] = list = [];
                list.Add(Path.GetFileNameWithoutExtension(path));
            }
        }
        foreach (var (name, list) in hits.OrderByDescending(h => h.Value.Count))
            Console.WriteLine($"{list.Count,5}  {name}  e.g. {string.Join(", ", list.Take(4))}");
        break;
    }
    case "shaderarc":
    {
        // Probe <romfs> shaderarc <ShaderData archive> [model [program|option=value,... [out.glsl]]]: the BFSHAs in an archive,
        // their models (options, blocks with uniforms, samplers, attributes), and optionally one program translated.
        var sarc = OdysseyParticleStudio.Formats.SarcArchive.Open(Path.Combine(romFs.Root, "ShaderData", args[2] + ".szs"));
        foreach (var entry in sarc.Entries.Where(e => e.Name.EndsWith(".bfsha")))
        {
            var bfsha = new ShaderLibrary.BfshaFile(new MemoryStream(entry.Data.ToArray()));
            foreach (var (name, sm) in bfsha.ShaderModels.Keys.Zip(bfsha.ShaderModels.Values))
            {
                if (args.Length > 3 && name != args[3]) continue;
                Console.WriteLine($"{entry.Name} / {name}: {sm.Programs.Count} programs");
                foreach (var (kind, options) in new[] { ("static", sm.StaticOptions), ("dynamic", sm.DynamicOptions) })
                    foreach (var (key, option) in options.Keys.Zip(options.Values))
                        Console.WriteLine($"   {kind} {key} = {option.DefaultChoice} [{string.Join(",", option.Choices.Keys)}]");
                foreach (var (key, block) in sm.UniformBlocks.Keys.Zip(sm.UniformBlocks.Values))
                {
                    Console.WriteLine($"   block {key} ({block.Size} bytes, {block.Type})" + (block.DefaultBuffer is { Length: > 0 } def ? $" defaults [{string.Join(", ", Enumerable.Range(0, Math.Min(def.Length / 4, 16)).Select(i => BitConverter.ToSingle(def, i * 4).ToString("0.###")))}]" : ""));
                    foreach (var (u, uniform) in block.Uniforms.Keys.Zip(block.Uniforms.Values))
                        Console.WriteLine($"      {u} @{uniform.DataOffset - 1}");
                }
                Console.WriteLine($"   samplers [{string.Join(", ", sm.Samplers.Keys.Zip(sm.Samplers.Values).Select(p => $"{p.First}({p.Second.Annotation})"))}]");
                Console.WriteLine($"   attributes [{string.Join(", ", sm.Attributes.Keys.Zip(sm.Attributes.Values).Select(p => $"{p.First}@{p.Second.Location}"))}]");
                if (args.Length <= 4) continue;

                int index;
                if (args[4].Contains('='))
                {
                    var wanted = args[4].Split(',').Select(o => o.Split('=')).ToDictionary(o => o[0], o => o[1]);
                    var options = sm.StaticOptions.Keys.Zip(sm.StaticOptions.Values).Concat(sm.DynamicOptions.Keys.Zip(sm.DynamicOptions.Values))
                        .ToDictionary(p => p.First, p => wanted.GetValueOrDefault(p.First, p.Second.DefaultChoice));
                    index = sm.GetProgramIndex(options);
                }
                else index = int.Parse(args[4]);
                Console.WriteLine($"   program {index}");
                if (index < 0) continue;
                var program = sm.Programs[index];
                Console.WriteLine("   block locations: " + string.Join(", ", sm.UniformBlocks.Keys.Select((k, i) => $"{k}=v{program.UniformBlockIndices[i].VertexLocation}/f{program.UniformBlockIndices[i].FragmentLocation}")));
                Console.WriteLine("   sampler locations: " + string.Join(", ", sm.Samplers.Keys.Select((k, i) => $"{k}=v{program.SamplerIndices[i].VertexLocation}/f{program.SamplerIndices[i].FragmentLocation}")));
                var translated = ShaderTranslator.Translate(sm.GetVariation(program), index, compute: false);
                foreach (var stage in translated.Stages)
                    Console.WriteLine($"   --- {stage.Stage} {(stage.Error ?? "ok")}");
                if (args.Length > 5)
                    File.WriteAllText(args[5], string.Join("\n// ======\n", translated.Stages.Select(s => s.AnnotatedGlsl)));
            }
        }
        break;
    }
    case "combiner":
    {
        var fields = typeof(EffectLibrary.EFT2.EmitterCombiner).GetFields();
        foreach (var f in fields)
            Console.WriteLine($"{f.Name}: " + string.Join(", ", emitters.Where(e => e.Data.Combiner != null)
                .GroupBy(e => f.GetValue(e.Data.Combiner)).OrderByDescending(g => g.Count()).Take(10).Select(g => $"{g.Key}:{g.Count()}")));
        Console.WriteLine("blend: " + string.Join(", ", emitters.GroupBy(e => e.Data.RenderState.BlendType).Select(g => $"{g.Key}:{g.Count()}")));
        Console.WriteLine("depthTest/mask: " + string.Join(", ", emitters.GroupBy(e => $"{e.Data.RenderState.IsDepthTest}/{e.Data.RenderState.IsDepthMask}").Select(g => $"{g.Key}:{g.Count()}")));
        Console.WriteLine("displaySide: " + string.Join(", ", emitters.GroupBy(e => e.Data.RenderState.DisplaySide).Select(g => $"{g.Key}:{g.Count()}")));
        Console.WriteLine("alphaTest: " + string.Join(", ", emitters.GroupBy(e => $"{e.Data.RenderState.IsAlphaTest}/{e.Data.RenderState.AlphaFunc}").Select(g => $"{g.Key}:{g.Count()}")));
        Console.WriteLine("sortType: " + string.Join(", ", emitters.GroupBy(e => e.Data.EmitterInfo.SortType).Select(g => $"{g.Key}:{g.Count()}")));
        Console.WriteLine("drawPath: " + string.Join(", ", emitters.GroupBy(e => e.Data.EmitterInfo.DrawPath).OrderByDescending(g => g.Count()).Take(8).Select(g => $"{g.Key}:{g.Count()}")));
        Console.WriteLine("patType: " + string.Join(", ", emitters.GroupBy(e => $"{e.Data.TextureAnim0.PatternAnimType}").Select(g => $"{g.Key}:{g.Count()}")));
        break;
    }
}
return 0;

static string Short(string p) => Regex.Replace(p.Replace("sysViewUniformBlock.data[12]", "billboardRows").Replace("sysEmitterDynamicUniformBlock.data[2].w", "dynTime.w"), "Attr", "");
