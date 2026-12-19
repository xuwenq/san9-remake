using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Importer.San9PkTc101.Scenarios;

public static class DiplomacyContentCompiler
{
    public static AllianceState? Alliance(int remainingXun, IReadOnlyList<San9ScenarioForceRecord> forces,
        IReadOnlySet<int> supportedMainForces)
    {
        // 联盟角色只属于根势力：模组工具会把成员标志也写到子军团记录上（游戏忽略这些标志），这里同样只读根势力。
        var raw = forces.Where(f => f.RuntimeOwningForceId == f.Id)
            .Where(f => f.IsAllianceMember || f.IsAllianceLeader || f.IsAllianceTarget).ToArray();
        if (remainingXun == 0 && raw.Length == 0) return null;
        // 没有城池的势力不参与联盟（游戏忽略其标志），同样过滤；标记者全被过滤时联盟不生效。
        var marked = raw.Where(f => supportedMainForces.Contains(f.Id)).ToArray();
        if (raw.Length > 0 && marked.Length == 0) return null;
        if (remainingXun <= 0 ||
            marked.Count(f => f.IsAllianceTarget) != 1 || marked.Count(f => f.IsAllianceLeader) != 1 ||
            marked.Any(f => f.IsAllianceLeader && !f.IsAllianceMember || f.IsAllianceTarget && f.IsAllianceMember))
            throw new InvalidDataException("Source alliance roles or duration cannot be represented consistently.");
        var members = marked.Where(f => f.IsAllianceMember).Select(f => f.Id).Order().ToImmutableArray();
        // 过滤后成员不足两人（只剩盟主）时联盟在游戏中不成立；按无联盟导入。
        if (members.Length < 2) return null;
        var alliance = new AllianceState(marked.Single(f => f.IsAllianceTarget).Id, marked.Single(f => f.IsAllianceLeader).Id,
            members, remainingXun);
        try { alliance.Validate(supportedMainForces); }
        catch (ArgumentException error) { throw new InvalidDataException("Invalid source alliance.", error); }
        return alliance;
    }
}
