namespace San9.Content.Images;

public enum PortraitView { Full, Bust, Face, Duel }

/// <summary>Normalized crop origin, independent of image resolution.</summary>
public readonly record struct PortraitAnchor(double X, double Y)
{
    /// <summary>Canonical 240×240 bounds, kept for legacy package upgrade.</summary>
    public void Validate(PortraitView view) => Validate(view, 240, 240);

    public void Validate(PortraitView view, int imageWidth, int imageHeight, double scale = 1)
    {
        var (width, height) = PortraitGeometry.Size(view, imageWidth, imageHeight, scale);
        if (!double.IsFinite(X) || !double.IsFinite(Y) || X < 0 || Y < 0 ||
            X + width > 1 + 1e-12 || Y + height > 1 + 1e-12)
            throw new InvalidDataException("Invalid normalized portrait anchor.");
    }

    public PortraitAnchor Clamp(PortraitView view) => Clamp(view, 240, 240);

    public PortraitAnchor Clamp(PortraitView view, int imageWidth, int imageHeight, double scale = 1)
    {
        var (width, height) = PortraitGeometry.Size(view, imageWidth, imageHeight, scale);
        return new(Math.Clamp(X, 0, Math.Max(0, 1 - width)), Math.Clamp(Y, 0, Math.Max(0, 1 - height)));
    }

    public PortraitAnchor SnapToPixels(PortraitView view, int imageWidth, int imageHeight, double scale = 1)
    {
        Validate(view, imageWidth, imageHeight, scale);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(imageWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(imageHeight);
        var (width, height) = PortraitGeometry.Size(view, imageWidth, imageHeight, scale);
        // Snap inward at fractional limits so the fixed-size crop stays inside the mother image.
        double maxX = Math.Floor((1 - width) * imageWidth + 1e-9);
        double maxY = Math.Floor((1 - height) * imageHeight + 1e-9);
        return new(Math.Clamp(Math.Round(X * imageWidth), 0, maxX) / imageWidth,
            Math.Clamp(Math.Round(Y * imageHeight), 0, maxY) / imageHeight);
    }
}

public static class PortraitGeometry
{
    /// <summary>Canonical crop fractions of the original 240×240 mother image.</summary>
    public static (double Width, double Height) Size(PortraitView view) => view switch
    {
        PortraitView.Full => (1, 1), PortraitView.Bust => (160d / 240, 180d / 240),
        PortraitView.Face => (96d / 240, 120d / 240), PortraitView.Duel => (1, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(view))
    };

    /// <summary>
    /// Crop fractions for a concrete mother image. Width fraction is preserved from the
    /// canonical 240×240 definition; height fraction is recomputed so the crop keeps the
    /// same pixel aspect ratio on non-square (e.g. 502×800, 608×968) images. Square images
    /// return exactly the canonical values, so existing 240×240 portraits are unaffected.
    /// Duel keeps the full image width and a 4:5 crop height unless the image is shorter.
    /// </summary>
    public static (double Width, double Height) Size(PortraitView view, int imageWidth, int imageHeight)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(imageWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(imageHeight);
        if (view == PortraitView.Duel) return (1, Math.Min(1, imageWidth * 1.25 / imageHeight));
        var (canonicalWidth, canonicalHeight) = Size(view);
        if (view == PortraitView.Full || imageWidth == imageHeight) return (canonicalWidth, canonicalHeight);
        return (canonicalWidth, imageWidth * canonicalHeight / imageHeight);
    }

    public static (double Width, double Height) Size(PortraitView view, int imageWidth, int imageHeight, double scale)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(imageWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(imageHeight);
        if (!double.IsFinite(scale) || scale <= 0) throw new ArgumentOutOfRangeException(nameof(scale));
        var (width, height) = Size(view, imageWidth, imageHeight);
        return (width * scale, height * scale);
    }

    public static PortraitAnchor DefaultBust => new(1d / 6, 0);

    /// <summary>Canonical 240×240 offsets; kept for legacy package upgrade and tests.</summary>
    public static PortraitAnchor FaceFromBust(PortraitAnchor bust) => new(bust.X + 32d / 240, bust.Y + 30d / 240);

    public static PortraitAnchor BustFromFace(PortraitAnchor face) => new PortraitAnchor(face.X - 32d / 240, face.Y - 30d / 240).Clamp(PortraitView.Bust);

    /// <summary>Offsets are expressed in width units so non-square images keep the canonical composition.</summary>
    public static PortraitAnchor FaceFromBust(PortraitAnchor bust, int imageWidth, int imageHeight) =>
        new(bust.X + 32d / 240, bust.Y + 30d / 240 * imageWidth / imageHeight);

    public static PortraitAnchor BustFromFace(PortraitAnchor face, int imageWidth, int imageHeight) =>
        new PortraitAnchor(face.X - 32d / 240, face.Y - 30d / 240 * imageWidth / imageHeight)
            .Clamp(PortraitView.Bust, imageWidth, imageHeight);
}

/// <summary>One normal-color mother image and independent normalized crop origins.</summary>
public sealed record PortraitDefinition(int Id, ImageAsset Image, PortraitAnchor BustAnchor, PortraitAnchor FaceAnchor)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DisplayName { get; init; }

    /// <summary>Optional per-portrait zoom for the face crop (1 = canonical 96x120 size). Lets small-head art fill the avatar.</summary>
    public double FaceScale { get; init; } = 1;

    /// <summary>Optional zoom for the bust crop (1 = canonical 160x180 size relative to image width).</summary>
    public double BustScale { get; init; } = 1;

    /// <summary>Duel panel crop origin; (0,0) with <see cref="DuelScale"/> 1 is the full-width top 4:5 crop.</summary>
    public PortraitAnchor DuelAnchor { get; init; } = new(0, 0);

    public double DuelScale { get; init; } = 1;

    public void Validate()
    {
        Image.Validate();
        if (Id < 0 || Image.Width <= 0 || Image.Height <= 0) throw new InvalidDataException("Invalid portrait image.");
        foreach (var (view, scale) in new[] { (PortraitView.Bust, BustScale), (PortraitView.Face, FaceScale), (PortraitView.Duel, DuelScale) })
        {
            if (!double.IsFinite(scale) || scale <= 0) throw new InvalidDataException("Invalid portrait view scale.");
            Anchor(view).Validate(view, Image.Width, Image.Height, scale);
        }
    }

    public double Scale(PortraitView view) => view switch
    {
        PortraitView.Bust => BustScale, PortraitView.Face => FaceScale, PortraitView.Duel => DuelScale,
        PortraitView.Full => 1, _ => throw new ArgumentOutOfRangeException(nameof(view))
    };

    public PortraitAnchor Anchor(PortraitView view) => view switch
    {
        PortraitView.Bust => BustAnchor, PortraitView.Face => FaceAnchor, PortraitView.Duel => DuelAnchor,
        _ => throw new ArgumentOutOfRangeException(nameof(view))
    };

    public PortraitDefinition WithAnchor(PortraitView view, PortraitAnchor anchor) => view switch
    {
        PortraitView.Bust => this with { BustAnchor = anchor }, PortraitView.Face => this with { FaceAnchor = anchor },
        PortraitView.Duel => this with { DuelAnchor = anchor },
        _ => throw new ArgumentOutOfRangeException(nameof(view))
    };

    public PortraitDefinition WithView(PortraitView view, PortraitAnchor anchor, double scale) => view switch
    {
        PortraitView.Bust => this with { BustAnchor = anchor, BustScale = scale },
        PortraitView.Face => this with { FaceAnchor = anchor, FaceScale = scale },
        PortraitView.Duel => this with { DuelAnchor = anchor, DuelScale = scale },
        _ => throw new ArgumentOutOfRangeException(nameof(view))
    };

    /// <summary>Translate both crops by one integer-pixel delta, constrained by both image boundaries.</summary>
    public PortraitDefinition MoveTogether(PortraitView reference, PortraitAnchor target)
    {
        if (reference is not (PortraitView.Bust or PortraitView.Face)) throw new ArgumentOutOfRangeException(nameof(reference));
        var bust = BustAnchor.SnapToPixels(PortraitView.Bust, Image.Width, Image.Height, BustScale);
        var face = FaceAnchor.SnapToPixels(PortraitView.Face, Image.Width, Image.Height, FaceScale);
        var origin = reference == PortraitView.Bust ? bust : face;
        double bx = Math.Round(bust.X * Image.Width), by = Math.Round(bust.Y * Image.Height);
        double fx = Math.Round(face.X * Image.Width), fy = Math.Round(face.Y * Image.Height);
        var (bw, bh) = PortraitGeometry.Size(PortraitView.Bust, Image.Width, Image.Height, BustScale);
        var (fw, fh) = PortraitGeometry.Size(PortraitView.Face, Image.Width, Image.Height, FaceScale);
        double dx = Math.Clamp(Math.Round(target.X * Image.Width) - Math.Round(origin.X * Image.Width),
            -Math.Min(bx, fx), Math.Min(Math.Floor((1 - bw) * Image.Width + 1e-9) - bx,
                Math.Floor((1 - fw) * Image.Width + 1e-9) - fx));
        double dy = Math.Clamp(Math.Round(target.Y * Image.Height) - Math.Round(origin.Y * Image.Height),
            -Math.Min(by, fy), Math.Min(Math.Floor((1 - bh) * Image.Height + 1e-9) - by,
                Math.Floor((1 - fh) * Image.Height + 1e-9) - fy));
        return this with { BustAnchor = new((bx + dx) / Image.Width, (by + dy) / Image.Height),
            FaceAnchor = new((fx + dx) / Image.Width, (fy + dy) / Image.Height) };
    }

    /// <summary>
    /// Moves/resizes the face crop and keeps the (hidden fallback) bust crop in step by the same pixel delta.
    /// </summary>
    public PortraitDefinition MoveFace(PortraitAnchor target, double faceScale)
    {
        if (!double.IsFinite(faceScale) || faceScale <= 0) throw new InvalidDataException("Invalid portrait view scale.");
        int w = Image.Width, h = Image.Height;
        var face = target.Clamp(PortraitView.Face, w, h, faceScale).SnapToPixels(PortraitView.Face, w, h, faceScale);
        double dx = Math.Round(face.X * w) - Math.Round(FaceAnchor.X * w);
        double dy = Math.Round(face.Y * h) - Math.Round(FaceAnchor.Y * h);
        var bust = BustAnchor.SnapToPixels(PortraitView.Bust, w, h, BustScale);
        var (bw, bh) = PortraitGeometry.Size(PortraitView.Bust, w, h, BustScale);
        double maxBx = Math.Floor((1 - bw) * w + 1e-9), maxBy = Math.Floor((1 - bh) * h + 1e-9);
        double bx = Math.Clamp(Math.Round(bust.X * w) + dx, 0, maxBx);
        double by = Math.Clamp(Math.Round(bust.Y * h) + dy, 0, maxBy);
        return this with { FaceAnchor = face, FaceScale = faceScale, BustAnchor = new(bx / w, by / h) };
    }

    public ImageAsset GetView(PortraitView view)
    {
        if (view == PortraitView.Full) return Image;
        var anchor = Anchor(view);
        var (width, height) = PortraitGeometry.Size(view, Image.Width, Image.Height, Scale(view));
        int left = (int)Math.Round(anchor.X * Image.Width), top = (int)Math.Round(anchor.Y * Image.Height);
        int right = (int)Math.Round((anchor.X + width) * Image.Width), bottom = (int)Math.Round((anchor.Y + height) * Image.Height);
        return new($"{Image.Id}/{view.ToString().ToLowerInvariant()}", Image.File,
            Image.X + left, Image.Y + top, right - left, bottom - top);
    }
}
