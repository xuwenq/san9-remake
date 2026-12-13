using System.Text;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

/// <summary>
/// Writes the chronicle screen out as the plain text archive the original game's 输出年表 produced. Rendering and file
/// naming stay pure so they can be tested without a client; only <see cref="Save"/> touches the disk.
/// </summary>
public static class ChronicleExport
{
    public const string Extension = ".txt";

    /// <summary>One line per entry. The date is completed on every line so the archive needs no surrounding context.</summary>
    public static string Render(ChroniclePresentation page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var text = new StringBuilder();
        foreach (ChronicleLine line in page.Lines)
            text.Append(Date(line.Clock)).Append(" ■ ").Append(Plain(line.BbCode)).Append('\n');
        return text.ToString();
    }

    public static string Date(GameClock clock) => $"{clock.Year}年 {clock.Month}月{Xun(clock.Xun)}";

    public static string Xun(XunIndex xun) => xun switch
    {
        XunIndex.Early => "上旬", XunIndex.Middle => "中旬", _ => "下旬"
    };

    /// <summary>The journal renders through bbcode; the archive has to stay readable in any text editor.</summary>
    public static string Plain(string bbcode)
    {
        ArgumentNullException.ThrowIfNull(bbcode);
        var text = new StringBuilder(bbcode.Length);
        for (int index = 0; index < bbcode.Length; index++)
        {
            if (bbcode[index] != '[')
            {
                text.Append(bbcode[index]);
                continue;
            }
            int close = bbcode.IndexOf(']', index + 1);
            if (close < 0)
            {
                text.Append(bbcode[index]);
                continue;
            }
            ReadOnlySpan<char> inner = bbcode.AsSpan(index + 1, close - index - 1);
            // MessageMarkup escapes a literal bracket as [lb]; put the bracket back instead of dropping it.
            if (inner.Equals("lb", StringComparison.OrdinalIgnoreCase))
            {
                text.Append('[');
                index = close;
            }
            else if (IsTag(inner)) index = close;
            else text.Append(bbcode[index]);
        }
        return text.ToString();
    }

    // A bracket pair only counts as styling when it looks like a bbcode tag; a literal [ in the text survives.
    private static bool IsTag(ReadOnlySpan<char> inner)
    {
        if (inner.IsEmpty) return false;
        if (!char.IsLetter(inner[0]) && inner[0] != '/') return false;
        foreach (char c in inner)
            if (!char.IsLetterOrDigit(c) && c is not ('/' or '=' or '#' or '-' or '_' or '.' or ','))
                return false;
        return true;
    }

    public static string FileName(string rulerName) =>
        string.IsNullOrWhiteSpace(rulerName) ? "年表" : Sanitize(rulerName) + "军年表";

    /// <summary>
    /// Writes the archive into <paramref name="directory"/>. The first export of a force owns its plain name; later
    /// exports of the same force open a timestamped file instead of overwriting the previous archive.
    /// </summary>
    public static string Save(ChroniclePresentation page, string directory, DateTimeOffset stamp)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory.CreateDirectory(directory);
        string name = FileName(page.RulerName);
        string path = Path.Combine(directory, name + Extension);
        if (File.Exists(path)) path = Path.Combine(directory, $"{name}-{stamp:yyyyMMdd-HHmmss}{Extension}");
        for (int suffix = 2; File.Exists(path); suffix++)
            path = Path.Combine(directory, $"{name}-{stamp:yyyyMMdd-HHmmss}-{suffix}{Extension}");
        File.WriteAllText(path, Render(page), new UTF8Encoding(false));
        return path;
    }

    private static string Sanitize(string value)
    {
        var name = new StringBuilder(value);
        foreach (char invalid in Path.GetInvalidFileNameChars()) name.Replace(invalid, '_');
        return name.ToString().Trim() is { Length: > 0 } trimmed ? trimmed : "年表";
    }
}
