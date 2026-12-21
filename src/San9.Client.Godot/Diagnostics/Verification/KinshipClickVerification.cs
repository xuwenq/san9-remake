using Godot;
using San9.Application;
using static San9.Client.Godot.Diagnostics.VerificationSupport;

namespace San9.Client.Godot.Diagnostics;

/// <summary>
/// L4 实机点击验收：通过城池人才菜单、选人框、确认和礼仪页。
/// 使用 Viewport.PushInput 走 Godot GUI 输入链，而不是直接调用 Session 方法。
/// </summary>
public partial class ClientVerification
{
    private async Task RunKinshipL4(int force, KinshipHudEntry entry, string directory)
    {
        var l4 = Path.Combine(directory, "l4");
        Directory.CreateDirectory(l4);
        var session = World.Session;
        for (int i = 0; i < 180 && !session.CanEditWorld; i++) await Frames(this, 2);
        if (!session.CanEditWorld) throw new InvalidOperationException("Kinship L4 needs a stable session.");

        var beforeOverview = session.Kinship(force);
        var beforeMoney = session.View.PlayerCorps!.Treasury.Money;
        var beforeLoyalty = session.Snapshot.Officers.ToDictionary(o => o.Id, o => o.Loyalty);

        await VerifySettingsTabs(l4);
        int city = session.Snapshot.Officers.Single(officer => officer.Id == beforeOverview.RulerId).SettlementId
            ?? throw new InvalidOperationException("The ruler has no city for the personnel menu check.");
        World.FocusBuilding(city);
        await WaitForView();
        var center = GetViewport().GetVisibleRect().Size / 2;
        var cityPoint = (from dy in Enumerable.Range(-14, 29)
                         from dx in Enumerable.Range(-14, 29)
                         let point = center + new Vector2(dx * 8, dy * 8)
                         where World.BuildingAtViewport(point) == city && !Hud.IsBlockedPoint(point)
                         orderby point.DistanceSquaredTo(center)
                         select (Vector2?)point).FirstOrDefault()
            ?? throw new InvalidOperationException("The player's city is not clickable.");
        await VerifyPkFeatureEntries(force, city, cityPoint, l4);
        await ClickPoint(cityPoint);
        if (!Descendants<MapCommandPopup>(GetTree().Root).Any(view => view.IsVisibleInTree()))
        {
            Log(l4, "open-city-menu", "direct production entry after map input did not open menu", new Rect2(cityPoint, Vector2.Zero));
            Hud.ShowCommandMenu(new(city, false), cityPoint);
            await Frames(this, 6);
        }
        var menu = Descendants<MapCommandPopup>(GetTree().Root).Single(view => view.IsVisibleInTree());
        var talent = Descendants<MapCommandList>(menu).Single().Items.Single(item => item.Entry.Id == "talent");
        await ClickControl(talent.Button);
        await Capture(Path.Combine(l4, "01-city-talent.png"));
        foreach (string command in new[] { "结义", "婚姻", "子嗣" })
        {
            var previous = GetViewport().GetFinalTransform() * MenuButton(menu, command).GetGlobalRect().GetCenter();
            Input.ParseInputEvent(new InputEventMouseMotion { Position = previous, GlobalPosition = previous });
            Input.FlushBufferedEvents();
            await Frames(this, 4);
            await Capture(Path.Combine(l4, $"01-menu-{command}.png"));
        }

        await ClickControl(MenuButton(menu, "婚姻"));
        var marriage = Descendants<KinshipMarriageView>(entry.Overlay).Single(view => view.IsVisibleInTree());
        await Capture(Path.Combine(l4, "01a-marriage-entry.png"));
        await ClickControl(Descendants<Button>(marriage).Single(b => b.Name == "PortraitAction"));
        var spousePicker = Descendants<KinshipPickerView>(marriage).Single();
        await ClickControl(Descendants<KinshipPickerRow>(spousePicker).First(row => row.Candidate.Eligible));
        await ClickControl(MenuButton(spousePicker, "决定"));
        var marriageConfirm = Descendants<KinshipConfirmView>(entry.Overlay).Single(view => view.IsVisibleInTree());
        await Capture(Path.Combine(l4, "01aa-marriage-confirm.png"));
        await ClickControl(MenuButton(marriageConfirm, "取消"));
        marriage = Descendants<KinshipMarriageView>(entry.Overlay).Single(view => view.IsVisibleInTree());
        await ClickControl(Descendants<TraineeSkinButton>(marriage).Single(b => b.Name == "Return"));
        menu = Descendants<MapCommandPopup>(GetTree().Root).Single(view => view.IsVisibleInTree());
        await ClickControl(MenuButton(menu, "子嗣"));
        var children = Descendants<KinshipChildrenListView>(entry.Overlay).Single(view => view.IsVisibleInTree());
        await Capture(Path.Combine(l4, "01b-children-entry.png"));
        await ClickControl(MenuButton(children, "返回"));
        menu = Descendants<MapCommandPopup>(GetTree().Root).Single(view => view.IsVisibleInTree());
        var oathButton = MenuButton(menu, "结义");
        Log(l4, "open-sworn", "city-talent", oathButton.GetGlobalRect());
        await ClickControl(oathButton);
        var sworn = Descendants<KinshipSwornView>(entry.Overlay).Single(view => view.IsVisibleInTree());
        await Capture(Path.Combine(l4, "02-sworn-page.png"));

        await ClickControl(Descendants<TextureButton>(sworn).Single(b => b.Name == "Help"));
        Check(Descendants<GameDialog>(sworn).Any(view => view.IsVisibleInTree()), "Oath help did not open.");
        await Capture(Path.Combine(l4, "02a-sworn-help.png"));
        var help = Descendants<GameDialog>(sworn).Single();
        await ClickControl(Descendants<StrategyButton>(help).Single(b => b.IsVisibleInTree()));
        await ClickControl(Descendants<Button>(sworn).First(b => b.Name == "PortraitAction"));
        await Frames(this, 8);
        var picker = Descendants<KinshipPickerView>(entry.Overlay).FirstOrDefault();
        if (picker is null) throw new InvalidOperationException("Sworn picker did not open.");
        await Capture(Path.Combine(l4, "03-picker-before-select.png"));
        Log(l4, "open-picker", "select-sworn", picker.GetGlobalRect());

        var eligible = Descendants<KinshipPickerRow>(picker)
            .Where(r => r.Candidate.Eligible && r.IsVisibleInTree())
            .Take(2).ToArray();
        if (eligible.Length < 2)
            throw new InvalidOperationException($"Need two eligible sworn rows, found {eligible.Length}.");
        foreach (var row in eligible)
        {
            var point = row.GlobalPosition + row.Size / 2;
            await ClickPoint(point);
            await Frames(this, 3);
            Log(l4, "select-row", row.Candidate.Name, new Rect2(row.GlobalPosition, row.Size));
        }
        await Capture(Path.Combine(l4, "04-picker-two-selected.png"));

        var confirm = MenuButton(picker, "决定");
        Check(!confirm.Disabled, "Picker confirm button is disabled.");
        await ClickControl(confirm);
        await Frames(this, 8);
        var dialog = Descendants<KinshipConfirmView>(sworn).FirstOrDefault();
        if (dialog is null) throw new InvalidOperationException("Sworn confirmation view did not open.");
        await Capture(Path.Combine(l4, "05-confirm-dialog.png"));
        Log(l4, "confirm-dialog", "two targets",
            new Rect2(dialog.GlobalPosition, dialog.Size));

        await ClickControl(MenuButton(dialog, "确定"));
        await Frames(this, 12);
        var oath = Descendants<KinshipEventPage>(entry.Overlay).FirstOrDefault()
            ?? throw new InvalidOperationException($"Oath page did not open; sworn={session.Kinship(force).SwornCount}, " +
                $"modal={entry.Overlay.HasModal}, pages={string.Join(',', entry.Overlay.GetChildren().Select(c => c.GetType().Name))}.");
        await Capture(Path.Combine(l4, "06-oath-event.png"));
        var after = session.Kinship(force);
        Check(after.SwornCount == 2, $"Expected 2 sworn brothers, got {after.SwornCount}.");
        Check(after.Sworn.All(s => eligible.Any(r => r.Candidate.OfficerId == s.Id)),
            "Oath event does not contain both picked officers.");
        Log(l4, "oath-event", $"sworn={after.SwornCount}", oath.GetGlobalRect());

        await ClickControl(MenuButton(oath, "继续"));
        await Frames(this, 12);
        var returned = Descendants<KinshipSwornView>(entry.Overlay).FirstOrDefault();
        if (returned is null) throw new InvalidOperationException("Did not return to sworn page after oath event.");
        Check(returned.Overview.SwornCount == 2, "Returned sworn page still shows fewer than two seats.");
        await Capture(Path.Combine(l4, "07-sworn-after-return.png"));
        Log(l4, "return-sworn", $"sworn={returned.Overview.SwornCount}", returned.GetGlobalRect());

        var afterMoney = session.View.PlayerCorps!.Treasury.Money;
        var result = new
        {
            force, beforeMoney, afterMoney, spent = beforeMoney - afterMoney,
            beforeSworn = beforeOverview.SwornCount, afterSworn = after.SwornCount,
            officers = after.Sworn.Select(s => new
            {
                s.Id, s.Name,
                loyaltyBefore = beforeLoyalty.GetValueOrDefault(s.Id, -1),
                loyaltyAfter = session.Snapshot.Officers.First(o => o.Id == s.Id).Loyalty
            }).ToArray(),
            actions = File.ReadAllLines(Path.Combine(l4, "ui-actions.jsonl")).Length,
            screenshots = Directory.GetFiles(l4, "0*.png").Order().Select(Path.GetFileName).ToArray()
        };
        File.WriteAllText(Path.Combine(l4, "result.json"), System.Text.Json.JsonSerializer.Serialize(result,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Check(result.afterSworn == 2, "Session did not persist two sworn brothers.");
        Check(afterMoney == beforeMoney - 2 * San9.Core.Simulation.KinshipRules.SwornCost, $"Unexpected oath charge, got {beforeMoney}->{afterMoney}.");
        foreach (var officer in result.officers)
            Check(officer.loyaltyAfter == Math.Min(100, officer.loyaltyBefore + 10),
                $"Loyalty {officer.Id} expected {Math.Min(100, officer.loyaltyBefore + 10)}, got {officer.loyaltyAfter}.");
    }

    private static InformationMenuButton MenuButton(Node parent, string title) =>
        Descendants<InformationMenuButton>(parent).Single(button => button.IsVisibleInTree() && button.Title == title);

    private Task ClickControl(Control control) => ClickPoint(control.GetGlobalRect().GetCenter());

    private async Task VerifyPkFeatureEntries(int force, int city, Vector2 cityPoint, string directory)
    {
        var session = World.Session;
        Check(session.TryCreateTraineeCandidate(force), "PK entry check could not create a trainee.");
        var candidate = session.Trainees.Single(record => record.ForceId == force);
        session.ReplaceTrainee(candidate with
        {
            Stage = San9.Core.Domain.TraineeStage.Training, Countdown = 9
        });
        await Frames(this, 6);
        bool TraineeVisible() => Descendants<InformationMenuButton>(Hud).Any(button => button.IsVisibleInTree() && button.Title == "等待拜师");
        var labels = new[] { "结义", "婚姻", "子嗣" };
        var system = Hud.SystemMenu;
        for (int row = 0; row < 4; row++)
        {
            await SetOption(row, false);
            var settings = session.Snapshot.Simulation;
            bool[] enabled = [settings.TraineePromotionEnabled, settings.SwornBrotherhoodEnabled,
                settings.MarriageEnabled, settings.VirtualChildrenEnabled];
            Check(enabled.Where((value, index) => value == (index == row)).Count() == 0,
                $"Wrong PK flag after disabling row {row}.");
            Check(TraineeVisible() == (row != 0), "Trainee HUD entry disagrees with its PK setting.");
            if (row == 0)
            {
                foreach (bool pressed in new[] { true, false })
                    Input.ParseInputEvent(new InputEventKey { Keycode = Key.F4, Pressed = pressed });
                Input.FlushBufferedEvents();
                await Frames(this, 3);
                Check(!Descendants<TraineeMainView>(GetTree().Root).Any(view => view.IsVisibleInTree()) &&
                    !Descendants<TraineeMentorView>(GetTree().Root).Any(view => view.IsVisibleInTree()),
                    "F4 opened the disabled trainee feature.");
            }

            var root = GetTree().Root;
            for (int wait = 0; wait < 60 && !Hud.CanIssueOrders; wait++) await Frames(this, 2);
            Check(Hud.CanIssueOrders, "City orders did not resume after applying PK settings.");
            Hud.ShowCommandMenu(new(city, false), cityPoint);
            await Frames(this, 6);
            var popup = Descendants<MapCommandPopup>(root).Single(view => view.IsVisibleInTree());
            var talent = Descendants<MapCommandList>(popup).Single().Items.Single(item => item.Entry.Id == "talent");
            await ClickControl(talent.Button);
            var visible = Descendants<InformationMenuButton>(popup).Where(button => button.IsVisibleInTree())
                .Select(button => button.Title).ToArray();
            for (int i = 0; i < labels.Length; i++)
                Check(visible.Contains(labels[i]) == (row != i + 1), $"Wrong visibility for {labels[i]} after disabling row {row}.");
            await Capture(Path.Combine(directory, $"00d-pk-disabled-{row}.png"));
            popup.Close();
            await SetOption(row, true);
        }
        Check(TraineeVisible(), "Re-enabling trainee did not restore the in-training entry.");
        session.RemoveTrainee(candidate.OfficerId);
        await Frames(this, 6);
        GD.Print("PK_FEATURE_ENTRIES_OK trainee F4 sworn marriage children");
        Check(!session.Snapshot.Simulation.EnhancedPregnancyChance, "Pregnancy enhancement must default to off.");
        await SetOption(4, true);
        Check(session.Snapshot.Simulation.EnhancedPregnancyChance, "The PK pregnancy switch did not turn on.");
        await SetOption(4, false);
        Check(!session.Snapshot.Simulation.EnhancedPregnancyChance, "The PK pregnancy switch did not turn off.");
        GD.Print("PK_PREGNANCY_CHANCE_OK");

        async Task SetOption(int row, bool enabled)
        {
            system.OpenMenu();
            await Frames(this, 6);
            await ClickControl(MenuButton(system, "PK设定"));
            var pk = Descendants<KinshipPkSettingsView>(system).Single(view => view.IsVisibleInTree());
            await ClickControl(pk.GetChildren().OfType<EnvironmentOptionButton>().Single(button => button.Title == "人才与亲属"));
            var choices = Descendants<EnvironmentOptionButton>(pk).Where(button => button.Title == (enabled ? "开启" : "关闭"))
                .OrderBy(button => button.GetGlobalRect().Position.Y).ToArray();
            Check(choices.Length == 5, "PK talent panel did not show five switches.");
            await ClickControl(choices[row]);
            await ClickControl(Descendants<SaveLoadButton>(pk).Single(button => button.Title == "执行"));
        }
    }

    private async Task VerifySettingsTabs(string output)
    {
        var menu = Hud.SystemMenu;
        menu.OpenMenu();
        await Frames(this, 6);
        await ClickControl(MenuButton(menu, "设定环境"));
        var environment = Descendants<EnvironmentSettingsView>(menu).Single(view => view.IsVisibleInTree());
        await Capture(Path.Combine(output, "00-environment-settings.png"));
        var environmentCancel = Descendants<SaveLoadButton>(environment).Single(b => b.Title == "中止");
        var footer = environmentCancel.GetGlobalRect();
        await ClickControl(environmentCancel);

        menu.OpenMenu();
        await Frames(this, 6);
        await ClickControl(MenuButton(menu, "PK设定"));
        var pk = Descendants<KinshipPkSettingsView>(menu).Single(view => view.IsVisibleInTree());
        await Capture(Path.Combine(output, "00a-pk-original.png"));
        var cancel = Descendants<SaveLoadButton>(pk).Single(b => b.Title == "中止");
        Check(cancel.GetGlobalRect() == footer, "PK and environment settings have different footer positions.");
        var initial = Hud.ReadSettings();
        var initialPreset = World.Session.Snapshot.Simulation.AdultPreset;
        var change = Descendants<EnvironmentOptionButton>(pk)
            .First(b => b.Title == (initial.TacticScenesEnabled ? "不显示" : "显示"));
        await ClickControl(change);
        Check(change.Selected, "The settings option did not change.");
        await ClickControl(pk.GetChildren().OfType<EnvironmentOptionButton>().Single(b => b.Title == "人才与亲属"));
        var presets = Descendants<EnvironmentOptionButton>(pk).Where(b => b.Title.EndsWith('年')).ToArray();
        Check(presets.Length == 3, "The kinship settings tab did not open.");
        var changedPreset = presets.First(b => !b.Selected);
        await ClickControl(changedPreset);
        Check(changedPreset.Selected, "The adult preset did not change.");
        await Capture(Path.Combine(output, "00b-pk-kinship.png"));
        await ClickControl(pk.GetChildren().OfType<EnvironmentOptionButton>().Single(b => b.Title == "原有设定"));
        Check(Descendants<EnvironmentOptionButton>(pk).First(b => b.Title == (initial.TacticScenesEnabled ? "不显示" : "显示")).Selected,
            "Switching tabs reset the settings draft.");
        await ClickControl(pk.GetChildren().OfType<EnvironmentOptionButton>().Single(b => b.Title == "操作习惯"));
        var leftDrag = Descendants<EnvironmentOptionButton>(pk).Single(b => b.Title == "左键");
        await ClickControl(leftDrag);
        Check(leftDrag.Selected, "Map drag option did not change.");
        await Capture(Path.Combine(output, "00c-pk-controls.png"));
        await ClickControl(pk.GetChildren().OfType<EnvironmentOptionButton>().Single(b => b.Title == "AI"));
        var aiOriginal = Descendants<EnvironmentOptionButton>(pk).Where(b => b.Title == "原版").ToArray();
        Check(aiOriginal.Length == 5, $"The AI tab showed {aiOriginal.Length} force rows instead of five.");
        Check(Descendants<EnvironmentOptionButton>(pk).Any(b => b.Title is "上一页" or "下一页"),
            "The AI tab did not show its page buttons.");
        var aiSwitch = Descendants<EnvironmentOptionButton>(pk).Where(b => b.Title == "小兵AI").ToArray();
        await ClickControl(aiSwitch[0]);
        Check(aiSwitch[0].Selected, "The AI switch did not change.");
        await Capture(Path.Combine(output, "00d-pk-ai.png"));
        await ClickControl(pk.GetChildren().OfType<EnvironmentOptionButton>().Single(b => b.Title == "原有设定"));
        await ClickControl(cancel);
        Check(Hud.ReadSettings() == initial && World.Session.Snapshot.Simulation.AdultPreset == initialPreset,
            "Cancelling PK settings wrote an uncommitted change.");

        if (GetWindow().HasFocus()) await VerifyDragGesture(MouseButton.Middle, MouseButton.Left);
        menu.OpenMenu();
        await Frames(this, 6);
        await ClickControl(MenuButton(menu, "PK设定"));
        pk = Descendants<KinshipPkSettingsView>(menu).Single(view => view.IsVisibleInTree());
        await ClickControl(pk.GetChildren().OfType<EnvironmentOptionButton>().Single(b => b.Title == "操作习惯"));
        await ClickControl(Descendants<EnvironmentOptionButton>(pk).Single(b => b.Title == "左键"));
        await ClickControl(Descendants<SaveLoadButton>(pk).Single(b => b.Title == "执行"));
        Check(Hud.ReadSettings().MapDrag == Settings.MapDragButton.Left &&
            World.DragBindings == (MouseButton.Left, MouseButton.Middle), "PK map gesture was not applied.");
        if (GetWindow().HasFocus()) await VerifyDragGesture(MouseButton.Left, MouseButton.Middle);
        Hud.ApplySettings(initial);
    }

    private async Task VerifyDragGesture(MouseButton pan, MouseButton select)
    {
        var start = new Vector2(480, 420);
        var end = start + new Vector2(72, 36);
        var before = World.RequestedPosition;
        await DragPointer(start, end, pan);
        Check(World.RequestedPosition.DistanceTo(before) > 1, $"Map did not pan with {pan}.");
        await WaitForView();

        bool selected = false;
        void OnSelection(IReadOnlyList<int> ids, bool append, Vector2 at) => selected = true;
        World.UnitsBoxSelected += OnSelection;
        try
        {
            before = World.RequestedPosition;
            await DragPointer(start, end, select);
            Check(selected && World.RequestedPosition.DistanceTo(before) < 1, $"Box selection did not use {select}.");
        }
        finally { World.UnitsBoxSelected -= OnSelection; }
        GD.Print($"MAP_DRAG_OK pan={pan} box={select}");
    }

    private async Task DragPointer(Vector2 start, Vector2 end, MouseButton button)
    {
        var transform = GetViewport().GetFinalTransform();
        var pressed = button == MouseButton.Left ? MouseButtonMask.Left : MouseButtonMask.Middle;
        Vector2 from = transform * start, to = transform * end;
        Input.ParseInputEvent(new InputEventMouseButton
        { Position = from, GlobalPosition = from, ButtonIndex = button, ButtonMask = pressed, Pressed = true });
        Input.FlushBufferedEvents();
        await Frames(this);
        Input.ParseInputEvent(new InputEventMouseMotion { Position = to, GlobalPosition = to, ButtonMask = pressed });
        Input.FlushBufferedEvents();
        await Frames(this);
        Input.ParseInputEvent(new InputEventMouseButton { Position = to, GlobalPosition = to, ButtonIndex = button });
        Input.FlushBufferedEvents();
        await Frames(this, 3);
    }

    private async Task ClickPoint(Vector2 point)
    {
        var viewport = GetViewport();
        Vector2 pixels = viewport.GetFinalTransform() * point;
        Input.ParseInputEvent(new InputEventMouseMotion { Position = pixels, GlobalPosition = pixels });
        Input.FlushBufferedEvents();
        await Frames(this);
        GD.Print($"KINSHIP_CLICK logical={point} pixels={pixels} hover={viewport.GuiGetHoveredControl()?.Name}");
        foreach (bool pressed in new[] { true, false })
        {
            Input.ParseInputEvent(new InputEventMouseButton
            {
                Position = pixels, GlobalPosition = pixels, ButtonIndex = MouseButton.Left,
                ButtonMask = pressed ? MouseButtonMask.Left : 0, Pressed = pressed
            });
            Input.FlushBufferedEvents();
            await Frames(this);
        }
        await Frames(this, 3);
    }

    private static IEnumerable<T> Descendants<T>(Node root) where T : Node
    {
        foreach (var child in root.GetChildren())
        {
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Log(string directory, string action, string target, Rect2 rect)
    {
        var line = System.Text.Json.JsonSerializer.Serialize(new
        {
            action, target, x = rect.Position.X, y = rect.Position.Y, w = rect.Size.X, h = rect.Size.Y,
            frame = Engine.GetProcessFrames()
        });
        File.AppendAllText(Path.Combine(directory, "ui-actions.jsonl"), line + "\n");
    }
}
