namespace OdysseyParticleStudio.Smo.Actors;

/// <summary>An effect started on an actor: which resource variant, when (actor time in frames), and when it was stopped.</summary>
public sealed record EffectInstance(ActorEffect Effect, EffectResourceRef Resource, float StartTime, float? StopTime, string Cause);

/// <summary>
/// The effects an action triggers, as a pure function of the playback time, so the preview can scrub and replay.
/// The rules follow al::ActionEffectCtrl as far as the data shows (that code isn't decompiled yet):
/// <list type="bullet">
/// <item>an effect starts whenever the animation passes its StartFrame, including on every loop;
/// StartFrame -1 starts it once when the action starts;</item>
/// <item>EndFrame stops it (particles live on);</item>
/// <item>a continuous effect that is still running isn't started again on the next loop.</item>
/// </list>
/// KeepEmitter only matters when the action changes, which a single-action timeline doesn't model.
/// </summary>
public static class ActionTimeline
{
    /// <summary>Cap on the instances one binding can produce (very long playback of a short looping action).</summary>
    public const int MaxStartsPerBinding = 512;

    /// <summary>Effects bound to an action.</summary>
    public static IEnumerable<(ActorEffect Effect, EffectAction Action)> Bindings(ActorEffectTable? table, string action) =>
        table?.Effects.SelectMany(e => e.Actions.Where(a => a.ActionName == action).Select(a => (e, a))) ?? [];

    /// <summary>The resource an effect uses on a floor material (MaterialType); the default entry when there's no match.</summary>
    public static EffectResourceRef? Resource(ActorEffect effect, string? materialType) =>
        effect.Resources.FirstOrDefault(r => materialType != null && r.MaterialType == materialType)
        ?? effect.Resources.FirstOrDefault(r => r.MaterialType == null)
        ?? effect.Resources.FirstOrDefault();

    /// <param name="frameCount">Animation length; 0 when the action has no animation (its effects start once).</param>
    /// <param name="time">Frames since the action started.</param>
    /// <param name="manual">Effects started by hand (the game starts these from code), with their start time.</param>
    /// <param name="duration">Frames an instance of a resource lives (until its last particle dies), or null if forever.</param>
    /// <returns>Instances started at or before <paramref name="time"/> that may still have particles.</returns>
    public static List<EffectInstance> Build(ActorEffectTable? table, string action, int frameCount, bool loop, float time,
        string? materialType, IEnumerable<(ActorEffect Effect, float Time)> manual, Func<EffectResourceRef, float?> duration)
    {
        var result = new List<EffectInstance>();
        foreach (var (effect, binding) in Bindings(table, action))
        {
            if (Resource(effect, materialType) is not { } resource)
                continue;
            float? lifetime = duration(resource);
            float? runningUntil = null;
            foreach (float start in Starts(binding, frameCount, loop, time))
            {
                // A continuous effect that's still emitting isn't restarted.
                if (runningUntil is not { } until || start >= until)
                {
                    float? stop = binding.EndFrame is { } end && end > binding.StartFrame
                        ? start + (end - Math.Max(0, binding.StartFrame))
                        : null;
                    runningUntil = lifetime == null ? stop ?? float.PositiveInfinity : null;
                    if (IsAlive(start, stop, lifetime, time))
                        result.Add(new EffectInstance(effect, resource, start, stop, action));
                }
            }
        }

        foreach (var (effect, start) in manual)
        {
            if (start <= time && Resource(effect, materialType) is { } resource && IsAlive(start, null, duration(resource), time))
                result.Add(new EffectInstance(effect, resource, start, null, "manual"));
        }
        return result;
    }

    /// <summary>Times (frames since the action started) at which a binding starts its effect, up to <paramref name="time"/>.</summary>
    public static IEnumerable<float> Starts(EffectAction binding, int frameCount, bool loop, float time)
    {
        if (binding.StartFrame < 0)
        {
            yield return 0;
            yield break;
        }
        float first = binding.StartFrame;
        bool reachable = frameCount <= 0 || first <= frameCount;
        if (!reachable || first > time)
            yield break;
        if (!loop || frameCount <= 0)
        {
            yield return first;
            yield break;
        }
        // Only the most recent starts matter once older instances have certainly ended.
        int count = (int)((time - first) / frameCount) + 1;
        int skip = Math.Max(0, count - MaxStartsPerBinding);
        for (int k = skip; k < count; k++)
            yield return first + k * frameCount;
    }

    private static bool IsAlive(float start, float? stop, float? lifetime, float time) =>
        lifetime is not { } life || start + life >= time || stop is { } s && s > time;
}
