using San9.Application.Personnel;

namespace San9.Client.Godot;

internal enum PortraitCategory { All, Trainee, Kinship, NewOfficer, Other }

/// <summary>头像编辑器的“分类”下拉：按头像编号段区分用途，并初始化提拔武将的偏武将/偏军师半区。</summary>
internal static class PortraitCategories
{
    /// <summary>合并后的筛选下拉：性别与用途分类二选一。</summary>
    internal static readonly string[] FilterLabels = ["全部头像", "男性头像", "女性头像", "提拔武将", "子女", "新武将", "其他"];

    internal static PortraitCategory CategoryForFilter(int filter) => filter switch
    {
        3 => PortraitCategory.Trainee,
        4 => PortraitCategory.Kinship,
        5 => PortraitCategory.NewOfficer,
        6 => PortraitCategory.Other,
        _ => PortraitCategory.All
    };

    internal static readonly string[] KinshipLabels = ["全部子女", .. KinshipPortraits.Pools.Select(pool => pool.Name)];

    internal static bool MatchesKinship(int pool, int id) =>
        pool <= 0 || id >= KinshipPortraits.Pools[pool - 1].First && id <= KinshipPortraits.Pools[pool - 1].Last;

    internal static bool Matches(PortraitCategory category, int id) => category switch
    {
        PortraitCategory.All => true,
        PortraitCategory.Trainee => id >= TraineeGeneration.FirstCandidatePortrait &&
            id < TraineeGeneration.FirstCandidatePortrait + TraineeGeneration.CandidatePortraitCount,
        PortraitCategory.Kinship => id >= KinshipPortraits.FirstPortraitId && id <= KinshipPortraits.LastPortraitId,
        PortraitCategory.NewOfficer => id >= 1350 && id <= 1832,
        _ => id is >= 0 and < 786 or >= 836 and < KinshipPortraits.FirstPortraitId or > KinshipPortraits.LastPortraitId and < 1350 or > 1832
    };

    internal static string Describe(int id) => id switch
    {
        >= 0 and < 786 => "名将",
        _ when TraineeGeneration.IsMartialPortrait(id) => "提拔·偏武将",
        _ when TraineeGeneration.IsStrategistPortrait(id) => "提拔·偏军师",
        >= KinshipPortraits.FirstPortraitId and <= KinshipPortraits.LastPortraitId =>
            "子女·" + KinshipPortraits.Pools.First(pool => id >= pool.First && id <= pool.Last).Name,
        >= 1350 and <= 1832 => "新武将",
        _ => "其他"
    };
}
