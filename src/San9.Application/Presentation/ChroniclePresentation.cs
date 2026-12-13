using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

public sealed record ChronicleLine(GameClock Clock, string BbCode, int? ForceColorCode);
public sealed record ChronicleDate(string Year, string Month, string Xun);
public sealed record ChroniclePresentation(string RulerName, ChronicleLine[] Lines)
{
    // Facts are immutable and the history root is replaced only when a batch appends, so a repeated open of an
    // unchanged journal reuses the rendered lines instead of re-evaluating thirty years of messages.
    private sealed class Memo
    {
        public System.Collections.Immutable.ImmutableList<ChronicleFact>? History;
        public int? ForceId;
        public TextCatalog? Texts;
        public ChroniclePresentation? Value;
    }
    private static readonly ConditionalWeakTable<GameSession, Memo> Cache = new();

    public static ChroniclePresentation Read(GameSession session, TextCatalog texts, San9.Content.Interface.ChroniclePresentationDefinition definition, int? forceId = null)
    {
        var view = session.View;
        int? selected = forceId ?? view.PlayerForceId;
        if (selected is null) return new("", []);
        var memo = Cache.GetValue(session, _ => new());
        if (memo.Value is { } cached && ReferenceEquals(memo.History, session.History) && memo.ForceId == selected &&
            ReferenceEquals(memo.Texts, texts)) return cached;
        var force = view.World.Forces.Single(f => f.Id == selected);
        var context = session.Messages(texts);
        var messages = ChronicleForkMessages.Merge(definition);
        string name = ReadName(session, texts, selected);
        var lines = session.History.Where(f => f.ForceId == force.Id && f.Role != ChronicleForkMessages.MeritRole)
            .Select(f => RenderHistorical(f, context, view, texts, messages));
        var notes = session.Chronicle.Where(e => e.ForceId == force.Id).Select(e => new ChronicleLine(new(e.Year, e.Month, e.Day), MessageMarkup.Escape(e.Text), force.ColorCode));
        var result = new ChroniclePresentation(name, lines.Concat(notes).OrderBy(l => l.Clock.DayNumber).ToArray());
        memo.History = session.History; memo.ForceId = selected; memo.Texts = texts; memo.Value = result;
        return result;
    }

    // A historical fact remains stored even when its old rank, facility type, text or
    // message role is unavailable in today's content. Degrade only that line.
    private static ChronicleLine RenderHistorical(ChronicleFact fact, WorldMessageContext context, StrategySnapshot view,
        TextCatalog texts, San9.Content.Interface.ChroniclePresentationDefinition definition)
    {
        try { return Render(fact, context, view, texts, definition); }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or KeyNotFoundException or ArgumentException or OverflowException)
        {
            return new(fact.Clock, "历史记录（原资料已变更或缺失）", fact.ForceColorCode);
        }
    }

    // 旧档有时把我方被挖记成从自己挖人。按事发时的君主识别方向，绝不按执行者后来的归属补写历史。
    private static ChronicleFact RepairPoach(ChronicleFact fact)
    {
        if (fact.Role != "poached" ||
            fact.Values.GetValueOrDefault("other") is not { Entity.Kind: MessageEntityKind.Person } officer)
            return fact;
        var ruler = fact.Values.GetValueOrDefault("ruler")?.Entity;
        bool OwnName(MessageBinding? binding) => binding?.Entity switch
        {
            { Kind: MessageEntityKind.Person } person => person == ruler,
            { Kind: MessageEntityKind.Force } force => force.Id == fact.ForceId,
            _ => false
        };
        if (!OwnName(fact.Values.GetValueOrDefault("other-name"))) return fact;

        // 旧事实若只留了本方名字，无法确定当时由哪一军挖角。模板已带“军”字。
        var values = fact.Values.SetItem("actor", officer);
        if (!fact.TextKeys.ContainsKey("name") &&
            (!values.TryGetValue("name", out var source) || OwnName(source)))
            values = values.SetItem("name", new(0, "敌"));
        return fact with { Role = "poached-away", Values = values };
    }

    // V2.8d 之前的子嗣事实把父亲记在 actor、母亲记在 other，渲染成「我军父亲为母亲诞下一子」。
    // 生出孩子的永远是君主（Monarch 只能男性、母亲取君主配偶），所以「actor 正好是本势力君主」就是旧写法，
    // 两位对调即可；正确写入的新事实句首是母亲，不会命中。
    private static ChronicleFact RepairChildBirth(ChronicleFact fact, StrategySnapshot view)
    {
        if (fact.Role is not ("child-son" or "child-daughter")) return fact;
        if (view.Forces.FirstOrDefault(force => force.Id == fact.ForceId)?.LeaderId is not int ruler) return fact;
        if (!fact.Values.TryGetValue("actor", out var father) ||
            father.Entity is not { Kind: MessageEntityKind.Person } fatherPerson || fatherPerson.Id != ruler) return fact;
        if (!fact.Values.TryGetValue("other", out var mother) ||
            mother.Entity is not { Kind: MessageEntityKind.Person } motherPerson || motherPerson.Id == ruler) return fact;
        return fact with
        {
            Values = fact.Values
                .SetItem("actor", MessageBinding.Reference(MessageEntityKind.Person, motherPerson.Id))
                .SetItem("other", MessageBinding.Reference(MessageEntityKind.Person, fatherPerson.Id))
        };
    }

    internal static ChronicleLine Render(ChronicleFact fact, WorldMessageContext context, StrategySnapshot view,
        TextCatalog texts, San9.Content.Interface.ChroniclePresentationDefinition definition)
    {
        fact = RepairChildBirth(RepairPoach(fact), view);
        var values = fact.Values.ToDictionary();
        foreach (var (role, key) in fact.TextKeys) values[role] = new(0, texts.Resolve(key));
        // 旧档的 name 存出征时的攻方，ruler 存守方君主。主将后来可能改投守方。
        // 新档优先使用 other-name。缺失历史攻方时只写“敌军”，模板已带“军”。
        if (fact.Role == "enemy-sortie" && !values.ContainsKey("other-name"))
        {
            var ruler = values.GetValueOrDefault("ruler")?.Entity;
            values["other-name"] = values.TryGetValue("name", out var historical) &&
                historical.Entity != new MessageEntity(MessageEntityKind.Force, fact.ForceId) &&
                (historical.Entity is not null ? historical.Entity != ruler : !string.IsNullOrWhiteSpace(historical.Text))
                ? historical : new(0, "敌");
        }
        if (values.TryGetValue("facility-name", out var facility))
            values["facility-name"] = facility.Entity is not null ? context.Query("settlement.name", [facility])
                : new(0, texts.Resolve(view.FacilityNameSuffixKeys[checked((int)facility.Number)]));
        foreach (string role in new[] { "name", "other-name" })
            if (values.TryGetValue(role, out var value) && value.Entity is { } entity)
                values[role] = ResolveName(entity, value, context);
        if ((fact.Crew ?? []) is { Length: > 0 } crew)
            values["crew"] = new(0, PersonNames(crew, context));
        else if (fact.Role is "sortie" or "enemy-sortie" && values.TryGetValue("actor", out var captain) &&
            captain.Entity is { Kind: MessageEntityKind.Person } captainPerson)
            // 旧存档的出征事实没记随行武将，退回主将一人，句子不降级。
            values["crew"] = new(0, PersonNames([captainPerson.Id], context));
        if ((fact.Participants ?? []) is { Length: > 0 } participants)
            values["participants"] = new(0, UnitNames(participants, context));
        var messageDefinition = definition.Messages[fact.Role];
        ProducedMessage message;
        try { message = ProgressMessageProducer.Produce(messageDefinition, context.AtOccurrence(fact.Clock), texts, values, _ => 0).Message; }
        catch (KeyNotFoundException)
        {
            // Facts are immutable: a save written by an older build may not carry every slot its role now
            // asks for (an enemy sortie used to record only the friendly force name). Fill the absent ones
            // with a readable stand-in and render again, so the whole line survives instead of becoming the
            // placeholder. New facts are expected to carry their full slot set.
            foreach (string slot in MessageGraph.Requirements(messageDefinition.Key, texts.Messages).Bindings)
                if (!messageDefinition.Bindings.TryGetValue(slot, out var binding))
                    throw new InvalidDataException($"Message {messageDefinition.Key} requires undeclared slot {slot}.");
                else if (!values.ContainsKey(binding))
                    values[binding] = new(0, StandInText(binding));
            message = ProgressMessageProducer.Produce(messageDefinition, context.AtOccurrence(fact.Clock), texts, values, _ => 0).Message;
        }
        return new(fact.Clock, message.BbCode, fact.ForceColorCode);
    }

    // A name that no longer resolves (a force dropped from this world, an officer deleted from the scenario)
    // still gets a readable word: an empty slot would silently produce a broken sentence, and throwing would
    // take the whole line down to the placeholder.
    private static MessageBinding ResolveName(MessageEntity entity, MessageBinding value, WorldMessageContext context)
    {
        try
        {
            return context.Query(entity.Kind switch { MessageEntityKind.Person => "person.name", MessageEntityKind.Force => "force.name",
                MessageEntityKind.Rank => "rank.name", _ => "settlement.name" }, [value]);
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            return new(0, entity.Kind switch { MessageEntityKind.Person => "某将", MessageEntityKind.Force => "某势力",
                MessageEntityKind.Rank => "某爵位", _ => "某地" });
        }
    }

    private static string StandInText(string binding) => binding switch
    {
        "other-name" => "敌军",
        "name" => "某势力",
        "place" or "target" => "某地",
        _ => ""
    };

    // Units are referenced by their commander: a field unit may be gone by the time the journal is opened, while a
    // person reference still resolves. The suffix matches the in-game "〇〇队" unit naming.
    private static string UnitNames(System.Collections.Immutable.ImmutableArray<int> participants, WorldMessageContext context) =>
        string.Join("、", participants.Select(id => PersonNames([id], context) + "队"));

    // A crew is one unit's officers, so names are listed as people rather than as separate units.
    private static string PersonNames(System.Collections.Immutable.ImmutableArray<int> people, WorldMessageContext context) =>
        string.Join("、", people.Select(id => context.Query("person.name", [MessageBinding.Reference(MessageEntityKind.Person, id)]).Text));

    public static string Hint(GameSession session, TextCatalog texts, San9.Content.Interface.ChroniclePresentationDefinition definition, string role, int? forceId = null)
    {
        string name = ReadName(session, texts, forceId);
        return ProgressMessageProducer.Produce(definition.Hints[role], session.Messages(texts), texts,
            new Dictionary<string, MessageBinding> { ["name"] = new(0, name) }, _ => 0).Message.BbCode;
    }

    private static string ReadName(GameSession session, TextCatalog texts, int? forceId = null)
    {
        int? selected = forceId ?? session.View.PlayerForceId;
        if (selected is null) return "";
        var force = session.Snapshot.Forces.Single(f => f.Id == selected);
        return force.CountryTitleId is int title ? texts.Resolve(session.View.Information.CountryTitles.Single(t => t.Id == title).NameKey)
            : force.LeaderId is int leader ? session.Messages(texts).Query("person.name", [MessageBinding.Reference(MessageEntityKind.Person, leader)]).Text!
            : texts.Resolve(session.View.Forces.Single(f => f.Id == force.Id).NameKey);
    }

    public ChronicleDate DateAt(int index)
    {
        var clock = Lines[index].Clock;
        GameClock? previous = index == 0 ? null : Lines[index - 1].Clock;
        bool yearChanged = previous?.Year != clock.Year;
        bool monthChanged = yearChanged || previous?.Month != clock.Month;
        bool xunChanged = monthChanged || previous?.Xun != clock.Xun;
        return new(yearChanged ? $"{clock.Year}年" : "", monthChanged ? $"{clock.Month}月" : "",
            xunChanged ? clock.Xun switch { XunIndex.Early => "上旬", XunIndex.Middle => "中旬", XunIndex.Late => "下旬", _ => throw new InvalidOperationException() } : "");
    }
}
