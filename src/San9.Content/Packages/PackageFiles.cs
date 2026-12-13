using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace San9.Content.Packages;

public static class PackageFiles
{
    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    [return: System.Diagnostics.CodeAnalysis.NotNull]
    public static T ReadContent<T>(ReadOnlySpan<byte> bytes, JsonSerializerOptions options)
    {
        if (bytes.StartsWith(System.Text.Encoding.UTF8.Preamble))
            bytes = bytes[System.Text.Encoding.UTF8.Preamble.Length..];
        if (!LegacyScenarioContent.Supports<T>())
            return JsonSerializer.Deserialize<T>(bytes, options) ?? throw new InvalidDataException("Empty content file.");
        var document = JsonSerializer.Deserialize<JsonElement>(bytes, options);
        return ReadContent<T>(document, options);
    }

    [return: System.Diagnostics.CodeAnalysis.NotNull]
    public static T ReadContent<T>(JsonElement data, JsonSerializerOptions options) =>
        LegacyScenarioContent.Read<T>(data, options) ?? throw new InvalidDataException("Empty content file.");

    public static string Resolve(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative[0] == '\\' ||
            (relative.Length >= 2 && char.IsAsciiLetter(relative[0]) && relative[1] == ':'))
            throw new InvalidDataException("Asset path must be relative.");
        string directory = Path.GetFullPath(root);
        if (!Path.EndsInDirectorySeparator(directory)) directory += Path.DirectorySeparatorChar;
        string result = Path.GetFullPath(Path.Combine(directory, relative));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!result.StartsWith(directory, comparison)) throw new InvalidDataException("Asset path escapes package.");
        return result;
    }

    public static async Task<T> ReadAsync<T>(string path, CancellationToken token = default)
    {
        await using var stream = File.OpenRead(path);
        T value;
        if (LegacyScenarioContent.Supports<T>())
        {
            var document = await JsonSerializer.DeserializeAsync<JsonElement>(stream, JsonOptions, token);
            value = ReadContent<T>(document, JsonOptions);
        }
        else
        {
            value = await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, token)
                ?? throw new InvalidDataException("Empty content file.");
        }
        ContentStructure.Validate(value);
        return value;
    }
}
