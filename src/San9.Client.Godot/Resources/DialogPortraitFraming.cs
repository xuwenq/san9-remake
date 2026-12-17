using Godot;
using San9.Content.Images;

namespace San9.Client.Godot;

/// <summary>Optional crop origins and placement for transparent dialogue portraits, keyed by framing key.</summary>
internal sealed class DialogPortraitFraming
{
    internal const string FileName = PortraitFramingFiles.FileName;
    private const float OriginalHeightFraction = 700f / 968f;
    private readonly Dictionary<string, DialoguePortraitFraming> _crops;

    internal readonly record struct Placement(Rect2 Crop, float ShiftX, float DisplayScale, float FadeLeft, float FadeRight)
    {
        internal Rect2 InSlot(Rect2 slot, float maximumRight)
        {
            var size = slot.Size * DisplayScale;
            float x = slot.Position.X + slot.Size.X * ShiftX - (size.X - slot.Size.X) / 2;
            return new(Mathf.Min(x, maximumRight - size.X), slot.End.Y - size.Y, size.X, size.Y);
        }
    }

    internal static DialogPortraitFraming Default { get; } = new(new Dictionary<string, DialoguePortraitFraming>(StringComparer.Ordinal));

    private DialogPortraitFraming(Dictionary<string, DialoguePortraitFraming> crops) => _crops = crops;

    internal static DialogPortraitFraming Load(string textureRoot)
    {
        var framings = PortraitFramingFiles.Load(textureRoot);
        return framings.Count == 0 ? Default : new(new Dictionary<string, DialoguePortraitFraming>(framings, StringComparer.Ordinal));
    }

    /// <summary>Overlays user-pack framing entries on top of the content file.</summary>
    internal DialogPortraitFraming With(IReadOnlyDictionary<string, DialoguePortraitFraming> overrides)
    {
        if (overrides.Count == 0) return this;
        var next = new Dictionary<string, DialoguePortraitFraming>(_crops, StringComparer.Ordinal);
        foreach (var (key, framing) in overrides) next[key] = framing;
        return new(next);
    }

    /// <summary>X and Y are fractions of the reference canvas. Scale is the retained fraction of the standard crop.</summary>
    internal Rect2 Region(string role, int width, int height) => For(role, width, height).Crop;

    // Cropped dialogue02 textures retain the original canvas proportions and framing coordinates.
    // Derive the reference height from width so every 800-tier crop keeps the legacy 608x968 aspect.
    private static float ReferenceHeight(int width, int height) => width * (968f / 608f);

    internal static Rect2 StandardRegion(int width, int height) =>
        new(0, 0, width, ReferenceHeight(width, height) * OriginalHeightFraction);

    internal Placement For(string role, int width, int height)
    {
        var bounds = new Vector2(width, height);
        float referenceHeight = ReferenceHeight(width, height);
        var original = StandardRegion(width, height).Size;
        string? key = PortraitDialogue.KeyOfRole(role);
        if (key is null || !_crops.TryGetValue(key, out var crop) || crop.Scale is < .5 or > 1 ||
            !double.IsFinite(crop.Scale) || !double.IsFinite(crop.X) || !double.IsFinite(crop.Y) ||
            crop.X < 0 || crop.Y < 0)
            return new(new(Vector2.Zero, original), 0, 1, 0, 0);
        var size = original * (float)crop.Scale;
        var origin = new Vector2(width * (float)crop.X, referenceHeight * (float)crop.Y);
        if (origin.X + size.X > width + .01f || origin.Y + size.Y > height + .01f)
            return new(new(Vector2.Zero, original), 0, 1, 0, 0);
        return new(new(origin.Clamp(Vector2.Zero, bounds - size), size),
            Bounded((float)crop.ShiftX, -.20f, .24f, 0), Bounded((float)crop.DisplayScale, .85f, 1.18f, 1),
            Bounded((float)crop.FadeLeft, 0, .18f, 0), Bounded((float)crop.FadeRight, 0, .18f, 0));

        static float Bounded(float value, float min, float max, float fallback) =>
            float.IsFinite(value) && value >= min && value <= max ? value : fallback;
    }

    internal static ShaderMaterial? EdgeMaterial(Placement framing, San9.Content.Images.ImageAsset asset, bool deceased = false)
    {
        if (framing.FadeLeft == 0 && framing.FadeRight == 0 && !deceased) return null;
        var material = new ShaderMaterial { Shader = EdgeShader };
        material.SetShaderParameter("left_edge", (asset.X + framing.Crop.Position.X) / asset.File.Width);
        material.SetShaderParameter("right_edge", (asset.X + framing.Crop.End.X) / asset.File.Width);
        material.SetShaderParameter("left_fade", framing.FadeLeft);
        material.SetShaderParameter("right_fade", framing.FadeRight);
        material.SetShaderParameter("deceased", deceased);
        return material;
    }

    private static Shader? _edgeShader;
    private static Shader EdgeShader => _edgeShader ??= new()
    {
        Code = """
            shader_type canvas_item;
            uniform float left_edge;
            uniform float right_edge;
            uniform float left_fade;
            uniform float right_fade;
            uniform bool deceased;
            void fragment() {
                float x = (UV.x - left_edge) / max(right_edge - left_edge, 0.0001);
                if (left_fade > 0.0) COLOR.a *= smoothstep(0.0, left_fade, x);
                if (right_fade > 0.0) COLOR.a *= smoothstep(0.0, right_fade, 1.0 - x);
                if (deceased) COLOR.rgb = vec3(dot(COLOR.rgb, vec3(0.299, 0.587, 0.114)));
            }
            """
    };
}
