using San9.Content.Images;

namespace San9.Application.Authoring;

/// <summary>Normalized detector observations; no dependency on a particular inference library.</summary>
public sealed record PortraitFaceCandidate(double Score, double Left, double Top, double Width, double Height,
    double EyeX, double EyeY, double NoseX, double NoseY, double MouthX, double MouthY);
public sealed record PortraitFramingSuggestion(PortraitAnchor FaceAnchor, bool IsLimited, double FaceScale = 1);

public static class AutomaticPortraitFraming
{
    public const double MinimumScore = .8;
    public const double MinimumFaceScale = .35, MaximumFaceScale = 1.6;

    public static bool IsUsable(PortraitFaceCandidate face) =>
        new[] { face.Score, face.Left, face.Top, face.Width, face.Height, face.EyeX, face.EyeY, face.NoseX, face.NoseY, face.MouthX, face.MouthY }.All(double.IsFinite) &&
        face.Score >= MinimumScore && face.Score <= 1 && face.Width > 0 && face.Height > 0 &&
        face.Left < 1 && face.Top < 1 && face.Left + face.Width > 0 && face.Top + face.Height > 0 &&
        face.EyeX is >= 0 and <= 1 && face.EyeY is >= 0 and <= 1 &&
        face.NoseX is >= 0 and <= 1 && face.NoseY is >= 0 and <= 1 &&
        face.MouthX is >= 0 and <= 1 && face.MouthY is >= 0 and <= 1;

    /// <summary>
    /// Suggests a face crop anchor in a width-240 analysis space. <paramref name="heightUnits"/> is the
    /// image height in the same units (<c>240 × imageHeight / imageWidth</c>; 240 for square images).
    /// <paramref name="estimateScale"/> derives a face crop zoom from the detected head size.
    /// </summary>
    public static PortraitFramingSuggestion Suggest(PortraitFaceCandidate face, double heightUnits = 240, bool estimateScale = false)
    {
        if (!IsUsable(face)) throw new ArgumentException("Unusable face observation.", nameof(face));
        double H = double.IsFinite(heightUnits) && heightUnits > 0 ? heightUnits : 240;
        double scale = estimateScale
            ? Math.Round(Math.Clamp(face.Height * H / 72d, MinimumFaceScale, MaximumFaceScale), 4)
            : 1;
        double faceHeight = 120 * scale, bustHeight = 180, offsetY = 30;
        // Composition is evaluated in the experiment's 240-unit analysis space, not source-image pixels.
        // Horizontal coefficients and baseline eye offset recovered with preview.4 on 418 even IDs.
        // Calibration method and the archived round5 vertical conclusion: specs/behavior/BEH-RENDER-0004-shared-portrait-views.md.
        double ex = face.EyeX * 240, ey = face.EyeY * H;
        double noseX = (face.NoseX - face.EyeX) * 240, noseY = (face.NoseY - face.EyeY) * H;
        double mouthX = (face.MouthX - face.EyeX) * 240, mouthY = (face.MouthY - face.EyeY) * H;
        double left = face.Left * 240, top = face.Top * H;
        double right = (face.Left + face.Width) * 240, bottom = (face.Top + face.Height) * H;

        double ax = Math.Round(Math.Clamp(ex - .32687782474704924 - 2.2626836645913575 * noseX
            + 1.1150760182899369 * mouthX - 80, 0, 80));
        double minX = Math.Max(0, Math.Max(32, right + 6 - 96 * scale));
        double maxX = Math.Min(Math.Min(112, 240 - 96 * scale), left - 6);
        bool limitedX = minX > maxX;
        double faceX = limitedX ? ax + 32 : Math.Round(Math.Clamp(ax + 32, minX, maxX));
        faceX = Math.Clamp(faceX, 0, Math.Max(0, 240 - 96 * scale));

        double bustMax = Math.Max(0, H - bustHeight);
        double compressedOffset = 90.50020106678383 + .9210757121211361 * noseY - 1.7537340016555039 * mouthY;
        double calibratedY = Math.Round(Math.Clamp(ey - 51.5 - 30, 0, bustMax));
        double previousY = Math.Min(calibratedY,
            Math.Max(Math.Round(Math.Clamp(ey - compressedOffset - 30, 0, bustMax)), Math.Max(0, bottom + 4 - faceHeight - offsetY)));
        double weight = Math.Clamp((mouthY - 30) / 4, 0, 1);
        weight = weight * weight * (3 - 2 * weight);
        double targetOffset = (1 - weight) * compressedOffset + weight * 42;
        double minY = Math.Max(0, bottom + 4 - faceHeight - offsetY), maxY = Math.Min(bustMax, top - 6 - offsetY);
        bool limitedY = minY > maxY;
        double ay = limitedY ? previousY : Math.Round(Math.Clamp(ey - targetOffset - offsetY, minY, maxY));
        double faceY = Math.Clamp(ay + offsetY, 0, Math.Max(0, H - faceHeight));
        return new(new(faceX / 240, faceY / H), limitedX || limitedY, scale);
    }
}
