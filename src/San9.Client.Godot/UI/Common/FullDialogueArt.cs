using Godot;
using San9.Application.Presentation;
using San9.Content.Text;

namespace San9.Client.Godot;

/// <summary>Lays out the full-width mist band, speaker portrait and paged body text on the 1024×768 logical canvas.</summary>
internal static class FullDialogueArt
{
    private const string Root = "res://assets/full-dialogue/";
    private const float InkScale = 0.75f;
    // Keep the dialogue in the lower middle of the game's taller logical canvas.
    private static readonly Vector2 CoreOrigin = new(-31.5f, 480);
    private static readonly GameTextStyle Copy = new(24, new Color("fff0d9"), GameTextEffect.Outline, new Color("201713"));
    private static readonly GameTextStyle Name = Copy with { FontSize = 30, Foreground = new Color("f6dbad") };
    private static readonly GameTextStyle Faction = Copy with { FontSize = 19, Foreground = new Color("dfbb88") };

    // The mist source is 2504×1837 with a fully transparent top; only the bottom band carries mist.
    // Map that band onto the original ink-core rect so the in-game mist size/position stays unchanged.
    private const string Background = Root + "dialogue-background-mist20-v2.png";
    private const float BackgroundSourceWidth = 2504f;
    private const float MistSourceLeft = 13f;
    private const float MistSourceTop = 1182f;
    private const float MistSourceWidth = 2479f;
    private const float MistSourceHeight = 652f;
    private static readonly Vector2 BackgroundScale =
        new(1450f * InkScale / MistSourceWidth, 310f * InkScale / MistSourceHeight);
    // Push the whole assembly (mist, portrait, text) down so it nearly touches the bottom status bar
    // without covering it; the mist's own bottom rows are almost fully transparent.
    private const float ShiftY = 46f;
    private static readonly Vector2 BackgroundOrigin = new(
        CoreOrigin.X - MistSourceLeft * BackgroundScale.X,
        CoreOrigin.Y - MistSourceTop * BackgroundScale.Y + ShiftY);

    // The mist fades in from y≈480 but only becomes visible around y≈506; anchor the portrait's bottom
    // inside the opaque band (536+ShiftY) so the figure reads as standing in the mist, not on its edge.
    private const float PortraitHeight = 488.7f; // 90% of the original 543; the portrait shrinks, its bottom stays put.
    private const float PortraitBottom = 536f + ShiftY;
    // The name column sits at the mist's left third (glyph ink at x≈165); its first line tops out level with the body text.
    private const float CaptionLeft = 242.5f;
    private const float CaptionTop = 594f;
    private const float FactionGap = 36f;
    // The body's left edge lines up with the mist's inner guide (glyph ink at x≈343);
    // the reading width stays 490 to keep the same wraps.
    private const float TextLeft = 421f - 48f; // 军师对话框正文整体左移两个汉字（24px 字号 × 2）
    private const float TextTop = 594f;
    private const float TextWidth = 430f;
    private static readonly Vector2 NextOrigin = new(780, 666 + ShiftY);

    internal static int? SpeakerForce(StrategySnapshot view, int speakerId) =>
        view.World.Officers.FirstOrDefault(person => person.Id == speakerId)?.OwnerId
        ?? view.World.Simulation.Trainees.FirstOrDefault(person => person.OfficerId == speakerId)?.ForceId
        ?? view.World.Simulation.VirtualChildren.FirstOrDefault(child => child.Id == speakerId)?.ForceId;

    internal static string? ForceName(StrategySnapshot view, TextCatalog texts, int? owner) =>
        view.Forces.FirstOrDefault(force => force.Id == owner) is { } force ? texts.Resolve(force.NameKey) : null;

    internal static string FormatForce(TextCatalog texts, string? name) => string.IsNullOrWhiteSpace(name) ? ""
        : name.EndsWith('军') || name.EndsWith('軍') ? name : CommandText.Resolve(texts, "battle.force-name", name);

    internal static (Label Name, Label Faction) AddLayers(Control body, GameTextPresenter text)
    {
        body.AddChild(new TextureRect
        {
            Texture = GD.Load<Texture2D>(Background), Position = BackgroundOrigin,
            Scale = BackgroundScale, Material = InkMaterial,
            MouseFilter = Control.MouseFilterEnum.Ignore
        });
        // No smoke-wisps overlay: the mist carries its own texture and the overlay would only add a pale haze behind the text.
        // 姓名栏略加宽（114→132）：30px 字号原先约显示 3.7 个汉字，四字姓名会被裁掉；同时仍不压到正文（x=373）。
        return (Caption(0, new(132, 36), Name, true), Caption(FactionGap, new(132, 26), Faction, false));

        Label Caption(float offsetY, Vector2 size, GameTextStyle style, bool bold)
        {
            var caption = new Label { Position = new(CaptionLeft, CaptionTop + offsetY), Size = size,
                ClipText = true,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore };
            body.AddChild(caption);
            text.Apply(caption, style);
            if (bold && caption.LabelSettings is { } settings)
            {
                // Label has no bold flag; a FontVariation emboldens the same theme font.
                var boldSettings = (LabelSettings)settings.Duplicate();
                boldSettings.Font = new FontVariation { BaseFont = settings.Font, VariationEmbolden = 0.5f };
                caption.LabelSettings = boldSettings;
            }
            return caption;
        }
    }

    private static ShaderMaterial? _inkMaterial;
    private static ShaderMaterial InkMaterial => _inkMaterial ??= new()
    {
        Shader = new Shader { Code = """
            shader_type canvas_item;
            void fragment() {
                // Keep fully clear pixels clear and concentrate the stronger ink on the flanks.
                float flanks = smoothstep(0.15, 0.38, abs(UV.x - 0.5));
                float strength = mix(0.28, 0.62, flanks);
                COLOR.a += strength * COLOR.a * (1.0 - COLOR.a);
            }
            """ }
    };

    internal static TextureRect AddPortrait(Control body)
    {
        var portrait = new TextureRect { MouseFilter = Control.MouseFilterEnum.Ignore,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale };
        body.AddChild(portrait);
        return portrait;
    }

    internal static ShaderMaterial? SetPortrait(TextureRect portrait, TextureScope textures, string? role, bool deceased = false)
    {
        portrait.Texture = null;
        portrait.Material = null;
        if (role is null || !textures.Assets.TryGetValue(role, out var asset)) return null;

        var native = new Vector2(asset.Width, asset.Height);
        var size = native * Mathf.Min(351f / native.X, PortraitHeight / native.Y);
        // The widest shoulders sit behind the mist. Soften the edges of the source crop, especially the bottom.
        portrait.Position = new((1024 - size.X) / 2, PortraitBottom - size.Y);
        portrait.Size = size;
        textures.Request([role]);
        portrait.Texture = textures.Get(role, portrait);
        var material = new ShaderMaterial { Shader = _portraitShader ??= new Shader { Code = """
            shader_type canvas_item;
            uniform vec4 bounds;
            uniform bool deceased;
            void fragment() {
                vec2 point = (UV - bounds.xy) / bounds.zw;
                COLOR.a *= smoothstep(0.0, 0.055, min(point.x, 1.0 - point.x));
                // dialogue02 立绘是整幅 502×800 的取景，只许缩放、不许裁剪：底边只做极窄的柔化，
                // 保留腰带以下的裙摆与佩剑，让立绘整幅落在雾带上（雾在立绘后面画）。
                COLOR.a *= 1.0 - smoothstep(0.94, 1.0, point.y);
                if (deceased) COLOR.rgb = vec3(dot(COLOR.rgb, vec3(0.299, 0.587, 0.114)));
            }
            """ } };
        material.SetShaderParameter("bounds", new Vector4(asset.X / (float)asset.File.Width,
            asset.Y / (float)asset.File.Height, asset.Width / (float)asset.File.Width, asset.Height / (float)asset.File.Height));
        material.SetShaderParameter("deceased", deceased);
        portrait.Material = material;
        return material;
    }

    private static Shader? _portraitShader;

    internal static void AddNext(Control body, GameTextPresenter text)
    {
        var indicator = new Label { Text = "⌄", Position = NextOrigin, MouseFilter = Control.MouseFilterEnum.Ignore };
        body.AddChild(indicator);
        text.Apply(indicator, Copy);
    }

    internal static void PresentText(GamePagedText text, string markup)
    {
        text.Position = new Vector2(TextLeft, TextTop);
        // Same font size, a little more air between lines.
        text.LineSeparationExtra = 4;
        text.Present(markup, Copy);
        text.Paginate(TextWidth, maximumLines: 3);
    }
}
