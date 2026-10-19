using System.Numerics;
using System.Text;
using ImGuiNET;

namespace OdysseyParticleStudio.UI;

/// <summary>Wrappers for ImGui calls that the 1.78 ImGui.NET bindings don't expose conveniently.</summary>
public static unsafe class ImGuiExt
{
    /// <summary>ImDrawList::AddText (the generated managed wrapper is missing from this ImGui.NET build).</summary>
    public static void AddText(this ImDrawListPtr drawList, Vector2 pos, uint color, string text)
    {
        if (string.IsNullOrEmpty(text))
            return;
        int byteCount = Encoding.UTF8.GetByteCount(text);
        Span<byte> buffer = byteCount <= 2048 ? stackalloc byte[byteCount] : new byte[byteCount];
        Encoding.UTF8.GetBytes(text, buffer);
        fixed (byte* b = buffer)
            ImGuiNative.ImDrawList_AddTextVec2(drawList.NativePtr, pos, color, b, b + byteCount);
    }

    /// <summary>InputTextWithHint over the native call (no managed wrapper in this ImGui.NET build).</summary>
    public static bool InputTextWithHint(string label, string hint, ref string input, uint maxLength, ImGuiInputTextFlags flags = ImGuiInputTextFlags.None)
    {
        byte[] labelBytes = Utf8(label), hintBytes = Utf8(hint);
        var buffer = new byte[Math.Max(maxLength, (uint)Encoding.UTF8.GetByteCount(input) + 1)];
        Encoding.UTF8.GetBytes(input, 0, input.Length, buffer, 0);
        bool changed;
        fixed (byte* l = labelBytes, h = hintBytes, b = buffer)
            changed = ImGuiNative.igInputTextWithHint(l, h, b, (uint)buffer.Length, flags, IntPtr.Zero, null) != 0;
        int end = Array.IndexOf(buffer, (byte)0);
        string result = Encoding.UTF8.GetString(buffer, 0, end < 0 ? buffer.Length : end);
        if (result != input)
            input = result;
        return changed;
    }

    private static byte[] Utf8(string s)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(s) + 1];
        Encoding.UTF8.GetBytes(s, 0, s.Length, bytes, 0);
        return bytes;
    }

    /// <summary>BeginTabItem with flags but without a close button (the managed overloads require p_open for flags).</summary>
    public static bool BeginTabItem(string label, ImGuiTabItemFlags flags)
    {
        int byteCount = Encoding.UTF8.GetByteCount(label);
        byte* buffer = stackalloc byte[byteCount + 1];
        fixed (char* chars = label)
            Encoding.UTF8.GetBytes(chars, label.Length, buffer, byteCount);
        buffer[byteCount] = 0;
        return ImGuiNative.igBeginTabItem(buffer, null, flags) != 0;
    }

    /// <summary>Draws a row of tabs and returns the index of the active one. Set <paramref name="force"/> to switch programmatically.</summary>
    public static int Tabs(string id, IReadOnlyList<string> labels, int current, int? force = null)
    {
        int active = current;
        if (ImGui.BeginTabBar(id, ImGuiTabBarFlags.FittingPolicyScroll))
        {
            for (int i = 0; i < labels.Count; i++)
            {
                var flags = force == i ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
                if (BeginTabItem(labels[i], flags))
                {
                    active = i;
                    ImGui.EndTabItem();
                }
            }
            ImGui.EndTabBar();
        }
        // ImGui applies SetSelected on the next frame; report the requested tab now so callers stay consistent.
        return force ?? active;
    }
}
