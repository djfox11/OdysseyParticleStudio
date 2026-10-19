using System.Threading;
using OdysseyParticleStudio.Vfx;
using OdysseyParticleStudio.Vfx.Textures;

namespace OdysseyParticleStudio.Rendering;

/// <summary>
/// Decodes textures on worker threads and uploads them on the render thread. Thumbnails decode only the
/// mips at or below <see cref="ThumbnailSize"/>, so filling the gallery stays cheap.
/// </summary>
public sealed class TextureCache : IDisposable
{
    public const int ThumbnailSize = 128;

    private sealed class Slot
    {
        public GpuTexture? Texture;
        public string? Error;
    }

    private readonly Dictionary<(TextureEntry, bool), Slot> _slots = new();
    private readonly SemaphoreSlim _decodeLimit = new(Math.Max(1, Environment.ProcessorCount - 2));
    private bool _disposed;

    public int PendingCount { get; private set; }

    /// <summary>Returns the GPU texture if ready; otherwise starts loading it and returns null.</summary>
    public GpuTexture? Get(TextureEntry entry, bool thumbnail, out string? error)
    {
        if (!_slots.TryGetValue((entry, thumbnail), out var slot))
        {
            slot = new Slot();
            _slots[(entry, thumbnail)] = slot;
            StartLoad(entry, thumbnail, slot);
        }
        error = slot.Error;
        return slot.Texture;
    }

    public GpuTexture? Get(TextureEntry entry, bool thumbnail) => Get(entry, thumbnail, out _);

    private void StartLoad(TextureEntry entry, bool thumbnail, Slot slot)
    {
        if (!entry.Format.IsSupported)
        {
            slot.Error = $"{entry.Format.Name} preview is not supported";
            return;
        }

        PendingCount++;
        Task.Run(async () =>
        {
            await _decodeLimit.WaitAsync();
            try
            {
                var decoded = TextureDecoder.Decode(entry, thumbnail ? ThumbnailSize : int.MaxValue);
                MainThread.Post(() =>
                {
                    PendingCount--;
                    if (_disposed)
                        return;
                    try
                    {
                        slot.Texture = GpuTexture.Upload(decoded);
                    }
                    catch (Exception ex)
                    {
                        slot.Error = ex.Message;
                    }
                });
            }
            catch (Exception ex)
            {
                MainThread.Post(() =>
                {
                    PendingCount--;
                    slot.Error = ex.Message;
                });
            }
            finally
            {
                _decodeLimit.Release();
            }
        });
    }

    /// <summary>Releases every texture (e.g. when a different romfs is loaded).</summary>
    public void Clear()
    {
        foreach (var slot in _slots.Values)
            slot.Texture?.Dispose();
        _slots.Clear();
    }

    public void Dispose()
    {
        _disposed = true;
        Clear();
    }
}
