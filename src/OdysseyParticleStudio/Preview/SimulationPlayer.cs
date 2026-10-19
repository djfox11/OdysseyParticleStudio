using System.Diagnostics;
using System.Numerics;
using OdysseyParticleStudio.Sim;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.Preview;

/// <summary>Playback state for the effect being previewed: current frame, play/pause, looping and visibility.</summary>
public sealed class SimulationPlayer
{
    /// <summary>Loop length used for effects that never end on their own (continuous emitters).</summary>
    public const float DefaultContinuousLength = 300;

    private uint _seed = 1;
    private float _lastEvaluatedFrame = float.NaN;
    private int _lastHiddenHash;

    public EffectSimulation? Simulation { get; private set; }
    public EmitterSetNode? Set { get; private set; }
    public List<SimParticle> Particles { get; } = [];
    public HashSet<int> HiddenEmitters { get; } = [];

    public float Frame { get; set; }
    public bool Playing { get; set; } = true;
    public bool Loop { get; set; } = true;
    public float Speed { get; set; } = 1;
    public float ContinuousLength { get; set; } = DefaultContinuousLength;
    public uint Seed => _seed;

    /// <summary>Uniform scale applied to the whole effect (a preview override).</summary>
    public float EffectScale { get; private set; } = 1;

    /// <summary>Multiplier on all gravity (a preview override).</summary>
    public float GravityScale { get; private set; } = 1;

    public void SetOverrides(float effectScale, float gravityScale)
    {
        if (effectScale == EffectScale && gravityScale == GravityScale)
            return;
        bool rescaled = effectScale != EffectScale;
        EffectScale = effectScale;
        GravityScale = gravityScale;
        Rebuild();
        if (rescaled)
            EstimateBounds();
    }
    public TimeSpan LastEvaluateTime { get; private set; }

    /// <summary>Centre and radius that frame the effect, estimated when it is loaded.</summary>
    public (Vector3 Center, float Radius) Bounds { get; private set; } = (Vector3.Zero, 100);

    /// <summary>Length of the timeline: the effect's natural end, or <see cref="ContinuousLength"/>.</summary>
    public float Length => Simulation?.EndFrame is { } end ? MathF.Max(1, MathF.Ceiling(end)) : ContinuousLength;

    public bool IsContinuous => Simulation is { EndFrame: null };

    public void Show(EmitterSetNode set)
    {
        if (ReferenceEquals(set, Set))
            return;
        Set = set;
        HiddenEmitters.Clear();
        Frame = 0;
        Rebuild();
        EstimateBounds();
    }

    public void Reseed()
    {
        _seed = SimRandom.Hash(_seed + 1);
        Rebuild();
    }

    public void Restart()
    {
        Frame = 0;
        Playing = true;
    }

    public void Step(int frames)
    {
        Playing = false;
        Frame = Math.Clamp(MathF.Round(Frame) + frames, 0, Length);
    }

    /// <summary>Advances playback by a real-time delta (the game runs at 60 frames per second).</summary>
    public void Update(float deltaSeconds)
    {
        if (!Playing || Simulation == null)
            return;
        Frame += deltaSeconds * 60f * Speed;
        if (Frame > Length)
        {
            if (Loop)
                Frame = 0;
            else
            {
                Frame = Length;
                Playing = false;
            }
        }
    }

    /// <summary>Evaluates particles for the current frame (skipped when nothing changed).</summary>
    public void Evaluate()
    {
        if (Simulation == null)
            return;
        int hiddenHash = HiddenEmitters.Aggregate(17, (h, i) => h * 31 + i);
        if (Frame == _lastEvaluatedFrame && hiddenHash == _lastHiddenHash)
            return;
        var sw = Stopwatch.StartNew();
        Simulation.Evaluate(Frame, Particles, HiddenEmitters);
        LastEvaluateTime = sw.Elapsed;
        _lastEvaluatedFrame = Frame;
        _lastHiddenHash = hiddenHash;
    }

    private void Rebuild()
    {
        Simulation = Set == null ? null : new EffectSimulation(Set, new SimulationSettings
        {
            Seed = _seed,
            Transform = Matrix4x4.CreateScale(EffectScale),
            GravityScale = GravityScale,
        });
        _lastEvaluatedFrame = float.NaN;
    }

    private void EstimateBounds()
    {
        if (Simulation == null)
            return;
        var points = new List<Vector3>();
        var buffer = new List<SimParticle>();
        float length = Length;
        for (int i = 1; i <= 8; i++)
        {
            Simulation.Evaluate(length * i / 9f, buffer);
            foreach (var p in buffer.Take(2000))
                points.Add(p.Position);
        }
        if (points.Count == 0)
        {
            Bounds = (Vector3.Zero, 100);
            return;
        }
        var center = points.Aggregate(Vector3.Zero, (a, p) => a + p) / points.Count;
        var distances = points.Select(p => Vector3.Distance(p, center)).OrderBy(d => d).ToList();
        float radius = distances[(int)(distances.Count * 0.9f)];
        float scale = buffer.Count > 0 ? buffer.Average(p => MathF.Max(p.Scale.X, p.Scale.Y)) : 0;
        Bounds = (center, MathF.Max(radius + scale, 10));
    }
}
