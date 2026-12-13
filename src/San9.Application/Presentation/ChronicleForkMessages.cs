using San9.Content.Interface;

namespace San9.Application.Presentation;

/// <summary>
/// Fork-only journal roles. Their wording lives in the shared message library
/// (<c>shared/messages/presentation.json</c>) and is bound here at run time, so a scenario package never has to
/// carry the new roles and no upstream white-list has to grow. A missing definition degrades only that line.
/// </summary>
internal static class ChronicleForkMessages
{
    /// <summary>Merit batches travel through the same persisted fact list but are never rendered as journal lines.</summary>
    internal const string MeritRole = "merit";

    private static DecisionMessageDefinition Define(string key, params string[] slots) =>
        new(key, slots.ToDictionary(slot => slot, slot => slot, StringComparer.Ordinal));

    private static readonly Dictionary<string, DecisionMessageDefinition> Roles = new(StringComparer.Ordinal)
    {
        ["sortie"] = Define("presentation.chronicle.sortie", "soldiers", "place", "target", "actor", "crew"),
        ["enemy-sortie"] = Define("presentation.chronicle.enemy-sortie", "soldiers", "target", "actor", "other-name", "crew"),
        ["unit-destroyed"] = Define("presentation.chronicle.unit-destroyed", "actor", "other", "other-name"),
        ["unit-lost"] = Define("presentation.chronicle.unit-lost", "actor", "other", "other-name"),
        ["unit-routed"] = Define("presentation.chronicle.unit-routed", "actor"),
        ["unit-routed-enemy"] = Define("presentation.chronicle.unit-routed-enemy", "actor", "other", "other-name"),
        ["city-stormed"] = Define("presentation.chronicle.city-stormed", "participants", "other-name", "place"),
        ["facility-stormed"] = Define("presentation.chronicle.facility-stormed", "participants", "other-name", "place"),
        ["city-stormed-lost"] = Define("presentation.chronicle.city-stormed-lost", "participants", "other-name", "place"),
        ["facility-stormed-lost"] = Define("presentation.chronicle.facility-stormed-lost", "participants", "other-name", "place"),
        ["recruited"] = Define("presentation.chronicle.recruited", "other"),
        ["poached"] = Define("presentation.chronicle.poached", "other", "other-name"),
        ["poached-away"] = Define("presentation.chronicle.poached-away", "actor", "name"),
        ["defected-in"] = Define("presentation.chronicle.defected-in", "actor", "name"),
        ["defected-out"] = Define("presentation.chronicle.defected-out", "actor", "name"),
        ["sworn-brothers"] = Define("presentation.chronicle.sworn-brothers", "actor", "other"),
        ["married"] = Define("presentation.chronicle.married", "actor", "other"),
        ["child-son"] = Define("presentation.chronicle.child-son", "actor", "other", "name"),
        ["child-daughter"] = Define("presentation.chronicle.child-daughter", "actor", "other", "name"),
        ["trainee-found"] = Define("presentation.chronicle.trainee-found", "actor"),
        ["officer-killed"] = Define("presentation.chronicle.officer-killed", "actor", "other", "name"),
        ["officer-slain"] = Define("presentation.chronicle.officer-slain", "actor", "other", "other-name"),
        ["war-declared"] = Define("presentation.chronicle.war-declared", "name", "other-name"),
        ["facility-ruined"] = Define("presentation.chronicle.facility-ruined", "place", "name"),
        ["food-exhausted"] = Define("presentation.chronicle.food-exhausted", "name"),
        ["treasure-found"] = Define("presentation.chronicle.treasure-found", "actor", "treasure", "place"),
        ["officer-left"] = Define("presentation.chronicle.officer-left", "actor"),
        ["officer-exiled"] = Define("presentation.chronicle.officer-exiled", "actor", "place"),
        ["officer-executed"] = Define("presentation.chronicle.officer-executed", "actor", "other-name"),
        ["adviser-replaced"] = Define("presentation.chronicle.adviser-replaced", "actor", "other"),
        // 天下大势：AI 势力之间的城池／据点易手，写给玩家势力看（第三方视角，不用“我军”）。
        ["world-captured"] = Define("presentation.chronicle.world-captured", "place", "other-name", "name"),
        ["world-facility-captured"] = Define("presentation.chronicle.world-facility-captured", "place", "other-name", "name"),
        // 势力消失的前因：劝降、统合、城池尽失、无人可用、君主阵亡，都补一句给第三方玩家。
        ["world-absorbed"] = Define("presentation.chronicle.world-absorbed", "name", "other-name"),
        ["world-consolidated"] = Define("presentation.chronicle.world-consolidated", "name", "other-name"),
        ["world-territory-lost"] = Define("presentation.chronicle.world-territory-lost", "name"),
        // 最后一座城是被守将献出去的：既不是被攻占，也不是人没了，得单独说一句。
        ["world-city-ceded"] = Define("presentation.chronicle.world-city-ceded", "name"),
        ["world-people-lost"] = Define("presentation.chronicle.world-people-lost", "name"),
        ["world-ruler-fallen"] = Define("presentation.chronicle.world-ruler-fallen", "actor"),
    };

    internal static IReadOnlyDictionary<string, DecisionMessageDefinition> Messages => Roles;

    /// <summary>Scenario roles win; a fork role is only added when the package does not define that role itself.</summary>
    internal static ChroniclePresentationDefinition Merge(ChroniclePresentationDefinition definition)
    {
        var messages = new Dictionary<string, DecisionMessageDefinition>(definition.Messages, StringComparer.Ordinal);
        foreach (var (role, message) in Roles) messages.TryAdd(role, message);
        return definition with { Messages = messages };
    }
}
