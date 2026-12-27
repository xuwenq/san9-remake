using San9.Application.Presentation;

namespace San9.Client.Godot;

internal static class DiplomacyNarration
{
    public static IReadOnlyList<CommandMessage> Filter(IReadOnlyList<CommandMessage> messages, bool enabled) =>
        enabled ? messages : messages.Where(message => !message.DiplomacyDialogue).ToArray();

    /// <summary>简化俘虏交换：不建外交场景，结果旁白只留非对白的结算摘要。</summary>
    public static IReadOnlyList<CommandMessage> FilterPrisonerReturn(IReadOnlyList<CommandMessage> messages, bool enabled, bool simplify) =>
        simplify ? messages.Where(message => !message.DiplomacyDialogue).ToArray() : Filter(messages, enabled);
}
