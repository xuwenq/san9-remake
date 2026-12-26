namespace San9.Core.Domain;

/// <summary>
/// 临时互不侵犯：在剩余旬数内，AI 不把双方视为对手（用于剧本开局的缓冲期）。
/// 到期后自动移除，不写入剧本事件历史。
/// </summary>
public sealed record TruceState(int ForceId, int TargetForceId, int RemainingXun);
