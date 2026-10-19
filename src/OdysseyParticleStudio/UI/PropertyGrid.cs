using EffectLibrary;
using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.Serialization;
using ImGuiNET;
using EffectLibrary.EFT2;
using OdysseyParticleStudio.Vfx;

namespace OdysseyParticleStudio.UI;

/// <summary>
/// Read-only, reflection-driven view of EffectLibrary data objects. Consecutive X/Y/Z(/W) or R/G/B(/A) fields
/// are shown on one row; 8-key animation tables get a gradient or curve preview.
/// </summary>
public static class PropertyGrid
{
    private static readonly Dictionary<Type, (FieldInfo Field, VersionCheck? Check)[]> FieldCache = new();

    // VFX version of the data being drawn; fields EffectLibrary gates out for this version are hidden.
    [ThreadStatic] private static int _version;

    /// <summary>Animation table field → field holding its key count (EmitterStatic).</summary>
    private static readonly Dictionary<string, string> KeyCountFields = new()
    {
        ["Color0"] = "NumColor0Keys",
        ["Alpha0"] = "NumAlpha0Keys",
        ["Color1"] = "NumColor1Keys",
        ["Alpha1"] = "NumAlpha1Keys",
        ["ScaleAnim"] = "NumScaleKeys",
        ["ParamAnim"] = "NumParamKeys",
    };

    public static float KeyColumn => Widgets.S(190);

    /// <param name="vfxVersion">The ptcl's VFX version, used to hide fields that don't exist in that version.</param>
    public static void Draw(object obj, string id, int vfxVersion)
    {
        _version = vfxVersion;
        ImGui.PushID(id);
        DrawFields(obj);
        ImGui.PopID();
    }

    private static FieldInfo[] FieldsOf(Type type)
    {
        if (!FieldCache.TryGetValue(type, out var fields))
        {
            fields = type.GetFields(BindingFlags.Public | BindingFlags.Instance)
                .Where(f => f.GetCustomAttribute<IgnoreDataMemberAttribute>() == null)
                .Select(f => (f, f.GetCustomAttribute<VersionCheck>()))
                .ToArray();
            FieldCache[type] = fields;
        }
        return fields.Where(f => f.Check == null || f.Check.IsValid(_version)).Select(f => f.Field).ToArray();
    }

    private static void DrawFields(object obj)
    {
        var fields = FieldsOf(obj.GetType());
        for (int i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            object? value = field.GetValue(obj);
            if (value == null)
                continue; // fields gated out for this VFX version stay null

            int run = VectorRun(fields, i, obj);
            if (run > 1)
            {
                DrawVector(fields, i, run, obj);
                i += run - 1;
                continue;
            }
            DrawField(obj, field, value);
        }
    }

    private static void DrawField(object owner, FieldInfo field, object value)
    {
        var type = field.FieldType;
        string name = field.Name;

        if (value is AnimationKeyTable table)
        {
            int count = KeyCountFields.TryGetValue(name, out var countField) && owner.GetType().GetField(countField)?.GetValue(owner) is uint n
                ? (int)n
                : table.Keys.Length;
            DrawKeyTable(name, table, count);
            return;
        }

        if (IsLeaf(type))
        {
            Widgets.Key(Pretty(name), KeyColumn);
            DrawLeafValue(owner.GetType(), name, value);
            return;
        }

        if (value is Array array)
        {
            DrawArray(name, array);
            return;
        }

        // Nested object
        if (ImGui.TreeNodeEx(Pretty(name) + "##" + name, Widgets.TreeFlags()))
        {
            DrawFields(value);
            ImGui.TreePop();
        }
    }

    private static bool IsLeaf(Type t) => t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal);

    private static void DrawLeafValue(Type ownerType, string field, object value)
    {
        string text = FormatValue(value);
        var label = FieldLabels.Describe(ownerType, field, value);
        if (value is ColorType ct)
            label = new FieldLabel(FieldLabels.DescribeColorType(ct), NameConfidence.Known);

        if (label != null && value is not ColorType)
        {
            ImGui.TextUnformatted(text);
            ImGui.SameLine();
            Widgets.TextColored(label.Confidence == NameConfidence.Guess ? Theme.TextDim : Theme.Teal, label.Display);
            if (ImGui.IsItemHovered() && label.Confidence == NameConfidence.Guess)
                Widgets.Tooltip("Name from EffectLibrary's (older eft) enum; not yet verified for SMO's VFX version 22.");
        }
        else if (label != null)
            Widgets.TextColored(Theme.Teal, label.Display);
        else if (field.Contains("Flag", StringComparison.OrdinalIgnoreCase) && value is uint or int or ulong)
            Widgets.TextColored(Theme.Gold, $"0x{Convert.ToUInt64(value):X8}");
        else if (value is bool b)
            Widgets.TextColored(b ? Theme.Green : Theme.TextFaint, b ? "true" : "false");
        else if (field.EndsWith("ID", StringComparison.Ordinal) && value is ulong id)
            ImGui.TextUnformatted(id == ulong.MaxValue ? "none" : $"0x{id:X16}");
        else
            ImGui.TextUnformatted(text);
    }

    public static string FormatValue(object value) => value switch
    {
        float f => FormatFloat(f),
        double d => d.ToString("0.####", CultureInfo.InvariantCulture),
        string s => s.Length == 0 ? "\"\"" : s,
        Enum e => e.ToString(),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };

    public static string FormatFloat(float f) =>
        float.IsNaN(f) ? "NaN" : MathF.Abs(f) >= 1e6f || (f != 0 && MathF.Abs(f) < 1e-4f)
            ? f.ToString("0.###e0", CultureInfo.InvariantCulture)
            : f.ToString("0.####", CultureInfo.InvariantCulture);

    // ---- Vector grouping ----

    private static readonly string[][] Suffixes = [["X", "Y", "Z", "W"], ["R", "G", "B", "A"]];

    /// <summary>Length (2–4) of a run of fields sharing a prefix with X/Y/Z(/W) or R/G/B(/A) suffixes, else 1.</summary>
    private static int VectorRun(FieldInfo[] fields, int start, object obj)
    {
        foreach (var set in Suffixes)
        {
            if (!fields[start].Name.EndsWith(set[0], StringComparison.Ordinal) || !IsNumber(fields[start].FieldType))
                continue;
            string prefix = fields[start].Name[..^1];
            int run = 1;
            while (run < 4 && start + run < fields.Length
                   && fields[start + run].Name == prefix + set[run]
                   && IsNumber(fields[start + run].FieldType)
                   && fields[start + run].GetValue(obj) != null)
                run++;
            if (run >= (set[0] == "R" ? 3 : 2))
                return run;
        }
        return 1;
    }

    private static bool IsNumber(Type t) => t == typeof(float) || t == typeof(int) || t == typeof(uint);

    private static void DrawVector(FieldInfo[] fields, int start, int run, object obj)
    {
        string prefix = fields[start].Name[..^1];
        var values = Enumerable.Range(0, run).Select(i => Convert.ToSingle(fields[start + i].GetValue(obj))).ToArray();
        bool isColor = fields[start].Name.EndsWith('R');
        Widgets.Key(Pretty(prefix.Length == 0 ? (isColor ? "Color" : "Vector") : prefix), KeyColumn);
        if (isColor)
        {
            Widgets.ColorSwatch("##c" + prefix, new Vector4(values[0], values[1], values[2], run > 3 ? values[3] : 1));
            ImGui.SameLine();
        }
        ImGui.TextUnformatted(string.Join("   ", values.Select(FormatFloat)));
    }

    // ---- Arrays & animation tables ----

    private static void DrawArray(string name, Array array)
    {
        var elementType = array.GetType().GetElementType()!;
        if (IsLeaf(elementType))
        {
            var items = array.Cast<object>().ToList();
            bool allZero = items.All(v => Convert.ToDouble(v, CultureInfo.InvariantCulture) == 0);
            Widgets.Key(Pretty(name), KeyColumn);
            if (allZero)
            {
                Widgets.TextColored(Theme.TextFaint, $"[{items.Count}] all zero");
                return;
            }
            string preview = string.Join(", ", items.Take(12).Select(FormatValue)) + (items.Count > 12 ? ", …" : "");
            ImGui.PushTextWrapPos(0);
            ImGui.TextUnformatted($"[{items.Count}] {preview}");
            ImGui.PopTextWrapPos();
            return;
        }

        if (ImGui.TreeNodeEx($"{Pretty(name)} [{array.Length}]##{name}", Widgets.TreeFlags()))
        {
            for (int i = 0; i < array.Length; i++)
            {
                var item = array.GetValue(i);
                if (item == null) continue;
                if (ImGui.TreeNodeEx($"[{i}]##{name}{i}", Widgets.TreeFlags()))
                {
                    DrawFields(item);
                    ImGui.TreePop();
                }
            }
            ImGui.TreePop();
        }
    }

    public static void DrawKeyTable(string name, AnimationKeyTable table, int count)
    {
        count = Math.Clamp(count, 0, table.Keys.Length);
        bool isColor = name.StartsWith("Color", StringComparison.Ordinal);
        string header = $"{Pretty(name)}  ·  {count} key{(count == 1 ? "" : "s")}";
        if (!ImGui.TreeNodeEx(header + "##" + name, Widgets.TreeFlags()))
        {
            // Inline preview while collapsed.
            if (count > 0)
            {
                ImGui.SameLine(KeyColumn);
                if (isColor) DrawGradient(table, count, Widgets.S(140), ImGui.GetTextLineHeight() * 0.8f);
                else DrawCurve(table, count, Widgets.S(140), ImGui.GetTextLineHeight());
            }
            return;
        }

        if (count > 0)
        {
            if (isColor) DrawGradient(table, count, ImGui.GetContentRegionAvail().X, Widgets.S(18));
            else DrawCurve(table, count, ImGui.GetContentRegionAvail().X, Widgets.S(56));
        }
        for (int i = 0; i < count; i++)
        {
            var k = table.Keys[i];
            Widgets.TextDim($"t {k.Time:0.000}");
            ImGui.SameLine(Widgets.S(90));
            if (isColor)
            {
                Widgets.ColorSwatch($"##k{name}{i}", new Vector4(k.X, k.Y, k.Z, 1), 12);
                ImGui.SameLine();
                ImGui.TextUnformatted($"{FormatFloat(k.X)}  {FormatFloat(k.Y)}  {FormatFloat(k.Z)}");
            }
            else
                ImGui.TextUnformatted(name.StartsWith("Alpha", StringComparison.Ordinal) ? FormatFloat(k.X) : $"{FormatFloat(k.X)}  {FormatFloat(k.Y)}  {FormatFloat(k.Z)}");
        }
        ImGui.TreePop();
    }

    /// <summary>Piecewise-linear sample of an animation table at normalized time t (holds the end values).</summary>
    public static Vector3 Sample(AnimationKeyTable table, int count, float t)
    {
        if (count <= 0) return Vector3.Zero;
        var keys = table.Keys;
        if (count == 1 || t <= keys[0].Time) return new Vector3(keys[0].X, keys[0].Y, keys[0].Z);
        for (int i = 1; i < count; i++)
        {
            if (t <= keys[i].Time)
            {
                var a = keys[i - 1];
                var b = keys[i];
                float span = MathF.Max(b.Time - a.Time, 1e-6f);
                float u = (t - a.Time) / span;
                return Vector3.Lerp(new Vector3(a.X, a.Y, a.Z), new Vector3(b.X, b.Y, b.Z), u);
            }
        }
        var last = keys[count - 1];
        return new Vector3(last.X, last.Y, last.Z);
    }

    public static void DrawGradient(AnimationKeyTable table, int count, float width, float height)
    {
        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        const int steps = 32;
        float w = width / steps;
        for (int i = 0; i < steps; i++)
        {
            var c0 = Sample(table, count, i / (float)steps);
            var c1 = Sample(table, count, (i + 1) / (float)steps);
            uint a = Theme.U32(new Vector4(Vector3.Clamp(c0, Vector3.Zero, Vector3.One), 1));
            uint b = Theme.U32(new Vector4(Vector3.Clamp(c1, Vector3.Zero, Vector3.One), 1));
            dl.AddRectFilledMultiColor(p + new Vector2(i * w, 0), p + new Vector2((i + 1) * w + 0.5f, height), a, b, b, a);
        }
        for (int i = 0; i < count; i++)
        {
            float x = p.X + Math.Clamp(table.Keys[i].Time, 0, 1) * width;
            dl.AddLine(new Vector2(x, p.Y + height - Widgets.S(4)), new Vector2(x, p.Y + height), Theme.U32(Theme.Text), 1);
        }
        dl.AddRect(p, p + new Vector2(width, height), Theme.U32(Theme.Border), Widgets.S(2));
        ImGui.Dummy(new Vector2(width, height));
    }

    public static void DrawCurve(AnimationKeyTable table, int count, float width, float height)
    {
        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        const int steps = 48;
        var samples = Enumerable.Range(0, steps + 1).Select(i => Sample(table, count, i / (float)steps).X).ToArray();
        float min = MathF.Min(0, samples.Min()), max = MathF.Max(samples.Max(), min + 1e-3f);
        dl.AddRectFilled(p, p + new Vector2(width, height), Theme.U32(Theme.Frame), Widgets.S(3));
        Vector2 Point(int i) => p + new Vector2(i / (float)steps * width, height - (samples[i] - min) / (max - min) * (height - 4) - 2);
        for (int i = 0; i < steps; i++)
            dl.AddLine(Point(i), Point(i + 1), Theme.U32(Theme.Gold), Widgets.S(1.5f));
        dl.AddText(p + new Vector2(Widgets.S(4), 0), Theme.U32(Theme.TextFaint), FormatFloat(max));
        ImGui.Dummy(new Vector2(width, height));
    }

    /// <summary>"RotateInitRandX" → "Rotate Init Rand X".</summary>
    public static string Pretty(string name)
    {
        // EffectLibrary names unknown fields by offset, e.g. "val_0xB8"; keep the hex intact.
        int hex = name.IndexOf("_0x", StringComparison.Ordinal);
        if (hex >= 0)
            return Pretty(name[..hex]) + " " + name[(hex + 1)..];

        var sb = new System.Text.StringBuilder(name.Length + 8);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c == '_') { sb.Append(' '); continue; }
            bool boundary = i > 0 && char.IsUpper(c) && (char.IsLower(name[i - 1]) || char.IsDigit(name[i - 1])
                            || (i + 1 < name.Length && char.IsLower(name[i + 1]) && char.IsUpper(name[i - 1])));
            if (boundary || (i > 0 && char.IsDigit(c) && !char.IsDigit(name[i - 1]) && name[i - 1] != 'v'))
                sb.Append(' ');
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }
}
