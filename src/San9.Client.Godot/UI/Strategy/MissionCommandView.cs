using San9.Content.Text;
using Godot;
using San9.Application;
using San9.Application.Presentation;
using San9.Content.Interface;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Client.Godot;

public partial class MissionCommandView : CommandPreparationView
{
    public Action<string> BatchFinished { get; init; } = null!;
    public MissionDraft Draft { get; init; } = null!;
    public GameSession Session { get; init; } = null!;
    public MapWorld World { get; init; } = null!;
    public Action SelectionChanged { get; init; } = null!;
    protected override bool IsCurrent => Draft.IsCurrent;
    // Original content rectangles and edit/card anchors, verified in RE-0182.
    private Rect2 Bounds => Draft.Kind switch
    {
        "false-report" or "disorder" => new(248, 168, 528, 432),
        "inspire" or "rescue" => new(276, 164, 472, 440),
        "alienate" => new(164, 192, 696, 384), "burn" => new(164, 216, 696, 336),
        "seize" => new(164, 200, 696, 368), "rumor" => new(292, 248, 440, 272),
        "gift" => new(304, 220, 416, 328), "request" => new(304, 240, 416, 288),
        "return" => new(264, 236, 496, 296), _ => new(304, 256, 416, 256)
    };
    private string TargetName(MissionTargetKind kind, int? id)
    {
        if (id is not int value) return "";
        return kind switch
        {
            MissionTargetKind.Officer => Texts.Resolve(Draft.View.Officers.Single(p => p.Id == value).NameKey),
            MissionTargetKind.Settlement => Draft.View.Settlements.Single(p => p.Id == value).ResolveName(Texts),
            MissionTargetKind.Unit => new InformationQuery(Session, Texts).Read(InformationCategory.Units).Rows.Single(r => r.Key.Id == value).Cells[0].Text,
            _ => Texts.Resolve(Draft.View.Forces.Single(p => p.Id == value).NameKey)
        };
    }
    protected override void Build()
    {
        var bounds = Bounds; var at = bounds.Position;
        string idle = Draft.ActorId is null ? CommandText.Resolve(Texts, "failure.no-actor") : Texts.Resolve(CommandMenuSkin.HintKey(Draft.Kind));
        var message = new GameMessageBar { Textures = Textures, Text = idle };
        var window = new CommandWindow { Texts = Texts, Textures = Textures, Title = CommandText.Resolve(Texts, "title." + Draft.Kind), Position = at, Size = bounds.Size,
            CanAccept = Draft.CanExecute, Accepted = Submit, Closed = Closed,
            HintChanged = Draft.IsDiplomacy ? hint => message.Text = hint ?? idle : null,
            AcceptHint = Draft.IsDiplomacy ? DiplomacyAcceptHint() : null,
            CancelHint = CommandText.Resolve(Texts, "hint.cancel"),
            HelpHint = CommandText.Resolve(Texts, "hint.help"), CloseHint = CommandText.Resolve(Texts, "hint.close"),
            Help = () => Notice(Texts.Resolve(CommandMenuSkin.DescriptionKey(Draft.Kind))) };
        Body.AddChild(window);
        var (source, sourceWidth) = CommandPanelArt.SourcePlate(CommandText.Resolve(Texts, "value.source", Draft.View.Settlements.Single(p => p.Id == Draft.Home.Id).ResolveName(Texts)));
        Body.AddChild(new MissionCommandFields { Textures = Textures, Bounds = bounds, SourceWidth = sourceWidth,
            DividerWidth = Draft.IsDiplomacy ? 416 : bounds.Size.X });
        Label(source, at, new(sourceWidth,32));
        int arrivalX = Draft.Kind switch { "alienate" or "gift" or "request" or "surrender" => 256, "rumor" => 280,
            "burn" or "return" or "seize" => 336, _ => (int)bounds.Size.X - 152 };
        int arrivalWidth = Draft.Kind is "alienate" or "burn" or "seize" or "rumor" ? 152 : 136;
        if (Draft.SupportsMultipleActors) arrivalX = (int)bounds.Size.X - 160;
        Body.AddChild(new CommandArrivalField { Textures = Textures, Position = at + new Vector2(arrivalX,0), Size = new(arrivalWidth,32),
            Text = Draft.Kind is ("gift" or "return") && Draft.TargetId is null ? "" :
                CommandArrivalField.FormatDays(Texts, Draft.Preview.JourneyDays) });
        int actorY = Draft.Kind switch { "false-report" or "disorder" => 312, "inspire" or "rescue" => 320,
            "alienate" or "return" => 176, "seize" => 152, "burn" => 120, "rumor" => 160,
            "gift" => 88, _ => 128 };
        var targetButton = window.ActionButton(Draft.Kind == "return" ? CommandText.Resolve(Texts, "label.prisoner") : Draft.TargetKind == MissionTargetKind.Unit ? CommandText.Resolve(Texts, "label.target-unit") : Draft.TargetKind == MissionTargetKind.Officer ? CommandText.Resolve(Texts, "label.target-officer") :
            Draft.TargetKind == MissionTargetKind.Settlement ? CommandText.Resolve(Texts, "label.target-facility") : CommandText.Resolve(Texts, "label.recipient-force"), "edit", new(0,48,104,40),
            () => { if (Draft.Kind == "return") Select(InformationCategory.Officers, Draft.Prisoners, Draft.SecondaryId, id => { Draft.SetPrisoner(id); Changed(); }, officerTargets: true); else SelectTarget(false); });
        targetButton.Disabled = !Draft.CanSelectTarget;
        if (Draft.IsDiplomacy)
            window.BindHint(targetButton, CommandText.Resolve(Texts, Draft.Kind == "return" ? "hint.prisoner" : "hint.force"));
        if (Draft.Kind == "alienate")
        {
            Person(Draft.View, Draft.TargetId, at + new Vector2(104,48));
            var target = Draft.View.World.Officers.SingleOrDefault(p => p.Id == Draft.TargetId);
            Properties(at + new Vector2(312,48), new(CommandText.Resolve(Texts, "label.force"), target?.OwnerId is int owner ? TargetName(MissionTargetKind.Force,owner) : "",80),
                new(CommandText.Resolve(Texts, "label.loyalty"), target is null ? "" : target.Loyalty.ToString(),40),
                new(CommandText.Resolve(Texts, "label.intelligence"), target is null ? "" : Draft.View.Officers.Single(p => p.Id == target.Id).Abilities.Intelligence.ToString(),40));
        }
        else if (Draft.Kind == "return")
        {
            // The original first selector is the prisoner; its captor determines the receiving force.
            Person(Draft.View, Draft.SecondaryId, at + new Vector2(104,48));
            WideProperties(at+new Vector2(312,48),80,new(CommandText.Resolve(Texts, "label.recipient-force"),TargetName(MissionTargetKind.Force,Draft.TargetId),80),
                new(CommandText.Resolve(Texts, "label.relation"),Relation(Draft.TargetId),48));
        }
        else
        {
            int targetWidth = Draft.TargetKind switch { MissionTargetKind.Unit => 96, MissionTargetKind.Force => 80, _ => 144 };
            Value(TargetName(Draft.TargetKind,Draft.TargetId),at+new Vector2(104,48),new(targetWidth,32));
            if (Draft.TargetKind == MissionTargetKind.Unit)
            {
                var unit = Draft.View.World.Units.SingleOrDefault(u => u.Id == Draft.TargetId);
                var previewFrame = new CommandUnitPreview { Textures = Textures, Position = at + new Vector2(104,88) };
                if (unit is not null && Draft.TargetRegionId is int mapRegion)
                    previewFrame.Preview = World.CreateInformationPreview(mapRegion,Texts,unit.Id);
                Body.AddChild(previewFrame);
                if (Draft.Kind is "false-report" or "disorder")
                    WideProperties(at+new Vector2(360,56),80,new(CommandText.Resolve(Texts, "label.force"),TargetName(MissionTargetKind.Force,unit?.OwnerId),80),
                        new(CommandText.Resolve(Texts, "label.soldiers"),unit?.Soldiers.ToString() ?? "",56),new(CommandText.Resolve(Texts, "label.morale"),unit?.Morale.ToString() ?? "",40),
                        new(Draft.Kind == "false-report" ? CommandText.Resolve(Texts, "label.max-intelligence") : CommandText.Resolve(Texts, "label.commander-leadership"),unit is null ? "" : Draft.Kind == "false-report" ?
                            Draft.View.Officers.Where(o => o.UnitId == unit.Id && o.IsServing).Select(o => o.Abilities.Intelligence).DefaultIfEmpty(0).Max().ToString() :
                            Ability(unit.CommanderId,leadership:true),40));
                else
                    Properties(at+new Vector2(360,88),new(CommandText.Resolve(Texts, "label.soldiers"),unit?.Soldiers.ToString() ?? "",56),new(CommandText.Resolve(Texts, "label.morale"),unit?.Morale.ToString() ?? "",40),
                        new(CommandText.Resolve(Texts, "label.state"),unit is null ? "" : new InformationQuery(Session,Texts).Read(InformationCategory.Units,1).Rows.Single(r => r.Key.Id == unit.Id).Cells[4].Text,48));
            }
            if (Draft.TargetKind == MissionTargetKind.Settlement)
            {
                var place = Draft.View.World.Settlements.SingleOrDefault(p => p.Id == Draft.TargetId);
                int? commander = place is null ? null : new AdministrativeCatalog(Draft.View,Texts).Commander(place.Id)?.Id;
                List<OfficerProperty> properties = [new(CommandText.Resolve(Texts, "label.force"),TargetName(MissionTargetKind.Force,place?.OwnerId),80),new(CommandText.Resolve(Texts, "label.commander-leadership"),Ability(commander,leadership:true),40)];
                if (Draft.Kind == "seize") properties.Add(new(CommandText.Resolve(Texts, "label.soldiers"),place?.Soldiers.ToString() ?? "",64));
                SpacedProperties(at+new Vector2(312,56),80,24,properties.ToArray());
            }
            if (Draft.TargetKind == MissionTargetKind.Force)
            {
                var force = Draft.View.World.Forces.SingleOrDefault(f => f.Id == Draft.TargetId);
                if (Draft.Kind == "rumor") WideProperties(at+new Vector2(312,52),80,new(CommandText.Resolve(Texts, "label.ruler-intelligence"),Ability(force?.LeaderId),40),new(CommandText.Resolve(Texts, "label.adviser-intelligence"),Ability(force?.AdviserId),40));
                else if (Draft.Kind == "request")
                {
                    WideProperties(at+new Vector2(208,52),80,new OfficerProperty(CommandText.Resolve(Texts, "label.relation"),Relation(Draft.TargetId),48));
                    int? owner = Draft.View.World.Settlements.SingleOrDefault(p => p.Id == Draft.SecondaryId)?.OwnerId;
                    WideProperties(at+new Vector2(208,92),80,new OfficerProperty(CommandText.Resolve(Texts, "label.target-force"),TargetName(MissionTargetKind.Force,owner),80));
                }
                else if (Draft.Kind == "surrender")
                {
                    Caption(CommandText.Resolve(Texts, "label.actor-force"),at+new Vector2(0,88),new(96,32));
                    Value(TargetName(MissionTargetKind.Force,Draft.View.PlayerForceId),at+new Vector2(104,88),new(80,32));
                    Properties(at+new Vector2(192,52),new OfficerProperty(CommandText.Resolve(Texts, "label.trust"),force?.Trust.ToString() ?? "",48));
                    Properties(at+new Vector2(192,92),new OfficerProperty(CommandText.Resolve(Texts, "label.trust"),Draft.View.World.Forces.Single(f => f.Id == Draft.View.PlayerForceId).Trust.ToString(),48));
                }
                else Properties(at+new Vector2(192,52),new OfficerProperty(CommandText.Resolve(Texts, "label.relation"),Relation(Draft.TargetId),48));
            }
            if (Draft.Kind is "rumor" or "request")
            {
                var secondaryButton = window.ActionButton(Draft.Kind == "rumor" ? CommandText.Resolve(Texts, "label.target-force") : CommandText.Resolve(Texts, "label.target-facility"), "edit", new(0,Draft.Kind == "rumor" ? 112 : 88,104,40), () => SelectTarget(true));
                secondaryButton.Disabled = !Draft.CanSelectSecondaryTarget;
                if (Draft.IsDiplomacy)
                    window.BindHint(secondaryButton, CommandText.Resolve(Texts, Draft.TargetId is null ? "hint.force" : "hint.target-facility"));
                Value(TargetName(Draft.SecondaryKind,Draft.SecondaryId),at+new Vector2(104,Draft.Kind == "rumor" ? 112 : 88),new(Draft.Kind == "rumor" ? 80 : 96,32));
            }
        }
        var actorButton = window.ActionButton(CommandText.Resolve(Texts, "label.actor"), "edit", new(0,actorY,104,40), SelectActor);
        actorButton.Disabled = !Draft.CanSelectActor;
        if (Draft.IsDiplomacy)
            window.BindHint(actorButton, Draft.Actors.IsEmpty ? idle : Texts.Resolve(CommandMenuSkin.OfficerSelectionHintKey));
        if (Draft.SupportsMultipleActors) BuildActorRoster(at, actorY);
        else
        {
            Person(Draft.View,Draft.ActorId,at+new Vector2(104,actorY));
            var abilities = Draft.View.Officers.SingleOrDefault(person => person.Id == Draft.ActorId)?.Abilities;
            int? ability = Draft.ActorPriorityField switch
            {
                "politics" => abilities?.Politics, "leadership" => abilities?.Leadership, _ => abilities?.Intelligence
            };
            SpacedProperties(at+new Vector2(Draft.TargetKind == MissionTargetKind.Unit ? 360 : 312,actorY),
                Draft.Kind is "false-report" or "disorder" or "rumor" or "return" ? 80 : 48, 8,
                new OfficerProperty(CommandText.Resolve(Texts,"label." + Draft.ActorPriorityField),ability?.ToString() ?? "",40));
        }
        if (Draft.Kind == "inspire")
        {
            Properties(at+new Vector2(360,352),new OfficerProperty(CommandText.Resolve(Texts, "label.inspiration"),Draft.ActorKnowsInspiration is null ? "" : Draft.ActorKnowsInspiration == true ? "○" : "×",32));
        }
        if (Draft.Kind == "gift") BuildGift(window,at);
        if (Draft.Kind == "request")
        {
            Caption(CommandText.Resolve(Texts,"label.request-period"),at+new Vector2(0,256),new(96,32));
            Value(CommandText.Resolve(Texts,"value.days",180),at+new Vector2(104,256),new(56,32));
        }
        Body.AddChild(message);
        if (Draft.Kind is "disorder" or "false-report")
            Body.AddChild(CommandWindow.CreateActionButton(Textures, "批量计略", "edit",
                new Rect2(432, 615, 160, 42), OpenBatch, 18));
    }
    private string DiplomacyAcceptHint() => CommandText.Resolve(Texts, Draft.ActorId is null ? "failure.no-actor" :
        Draft.Kind == "return" && Draft.SecondaryId is null ? "hint.choose-prisoner" :
        Draft.TargetId is null ? "hint.force" :
        Draft.Kind == "request" && Draft.SecondaryId is null ? "hint.target-facility" :
        Draft.Kind == "gift" && Draft.Gift is null ? "hint.choose-gift" :
        !Draft.CanExecute ? "failure.conditions" : Draft.Kind switch
        {
            "request" => "hint.decide-request-accept",
            "return" => "hint.decide-return-accept",
            _ => "hint.execute-" + Draft.Kind
        });
    private string Ability(int? id, bool leadership = false) => Draft.View.Officers.SingleOrDefault(o => o.Id == id) is {} person ?
        (leadership ? person.Abilities.Leadership : person.Abilities.Intelligence).ToString() : "";
    private string Relation(int? id) => id is int force ? new AdministrativeCatalog(Draft.View,Texts).Cell(InformationCategory.Forces,force,"relation").Text : "";
    private void Changed() { CloseChild(); SelectionChanged(); }
    private void BuildActorRoster(Vector2 at, int actorY)
    {
        OfficerCardData Card(int id)
        {
            var officer = Draft.View.Officers.Single(person => person.Id == id);
            return new(Texts.Resolve(officer.NameKey), $"catalog-person-{id}", officer.Abilities);
        }
        var roster = new OfficerRosterPanel
        {
            Service = Service, Textures = Textures, Position = at + new Vector2(104,actorY),
            VisibleRows = 5, ShowPagination = true, PortraitFollowsPage = false,
            Columns = [new(CommandText.Resolve(Texts,"label.advice"),80), new(CommandText.Resolve(Texts,"label.officer"),112),
                new(CommandText.Resolve(Texts,Draft.Kind == "alienate" ? "label.intelligence" : "label.war"),64),
                new(CommandText.Resolve(Texts,"label.arrival"),96)]
        };
        roster.SetEntries(Draft.Members.Select(id =>
        {
            var card = Card(id);
            int ability = Draft.Kind == "alienate" ? card.Abilities.Intelligence : card.Abilities.War;
            string arrival = Draft.ArrivalDaysForActor(id) is long days ? CommandText.Resolve(Texts,"value.days",days) : "";
            return new OfficerRosterEntry(card,
                [MissionDraft.AdviceSymbol(Draft.ActorAdvice(id)?.Opinion ?? AdviserOpinion.Unavailable),card.Name,ability.ToString(),arrival]);
        }));
        Body.AddChild(roster);
        if (Draft.ActorId is int representative && Draft.ActorAdvice(representative) is
            { Opinion: AdviserOpinion.Favorable or AdviserOpinion.Unfavorable })
            Label($"{CommandText.Resolve(Texts,"label.advice")}\n○ {Draft.FavorableMemberCount}/{Draft.Members.Length}",
                at + new Vector2(0,actorY+48),new(104,56));
    }
    private void SelectActor()
    {
        if (!Draft.SupportsMultipleActors)
        {
            Select(InformationCategory.Officers, Draft.Actors, Draft.ActorId, id => { Draft.SetActor(id); Changed(); });
            return;
        }
        ReplaceChild(new CatalogView
        {
            Title = CommandText.Resolve(Texts,"select.officer"), HintText = Texts.Resolve(CommandMenuSkin.OfficerSelectionHintKey),
            CloseTitle = CommandText.Resolve(Texts,"action.cancel"), Service = Service, Textures = Textures,
            Pages = MissionOfficerCatalog.Pages(Draft,Texts), ReadRows = page => MissionOfficerCatalog.Read(Draft,Texts,page),
            Portrait = id => $"catalog-person-{id}", InitialCurrentId = Draft.ActorId,
            Selection = new(Draft.Actors,Draft.Members,Draft.Actors.Length), CanConfirmSelection = Draft.CanSelectMembers,
            Activated = id => { if (Draft.SetMembers([id])) Changed(); },
            ConfirmSelection = ids => { if (Draft.SetMembers(ids)) Changed(); }, Closed = CloseChild
        });
    }
    private void SelectTarget(bool secondary)
    {
        var kind = secondary ? Draft.SecondaryKind : Draft.TargetKind;
        var ids = secondary ? Draft.SecondaryTargets : Draft.Targets;
        int? current = secondary ? Draft.SecondaryId : Draft.TargetId;
        void Selected(int id) { Draft.SetTarget(id,secondary); Changed(); }
        if (kind == MissionTargetKind.Officer)
        { Select(InformationCategory.Officers,ids,current,Selected,officerTargets:true); return; }
        if (kind == MissionTargetKind.Force)
        {
            var forces = new AdministrativeCatalog(Draft.View, Texts);
            var targets = new MissionTargetCatalog(Draft, Texts, AdministrativeCatalog.Pages(InformationCategory.Forces),
                page => forces.Read(InformationCategory.Forces, page).Rows.Where(row => ids.Contains(row.Key.Id))
                    .Select(row => new CatalogRow(row.Key.Id, row.Cells.ToArray())).ToArray(), secondary);
            SelectAdministrative(Session,Draft.View,InformationCategory.Forces,ids,CommandText.Resolve(Texts, "select.force"),Selected,
                current:current,pages:targets.Pages,readRows:targets.Read);
            return;
        }
        if (ids.IsEmpty) { Notice(CommandText.Resolve(Texts, "failure.no-target")); return; }
        var category = kind == MissionTargetKind.Unit ? InformationCategory.Units : InformationCategory.Regions;
        var facilities = kind == MissionTargetKind.Settlement ? new CommandFacilityCatalog(Draft.View,Texts,Draft.Kind,ids,Draft.ArrivalDaysToSettlement) : null;
        var pages = kind == MissionTargetKind.Unit ? UnitCatalog.Pages : facilities!.Pages;
        string title = kind == MissionTargetKind.Unit ? CommandText.Resolve(Texts, "select.unit") : CommandText.Resolve(Texts, "select.facility");
        var query = new InformationQuery(Session,Texts);
        var catalog = new MissionTargetCatalog(Draft, Texts, pages,
            page => facilities?.Read(page) ?? query.Read(category,page).Rows.Where(r => ids.Contains(r.Key.Id))
                .Select(r => new CatalogRow(r.Key.Id,r.Cells.ToArray())).ToArray(), secondary);
        SelectMapTargets(new(Draft.View,kind == MissionTargetKind.Unit ? CommandMapTargetKind.Unit : CommandMapTargetKind.Settlement,
            ids,Draft.MapMarker(secondary), ids.Where(id => Draft.TargetOpinion(id,secondary) == AdviserOpinion.Favorable)),
            title,catalog.Pages,catalog.Read,Selected,CloseChild,current);
    }
    private void Select(InformationCategory category, IEnumerable<int> candidates, int? current, Action<int> selected, bool officerTargets = false)
    {
        var ids = candidates.ToHashSet();
        var query = new InformationQuery(Session,Texts);
        IReadOnlyList<CatalogPage> pages = category switch { InformationCategory.Officers => MissionOfficerCatalog.Pages(Draft,Texts,officerTargets),
            InformationCategory.Units => UnitCatalog.Pages, InformationCategory.Treasures => TreasureCatalog.Pages,
            _ => AdministrativeCatalog.Pages(category) };
        if (ids.Count == 0) { Notice(CommandText.Resolve(Texts, "failure.no-mission-target")); return; }
        ReplaceChild(new CatalogView { Title = CommandText.Resolve(Texts, category switch { InformationCategory.Officers => "select.officer",
                InformationCategory.Treasures => "select.treasure", InformationCategory.Units => "select.unit",
                _ => throw new InvalidOperationException("Unsupported mission selection category.") }), CloseTitle = CommandText.Resolve(Texts, "action.cancel"), Service = Service, Textures = Textures,
            HintText = category == InformationCategory.Officers && !officerTargets ? Texts.Resolve(CommandMenuSkin.OfficerSelectionHintKey) : CommandText.Resolve(Texts, "hint.object"),
            Pages = pages, ReadRows = page => category == InformationCategory.Officers ? MissionOfficerCatalog.Read(Draft,Texts,page,officerTargets) :
                query.Read(category,page).Rows.Where(r => ids.Contains(r.Key.Id)).Select(r => new CatalogRow(r.Key.Id,r.Cells.ToArray())).ToArray(),
            Portrait = category == InformationCategory.Officers ? id => $"catalog-person-{id}" : null,
            InitialCurrentId = current, Activated = selected, Closed = CloseChild });
    }
    private void BuildGift(CommandWindow window, Vector2 at)
    {
        var root = Draft.View.World.Corps.Single(c => c.OwnerId == Draft.View.PlayerForceId && c.IsRoot);
        var money = Draft.GiftAmountRange(GiftKind.Money);
        var moneyButton = window.ActionButton(CommandText.Resolve(Texts, "label.money"), "edit", new(0,216,104,40), () => Number(GiftKind.Money));
        moneyButton.Disabled = money.Maximum < money.Minimum;
        window.BindHint(moneyButton, CommandText.Resolve(Texts, moneyButton.Disabled ? "failure.money" : "hint.money"));
        var food = Draft.GiftAmountRange(GiftKind.Food);
        var foodButton = window.ActionButton(CommandText.Resolve(Texts, "label.food"), "edit", new(0,256,104,40), () => Number(GiftKind.Food));
        foodButton.Disabled = food.Maximum < food.Minimum;
        window.BindHint(foodButton, CommandText.Resolve(Texts, foodButton.Disabled ? "failure.food" : "hint.food"));
        var treasureButton = window.ActionButton(CommandText.Resolve(Texts, "label.treasure"), "edit", new(0,296,104,40), () => Select(InformationCategory.Treasures,Draft.Treasures,Draft.Gift?.TreasureId,
            id => { Draft.SetGift(new(GiftKind.Treasure,0,id)); Changed(); }));
        window.BindHint(treasureButton, Draft.Treasures.IsEmpty ? Texts.Resolve(CommandMenuSkin.ReasonKey("no-treasure")) : CommandText.Resolve(Texts, "hint.treasure"));
        Value(Amount(GiftKind.Money,root.Treasury.Money),at+new Vector2(104,216),new(120,32));
        Value(Amount(GiftKind.Food,root.Treasury.Food),at+new Vector2(104,256),new(128,32));
        Value(Draft.Gift?.TreasureId is int item ? Draft.View.Information.Treasures.Single(t => t.Id == item).Name : "",at+new Vector2(104,296),new(112,32));
        string Amount(GiftKind kind, uint available) => Draft.Gift is { } gift && gift.Kind == kind ?
            CommandText.Resolve(Texts,"value.gift-amount",gift.Amount,available) : CommandText.Resolve(Texts,"value.gift-amount-empty",available);
    }
    private void Number(GiftKind kind)
    {
        if (Draft.GiftAmountInput(kind) is not { } input)
        { Notice(kind == GiftKind.Money ? CommandText.Resolve(Texts, "failure.money") : CommandText.Resolve(Texts, "failure.food")); return; }
        ReplaceChild(new NumberInputDialog { Textures = Textures, Subject = kind == GiftKind.Money ? CommandText.Resolve(Texts, "gift.money") : CommandText.Resolve(Texts, "gift.food"),
            State = input,
            Confirmed = value => { Draft.SetGift(new(kind,value,null)); Changed(); }, Closed = CloseChild });
    }
}

/// <summary>The command target's inset frame owns the map viewport, including the empty selection state.</summary>
internal partial class CommandUnitPreview : Control
{
    public TextureScope Textures { get; init; } = null!;
    public Control? Preview { get; set; }
    public override void _Ready()
    {
        Size = new(248,216);
        MouseFilter = MouseFilterEnum.Ignore;
        if (Preview is { } preview)
        {
            // The original 248x216 slot renders a 240x208 scene at +(3,3).
            preview.Position = new(3,3);
            preview.Size = new(240,208);
            AddChild(preview);
        }
        var frame = new TextureRect { Size = Size, MouseFilter = MouseFilterEnum.Ignore };
        frame.Texture = Textures.Get("deployment-unit-preview-frame", frame);
        AddChild(frame);
    }
    public override void _Draw() => DrawTexture(Textures.Get("deployment-unit-preview-background", this), Vector2.Zero);
}

internal partial class MissionCommandFields : Control
{
    public TextureScope Textures { get; init; } = null!;
    public Rect2 Bounds { get; init; }
    public float SourceWidth { get; init; }
    public float DividerWidth { get; init; }
    public override void _Ready() => MouseFilter = MouseFilterEnum.Ignore;
    public override void _Draw()
    {
        CommandPanelArt.Strip(this,Textures,"deployment-facility",new(Bounds.Position,new(SourceWidth,32)));
        SkinPainter.Tile(this,Textures.Get("deployment-divider", this),new(Bounds.Position+new Vector2(0,40),new(DividerWidth,5)));
    }
}
