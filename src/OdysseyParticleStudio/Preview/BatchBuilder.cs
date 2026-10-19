using System.Numerics;
using EffectLibrary.EFT2;
using OdysseyParticleStudio.Rendering;
using OdysseyParticleStudio.Sim;

namespace OdysseyParticleStudio.Preview;

/// <summary>Turns one effect simulation's particles into render batches (one per emitter, with its textures).</summary>
public static class BatchBuilder
{
    /// <param name="frame">The simulation's frame (each effect instance has its own).</param>
    /// <param name="isVisible">Emitter filter (show/hide, solo), or null for all.</param>
    /// <param name="focusIndex">Emitter to highlight (others are dimmed), or -1.</param>
    public static void Add(List<EmitterBatch> batches, EffectSimulation simulation, IReadOnlyList<SimParticle> particles, float frame,
        Vector3 cameraPosition, TextureCache textures, Func<int, bool>? isVisible = null, int focusIndex = -1)
    {
        var byEmitter = new List<SimParticle>[simulation.Emitters.Count];
        foreach (var p in particles)
            (byEmitter[p.Emitter] ??= []).Add(p);

        foreach (var emitter in simulation.Emitters)
        {
            var list = byEmitter[emitter.Index];
            if (list == null || (isVisible != null && !isVisible(emitter.Index)))
                continue;
            var def = emitter.Definition;

            // SortType: 0 keeps emission order; other values sort back to front (assumption).
            if (def.Data.EmitterInfo.SortType != 0)
                list.Sort((a, b) => Vector3.DistanceSquared(b.Position, cameraPosition).CompareTo(Vector3.DistanceSquared(a.Position, cameraPosition)));
            if (focusIndex >= 0 && emitter.Index != focusIndex)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var p = list[i];
                    p.Color0.W *= 0.2f;
                    list[i] = p;
                }
            }

            var gpuTextures = new GpuTexture?[3];
            var samplers = new TextureSampler?[3];
            foreach (var (slot, sampler, texture) in def.Node.UsedSamplers())
            {
                if (slot > 2) continue;
                samplers[slot] = sampler;
                gpuTextures[slot] = texture != null ? textures.Get(texture, thumbnail: false) : null;
            }

            IReadOnlyList<Stripe>? stripes = null;
            if (def.Stripe is { } stripe && emitter is EmitterSimulation source)
            {
                stripes = StripeBuilder.Build(stripe, list, frame,
                    (p, at) => source.TryEvaluate(p.Spawn, at, out var past) ? past : null, emitter.StateAt(frame).Transform);
            }

            batches.Add(new EmitterBatch
            {
                Stripes = stripes,
                Definition = def,
                Particles = list,
                State = emitter.StateAt(frame),
                Textures = gpuTextures,
                Samplers = samplers,
                Mesh = def.Node.ParticlePrimitive,
                Frame = frame,
            });
        }
    }
}
