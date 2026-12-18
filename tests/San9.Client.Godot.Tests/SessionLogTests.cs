namespace San9.Client.Godot.Tests;

public sealed class SessionLogTests
{
    [Fact]
    public void ExportIncludesPreviousSegmentAndLatestState()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var log = new SessionLog(root, 128);
            log.Write("待取名 " + new string('x', 150));
            string text = File.ReadAllText(log.Export("screen=Playing"));
            Assert.Contains("待取名", text);
            Assert.Contains("screen=Playing", text);
            Assert.DoesNotContain("待取名", File.ReadAllText(log.FilePath));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void UnavailableDirectoryDoesNotBreakPlayButExportReportsFailure()
    {
        string file = Path.GetTempFileName();
        try
        {
            var log = new SessionLog(file);
            log.Write("begin");
            Assert.Throws<IOException>(() => log.Export("state"));
        }
        finally { File.Delete(file); }
    }
}
