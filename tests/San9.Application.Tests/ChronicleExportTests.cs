using San9.Application.Presentation;
using San9.Tests;

namespace San9.Application.Tests;

/// <summary>The chronicle screen exports the same entries it shows, as a plain text archive.</summary>
public sealed class ChronicleExportTests
{
    [Fact]
    public void RenderWritesOneDatedLinePerEntryWithoutStyling()
    {
        var page = Page();
        string[] lines = ChronicleExport.Render(page).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(page.Lines.Length, lines.Length);
        foreach (string line in lines)
        {
            Assert.Matches(@"^\d+年 \d{1,2}月[上中下]旬 ■ .+", line);
            Assert.DoesNotContain("[", line);
        }
    }

    [Theory]
    [InlineData("[color=#ff0000]甲[/color] 乙", "甲 乙")]
    [InlineData("[preset=peach-outline]甲[/preset]", "甲")]
    [InlineData("兵力[1]", "兵力[1]")]
    [InlineData("甲[lb]乙", "甲[乙")]
    [InlineData("[lb]甲", "[甲")]
    public void StylingTagsAreDroppedWhileLiteralBracketsSurvive(string bbcode, string expected) =>
        Assert.Equal(expected, ChronicleExport.Plain(bbcode));

    [Fact]
    public void FirstExportOwnsThePlainNameAndLaterOnesOpenATimestampedFile()
    {
        var page = Page();
        string directory = Path.Combine(Path.GetTempPath(), "san9-chronicle-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            var stamp = new DateTimeOffset(2026, 12, 9, 15, 30, 45, TimeSpan.FromHours(8));
            string name = ChronicleExport.FileName(page.RulerName);

            string first = ChronicleExport.Save(page, directory, stamp);
            string second = ChronicleExport.Save(page, directory, stamp);
            string third = ChronicleExport.Save(page, directory, stamp.AddSeconds(1));

            Assert.Equal(Path.Combine(directory, name + ".txt"), first);
            Assert.Equal(Path.Combine(directory, name + "-20261209-153045.txt"), second);
            Assert.Equal(Path.Combine(directory, name + "-20261209-153046.txt"), third);
            // A repeated export never overwrites the earlier archive.
            Assert.Equal(ChronicleExport.Render(page), File.ReadAllText(first));
            Assert.Equal(File.ReadAllText(first), File.ReadAllText(third));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AForceWithoutNameStillGetsAUsableArchivedFileName()
    {
        Assert.Equal("年表", ChronicleExport.FileName(""));
        Assert.Equal("年表", ChronicleExport.FileName("   "));
        Assert.Equal("倭女王军年表", ChronicleExport.FileName("倭女王"));
        // Characters a file system rejects are replaced instead of failing the export.
        string sanitized = ChronicleExport.FileName("甲/乙:丙");
        Assert.DoesNotContain('/', sanitized);
        Assert.DoesNotContain(':', sanitized);
    }

    private static ChroniclePresentation Page()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(session.View));
        return ChroniclePresentation.Read(session, texts, ChronicleTestContent.Definition());
    }
}
