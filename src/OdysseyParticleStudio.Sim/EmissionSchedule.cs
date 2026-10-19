namespace OdysseyParticleStudio.Sim;

/// <summary>One emission: <see cref="Count"/> particles born at <see cref="Frame"/>.</summary>
public readonly record struct EmissionEvent(int Index, float Frame, int Count, int FirstParticle);

/// <summary>
/// When an emitter emits, and how many particles. This is the only sequential part of the simulation:
/// random intervals and fractional rates accumulate. It is cheap (one entry per emission, not per particle),
/// is built lazily, and is cached so scrubbing backwards costs nothing.
/// </summary>
public sealed class EmissionSchedule
{
    /// <summary>Safety cap on how far ahead a schedule is built.</summary>
    public const int MaxFrame = 1_000_000;

    private readonly EmitterDefinition _def;
    private readonly List<EmissionEvent> _events = [];
    private SimRandom _rng;
    private float _nextFrame;
    private float _accumulator;
    private int _particleCount;
    private bool _exhausted;
    private readonly float? _stopFrame;

    /// <param name="stopFrame">Frame from which nothing is emitted (the effect was stopped), or null.</param>
    public EmissionSchedule(EmitterDefinition definition, uint seed, float? stopFrame = null)
    {
        _stopFrame = stopFrame;
        _def = definition;
        _rng = new SimRandom(SimRandom.Combine(seed, 0x5C4ED));
        _nextFrame = definition.StartFrame;
        // Start half-way so a one-shot fractional rate rounds instead of truncating to zero.
        _accumulator = 0.5f;
        _exhausted = !definition.Emits;
    }

    public IReadOnlyList<EmissionEvent> Events => _events;

    /// <summary>True once a finite emitter has passed its emission window.</summary>
    public bool IsExhausted => _exhausted;

    /// <summary>Ensures every emission at or before <paramref name="frame"/> is known.</summary>
    public void EnsureUntil(float frame)
    {
        frame = MathF.Min(frame, MaxFrame);
        while (!_exhausted && _nextFrame <= frame)
        {
            if ((_def.EmissionEnd is { } end && _nextFrame >= end) || (_stopFrame is { } stop && _nextFrame >= stop))
            {
                _exhausted = true;
                break;
            }

            float rate = _def.RateAt(_nextFrame);
            if (_def.RateRandom > 0)
                rate *= 1 + _rng.NextSigned() * _def.RateRandom; // assumption: RateRandom is a ± percentage
            _accumulator += MathF.Max(0, rate);
            int count = (int)_accumulator;
            _accumulator -= count;

            if (count > 0)
            {
                _events.Add(new EmissionEvent(_events.Count, _nextFrame, count, _particleCount));
                _particleCount += count;
            }

            _nextFrame += _def.IntervalPeriod + _rng.NextInt(_def.IntervalRandom);
        }
    }

    /// <summary>Index of the first event at or after <paramref name="frame"/> (binary search over the cached events).</summary>
    public int FirstEventAtOrAfter(float frame)
    {
        int lo = 0, hi = _events.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_events[mid].Frame < frame) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>Particles emitted up to and including <paramref name="frame"/>.</summary>
    public int EmittedBy(float frame)
    {
        EnsureUntil(frame);
        int after = FirstEventAtOrAfter(MathF.BitIncrement(frame));
        if (after == 0)
            return 0;
        var last = _events[after - 1];
        return last.FirstParticle + last.Count;
    }
}
