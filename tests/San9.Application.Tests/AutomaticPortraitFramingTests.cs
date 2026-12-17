using San9.Application.Authoring;
using San9.Content.Images;

namespace San9.Application.Tests;

public sealed class AutomaticPortraitFramingTests
{
    [Fact]
    public void ExperimentalFramingProducesNormalizedCompositionAndFaceMargins()
    {
        var face = new PortraitFaceCandidate(.93, 72d / 240, 60d / 240, 72d / 240, 90d / 240,
            108d / 240, 90d / 240, 110d / 240, 110d / 240, 109d / 240, 122d / 240);
        var result = AutomaticPortraitFraming.Suggest(face);
        Assert.False(result.IsLimited);
        Assert.Equal(56d / 240, result.FaceAnchor.X, 12);
        Assert.Equal(43d / 240, result.FaceAnchor.Y, 12);
        result.FaceAnchor.Validate(PortraitView.Face);
        PortraitGeometry.BustFromFace(result.FaceAnchor).Validate(PortraitView.Bust);
        Assert.True(result.FaceAnchor.X <= face.Left - 6d / 240);
        Assert.True(result.FaceAnchor.Y + .5 >= face.Top + face.Height + 4d / 240);
    }

    [Fact]
    public void ReportedRightDownDriftUsesPoseAndCompressedVerticalSpacing()
    {
        var face = new PortraitFaceCandidate(.93, 98d / 240, 69d / 240, 59d / 240, 76d / 240,
            134d / 240, 96d / 240, 138d / 240, 112d / 240, 133.5 / 240, 123.5 / 240);
        var result = AutomaticPortraitFraming.Suggest(face);
        Assert.False(result.IsLimited);
        Assert.Equal(new PortraitAnchor(76d / 240, 39d / 240), result.FaceAnchor);
    }

    [Fact]
    public void FaceLargerThanFixedCropProducesAnExplicitLimitedSuggestion()
    {
        var result = AutomaticPortraitFraming.Suggest(new(.9, .1, .05, .8, .8, .5, .4, .5, .5, .5, .6));
        Assert.True(result.IsLimited);
        result.FaceAnchor.Validate(PortraitView.Face);
        PortraitGeometry.BustFromFace(result.FaceAnchor).Validate(PortraitView.Bust);
    }

    [Fact]
    public void LowScoresAndInvalidObservationsCannotProduceSuggestions()
    {
        var valid = new PortraitFaceCandidate(.9, .2, .2, .3, .4, .35, .3, .36, .4, .35, .45);
        foreach (var face in new[] { valid with { Score = .79 }, valid with { EyeX = double.NaN },
            valid with { NoseY = double.NaN }, valid with { MouthX = 2 }, valid with { Width = 0 }, valid with { EyeY = 2 }, valid with { Score = double.PositiveInfinity } })
        {
            Assert.False(AutomaticPortraitFraming.IsUsable(face));
            Assert.Throws<ArgumentException>(() => AutomaticPortraitFraming.Suggest(face));
        }
    }

    [Fact]
    public void TallImageHeightUnitsKeepTheWidthBasedComposition()
    {
        // The same head observed on a 502x800 image: normalized Y values are divided by heightUnits.
        double heightUnits = 240d * 800 / 502;
        var face = new PortraitFaceCandidate(.93, 72d / 240, 60d / heightUnits, 72d / 240, 90d / heightUnits,
            108d / 240, 90d / heightUnits, 110d / 240, 110d / heightUnits, 109d / 240, 122d / heightUnits);
        var square = AutomaticPortraitFraming.Suggest(face with
        {
            Top = 60d / 240, Height = 90d / 240, EyeY = 90d / 240, NoseY = 110d / 240, MouthY = 122d / 240
        });
        var tall = AutomaticPortraitFraming.Suggest(face, heightUnits);
        Assert.Equal(square.FaceAnchor.X, tall.FaceAnchor.X, 12);
        Assert.Equal(square.FaceAnchor.Y * 240 / heightUnits, tall.FaceAnchor.Y, 12);
        tall.FaceAnchor.Validate(PortraitView.Face, 502, 800);
        PortraitGeometry.BustFromFace(tall.FaceAnchor, 502, 800).SnapToPixels(PortraitView.Bust, 502, 800).Validate(PortraitView.Bust, 502, 800);
    }

    [Fact]
    public void EstimateScaleAdaptsFaceCropToDetectedHeadSize()
    {
        var face = new PortraitFaceCandidate(.93, 72d / 240, 60d / 240, 72d / 240, 90d / 240,
            108d / 240, 90d / 240, 110d / 240, 110d / 240, 109d / 240, 122d / 240);
        var result = AutomaticPortraitFraming.Suggest(face, estimateScale: true);
        Assert.Equal(1.25, result.FaceScale, 6);
        result.FaceAnchor.Validate(PortraitView.Face, 240, 240, result.FaceScale);
        var small = AutomaticPortraitFraming.Suggest(face with { Height = .1 }, estimateScale: true);
        Assert.Equal(AutomaticPortraitFraming.MinimumFaceScale, small.FaceScale, 6);
        var huge = AutomaticPortraitFraming.Suggest(face with { Height = .9 }, estimateScale: true);
        Assert.Equal(AutomaticPortraitFraming.MaximumFaceScale, huge.FaceScale, 6);
    }
}
