using Godot;

namespace San9.Client.Godot.Tests;

public sealed class DialogPortraitFramingTests
{
    [Fact]
    public void ContentTableUsesPortraitIdsAndKeepsValidCropAspect()
    {
        string root = Directory.CreateTempSubdirectory("san9-dialog-framing-").FullName;
        string path = Path.Combine(root, DialogPortraitFraming.FileName);
        try
        {
            var original = new Rect2(0, 0, 608, 700);
            Assert.Equal(original, DialogPortraitFraming.Load(root).Region("narration-02-person-2", 608, 968));
            File.WriteAllText(path, """
                {"2":{"x":0.15,"y":0.12,"scale":0.8},"30":{"x":0.7,"y":0,"scale":0.8},"60":{"x":0,"y":0,"scale":1,"shiftX":0.19,"displayScale":1.12,"fadeLeft":0.10,"fadeRight":0.13}}
                """);
            var table = DialogPortraitFraming.Load(root);
            var crop = table.Region("narration-02-person-2", 608, 968);
            Assert.Equal(91.2f, crop.Position.X, 3);
            Assert.Equal(116.16f, crop.Position.Y, 3);
            Assert.Equal(608f / 700f, crop.Size.X / crop.Size.Y, 4);
            Assert.Equal(560f, crop.Size.Y, 3);
            Assert.Equal(original, table.Region("narration-02-person-30", 608, 968));
            Assert.Equal(original, table.Region("narration-02-person-829", 608, 968));

            var cao = table.For("narration-02-person-60", 608, 968);
            var slot = new Rect2(200, 240, 240, 280);
            var placed = cao.InSlot(slot, 480);
            Assert.Equal(original, cao.Crop);
            Assert.Equal(480f, placed.End.X, 3);
            Assert.Equal(slot.End.Y, placed.End.Y, 3);
            Assert.Equal(1.12f, placed.Size.X / slot.Size.X, 3);
            Assert.Equal(.10f, cao.FadeLeft, 3);
            Assert.Equal(.13f, cao.FadeRight, 3);

            // 800-tier sizes keep the legacy crop aspect regardless of source width.
            foreach (var (w, h) in new[] { (502, 800), (450, 800) })
            {
                var tierCrop = DialogPortraitFraming.StandardRegion(w, h);
                Assert.Equal(608f / 700f, tierCrop.Size.X / tierCrop.Size.Y, 4);
            }
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(root);
        }
    }
}
