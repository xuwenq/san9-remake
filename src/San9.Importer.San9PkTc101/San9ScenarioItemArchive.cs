using System.Collections.ObjectModel;

namespace San9.Importer.San9PkTc101;

public enum San9ScenarioItemDiscoveryState : ushort
{
    Invalid = 0,
    NotUnearthed = 1,
    Unearthed = 2,
}

public sealed record San9ScenarioItemRecord(
    int Id,
    ushort SerializedId,
    ushort ResourceId1,
    ushort ResourceId2,
    ushort ImageId,
    ushort CategoryId,
    ushort LoyaltyChange,
    ushort AbilityBonus,
    ushort TacticCode,
    ushort HolderPersonCode,
    ushort DiscoveryStateCode,
    ushort DiscoveryLocationCode)
{
    public San9ScenarioItemDiscoveryState DiscoveryState =>
        (San9ScenarioItemDiscoveryState)(DiscoveryStateCode & 0xFF);

    public bool IsBuiltIn => Id < San9ScenarioItemArchive.BuiltInCount;

    public bool IsInvalid => DiscoveryState == San9ScenarioItemDiscoveryState.Invalid;

    public bool CanBeUnearthed =>
        DiscoveryState == San9ScenarioItemDiscoveryState.NotUnearthed;

    public bool IsUnearthed => DiscoveryState == San9ScenarioItemDiscoveryState.Unearthed;

    /// <summary>低字节是兵法编号（0xFF 表示无）；高字节在原版与模组数据里是含义未定的标志位（原版常为 0，
    /// 首屠系模组常为 0xFF），不能当作编号的一部分。</summary>
    public int? TacticId => (TacticCode & 0xFF) < San9ScenarioItemArchive.TacticCount ? (int)(TacticCode & 0xFF) : null;

    public int? HolderPersonId =>
        HolderPersonCode < San9ScenarioItemArchive.RuntimePersonCount ? HolderPersonCode : null;

    public int? DiscoveryLocationId =>
        DiscoveryLocationCode < San9ScenarioItemArchive.DiscoveryLocationLimit
            ? DiscoveryLocationCode
            : null;
}

public static class San9ScenarioItemArchive
{
    public const int RecordCount = 120;
    public const int BuiltInCount = 100;
    public const int RecordSize = 22;
    public const int TacticCount = 41;
    public const int RuntimePersonCount = 850;
    public const int DiscoveryLocationLimit = 250;

    private const ushort MissingCode = ushort.MaxValue;
    private const int MissingTacticByte = 0xFF;
    private const int ImageCount = 100;
    private const int CategoryCount = 13;
    private const int DiscoveryStateCount = 3;

    public static IReadOnlyList<San9ScenarioItemRecord> ReadKnownRecords(Stream stream)
    {
        San9ScenarioLayout layout = San9ScenarioArchive.ReadKnownLayout(stream);
        San9ScenarioSection section = layout.GetRequiredSection("item");
        if (section.Size != RecordCount * RecordSize)
        {
            throw new InvalidDataException("Scenario item section has an unexpected size.");
        }

        stream.Position = section.DataOffset;
        using BinaryReader reader = new(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        List<San9ScenarioItemRecord> records = new(RecordCount);
        for (int index = 0; index < RecordCount; index++)
        {
            San9ScenarioItemRecord record = new(
                index,
                reader.ReadUInt16(),
                reader.ReadUInt16(),
                reader.ReadUInt16(),
                reader.ReadUInt16(),
                reader.ReadUInt16(),
                reader.ReadUInt16(),
                reader.ReadUInt16(),
                reader.ReadUInt16(),
                reader.ReadUInt16(),
                reader.ReadUInt16(),
                reader.ReadUInt16());

            ValidateRecord(record);
            records.Add(record);
        }

        if (stream.Position != section.DataOffset + section.Size)
        {
            throw new InvalidDataException("Scenario item records do not fill the item section exactly.");
        }

        return new ReadOnlyCollection<San9ScenarioItemRecord>(records);
    }

    private static void ValidateRecord(San9ScenarioItemRecord record)
    {
        int resourceCount = record.IsBuiltIn ? BuiltInCount : RecordCount;
        if (record.ResourceId1 >= resourceCount || record.ResourceId2 >= resourceCount)
        {
            throw new InvalidDataException($"Scenario item record {record.Id} has an invalid resource id.");
        }

        // 画像编号按低字节读取：模组工具会在高字节写入标志位（如 0x0A/0xFF），游戏本身忽略。
        if ((record.ImageId & 0xFF) >= ImageCount)
        {
            throw new InvalidDataException($"Scenario item record {record.Id} has an invalid image id.");
        }

        if (record.CategoryId >= CategoryCount)
        {
            throw new InvalidDataException($"Scenario item record {record.Id} has an invalid category id.");
        }

        if ((record.TacticCode & 0xFF) != MissingTacticByte && (record.TacticCode & 0xFF) >= TacticCount)
        {
            throw new InvalidDataException($"Scenario item record {record.Id} has an invalid tactic code.");
        }

        if (record.HolderPersonCode != MissingCode && record.HolderPersonCode >= RuntimePersonCount)
        {
            throw new InvalidDataException($"Scenario item record {record.Id} has an invalid holder person code.");
        }

        if ((record.DiscoveryStateCode & 0xFF) >= DiscoveryStateCount)
        {
            throw new InvalidDataException($"Scenario item record {record.Id} has an invalid discovery state code.");
        }

        if (record.DiscoveryLocationCode != MissingCode &&
            record.DiscoveryLocationCode >= DiscoveryLocationLimit)
        {
            throw new InvalidDataException($"Scenario item record {record.Id} has an invalid discovery location code.");
        }
    }
}
