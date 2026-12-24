using System.Buffers.Binary;
using System.Text;
using San9.Content.Packages;
using San9.Content.Images;
using San9.Content.Maps;

namespace San9.Content.Tests;

public sealed class MapImageTests
{
    [Fact]
    public async Task ParallelAssetLoadingPreservesIdentityAndRejectsCorruption()
    {
        string root = Path.Combine(Path.GetTempPath(), "san9-images-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var assets = Enumerable.Range(0, 12).Select(i =>
            {
                byte[] png = new PngImage(1, 1, 3, [(byte)i, 42, 255]).Encode();
                string name = $"{i}.png";
                File.WriteAllBytes(Path.Combine(root, name), png);
                return new ImageAsset(i.ToString(), name, 1, 1, 3);
            }).ToArray();
            await ImageAssetFiles.VerifyAsync(root, assets);
            var decoded = ImageAssetFiles.Load(root, assets);
            for (int i = 0; i < assets.Length; i++) Assert.Equal(new byte[] { (byte)i, 42, 255 }, decoded[i.ToString()].Pixels);
            var changed = new PngImage(1, 1, 3, [99, 42, 255]);
            File.WriteAllBytes(Path.Combine(root, "5.png"), changed.Encode());
            Assert.Equal(changed.Pixels, ImageAssetFiles.Load(root, assets)["5"].Pixels);
            await ImageAssetFiles.VerifyAsync(root, assets);
            await Assert.ThrowsAsync<InvalidDataException>(() => ImageAssetFiles.VerifyAsync(root, [assets[5] with { File = assets[5].File with { Width = 2 } }]));
            Assert.Throws<InvalidDataException>(() => ImageAssetFiles.Load(root, [assets[5] with { Width = 2 }]));
            File.WriteAllBytes(Path.Combine(root, "5.png"), [0, 1, 2]);
            await Assert.ThrowsAsync<InvalidDataException>(() => ImageAssetFiles.VerifyAsync(root, assets));
            Assert.Throws<InvalidDataException>(() => ImageAssetFiles.Load(root, assets));
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImageAssetFiles.VerifyAsync(root, assets, cancellation.Token));
            Assert.ThrowsAny<OperationCanceledException>(() => ImageAssetFiles.Load(root, assets, cancellation.Token));
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact]
    public void CatalogRejectsOverlapsOutOfBoundsAndConflictingFileMetadata()
    {
        var file = new ImageFile("atlas.png", 16, 16, 4);
        var a = new ImageAsset("a", file, 2, 2, 4, 4);
        ImageAssetFiles.ValidateCatalog([a, a with { Id = "alias" }, a with { Id = "b", X = 8 }]);
        Assert.Throws<InvalidDataException>(() => ImageAssetFiles.ValidateCatalog([a, a with { Id = "b", X = 4 }]));
        Assert.Throws<InvalidDataException>(() => ImageAssetFiles.ValidateCatalog([a with { X = 14 }]));
        Assert.Throws<InvalidDataException>(() => ImageAssetFiles.ValidateCatalog([a, a with { Id = "b", File = file with { Channels = 3 } }]));
    }
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    public void PackagePngRoundTripPreservesEveryByte(int channels)
    {
        byte[] bytes = Enumerable.Range(0, 37 * 19 * channels).Select(i => (byte)(i * 73)).ToArray();
        var encoded = new PngImage(37, 19, channels, bytes).Encode();
        // Independent bitwise reference checks every emitted PNG chunk's CRC.
        for (int offset = 8; offset < encoded.Length;)
        {
            int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(encoded.AsSpan(offset));
            uint crc = uint.MaxValue;
            foreach (byte value in encoded.AsSpan(offset + 4, length + 4))
            {
                crc ^= value;
                for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u);
            }
            Assert.Equal(~crc, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(encoded.AsSpan(offset + 8 + length)));
            offset += length + 12;
        }
        var decoded = PngImage.Decode(encoded);
        Assert.Equal(37, decoded.Width); Assert.Equal(19, decoded.Height); Assert.Equal(channels, decoded.Channels); Assert.Equal(bytes, decoded.Pixels);
    }
    [Fact]
    public void CorruptedPngIsRejectedBeforeDecompression()
    {
        var bytes = new PngImage(2, 1, 3, [1, 2, 3, 4, 5, 6]).Encode(); bytes[45] ^= 1;
        Assert.Throws<InvalidDataException>(() => PngImage.Decode(bytes));
        Assert.Throws<InvalidDataException>(() => PngImage.Decode(bytes[..^5]));
    }
    [Fact]
    public void AncillaryChunksAreIgnoredButUnknownCriticalChunksAreRejected()
    {
        var source = new PngImage(2, 1, 3, [1, 2, 3, 4, 5, 6]);
        byte[] encoded = source.Encode();
        byte[] withAncillary = InsertAfterHeader(encoded, "pHYs", [0, 0, 11, 0x2B, 0, 0, 11, 0x2B, 1]);
        withAncillary = InsertAfterHeader(withAncillary, "iTXt", []);
        var decoded = PngImage.Decode(withAncillary);
        Assert.Equal(2, decoded.Width); Assert.Equal(1, decoded.Height);
        Assert.Equal(3, decoded.Channels); Assert.Equal(source.Pixels, decoded.Pixels);
        Assert.Throws<InvalidDataException>(() => PngImage.Decode(InsertAfterHeader(encoded, "ABCD", [1, 2, 3])));
    }
    private static byte[] InsertAfterHeader(byte[] png, string type, byte[] payload)
    {
        byte[] chunk = new byte[payload.Length + 12];
        BinaryPrimitives.WriteInt32BigEndian(chunk, payload.Length);
        Encoding.ASCII.GetBytes(type, chunk.AsSpan(4));
        payload.CopyTo(chunk.AsSpan(8));
        uint crc = uint.MaxValue;
        foreach (byte value in chunk.AsSpan(4, payload.Length + 4))
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u);
        }
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + payload.Length), ~crc);
        return [.. png.AsSpan(0, 33), .. chunk, .. png.AsSpan(33)];
    }
    [Theory]
    [InlineData(16385, 1)]
    [InlineData(1, 16385)]
    public void EncoderRejectsDimensionsThatThePackageDecoderCannotRead(int width, int height)
    {
        Assert.Throws<InvalidDataException>(() => new PngImage(width, height, 1, new byte[width * height]).Encode());
    }

    [Fact]
    public void CatalogRejectsImagesAboveTheDecodedByteBudget()
    {
        var asset = new ImageAsset("oversized", "large.png", 16384, 16384, 4);
        Assert.Throws<InvalidDataException>(() => asset.Validate());
    }

    [Fact]
    public void EndChunkCannotCarryDataEvenWithAValidChecksum()
    {
        byte[] encoded = new PngImage(1, 1, 1, [42]).Encode();
        byte[] malformed = new byte[encoded.Length + 1];
        encoded.AsSpan(0, encoded.Length - 12).CopyTo(malformed);
        int offset = encoded.Length - 12;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(malformed.AsSpan(offset), 1);
        "IEND"u8.CopyTo(malformed.AsSpan(offset + 4));
        malformed[offset + 8] = 1;
        uint crc = uint.MaxValue;
        foreach (byte value in malformed.AsSpan(offset + 4, 5))
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u);
        }
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(malformed.AsSpan(offset + 9), ~crc);
        Assert.Throws<InvalidDataException>(() => PngImage.Decode(malformed));
    }

    [Theory]
    [InlineData("../outside.png")]
    [InlineData("../../outside.png")]
    [InlineData("C:/outside.png")]
    [InlineData("C:\\outside.png")]
    [InlineData("C:outside.png")]
    [InlineData("/outside.png")]
    [InlineData("\\outside.png")]
    [InlineData("\\\\server\\share\\outside.png")]
    public void AssetPathsCannotEscapePackage(string path) => Assert.Throws<InvalidDataException>(() => PackageFiles.Resolve(Path.GetTempPath(), path));

    [Fact]
    public void AssetPathsResolveUnderFilesystemRoot()
    {
        string root = Path.GetPathRoot(Path.GetFullPath(Path.GetTempPath()))!;
        Assert.Equal(Path.Combine(root, "images", "atlas.png"), PackageFiles.Resolve(root, "images/atlas.png"));
    }

    [Fact]
    public void AssetPathsRespectPlatformCaseSensitivity()
    {
        string root = Path.Combine(Path.GetTempPath(), "package");
        if (OperatingSystem.IsWindows())
            Assert.Equal(Path.Combine(Path.GetTempPath(), "PACKAGE", "atlas.png"), PackageFiles.Resolve(root, "../PACKAGE/atlas.png"));
        else
            Assert.Throws<InvalidDataException>(() => PackageFiles.Resolve(root, "../PACKAGE/atlas.png"));
    }

}
