using Godot;
using San9.Application.Presentation;
using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Client.Godot;

/// <summary>Owns map highlights, information cards and region feedback as one presentation.</summary>
public sealed class MapHoverPresenter(MapWorld world, TextCatalog texts, MapHoverCard card,
    IReadOnlyList<Label> regionLabels, Label regionName, Label cityName)
{
    private MapObjectTarget? _information;
    private StrategySnapshot? _view;
    private MapInformationContext _context;
    private MapCell? _regionCell;
    private StrategySnapshot? _regionView;
    private object? _regionPackage;
    public bool RegionVisible { get; private set; }

    public void Clear()
    {
        world.HoverObject(null);
        card.ShowInfo(null, Vector2.Zero);
        _information = null;
        _view = null;
        _regionCell = null; _regionView = null; _regionPackage = null;
        SetRegionVisible(false);
    }

    public void Apply(MapHoverFeedback feedback, StrategySnapshot view, MapInformationContext context, Vector2 anchor)
    {
        world.HoverObject(feedback.Highlight);
        if (_information != feedback.Information || !ReferenceEquals(_view, view) || _context != context)
        {
            if (_information != feedback.Information) card.ShowInfo(null, anchor);
            _information = feedback.Information;
            _view = view;
            _context = context;
            card.ShowInfo(feedback.Information is { } target
                ? target.IsUnit ? UnitMapInteraction.Hover(view, texts, target.Id, context)
                    : MapHoverInfo.Resolve(view, texts, target.Id, context)
                : null, anchor);
        }
        if (feedback.Region is { } cell && world.Package is { } package)
        {
            if (_regionCell != cell || !ReferenceEquals(_regionView, view) || !ReferenceEquals(_regionPackage, package))
            {
                var info = RegionHoverInfo.Resolve(package, cell, view, texts);
                regionName.Text = info.Region;
                cityName.Text = info.City;
                _regionCell = cell; _regionView = view; _regionPackage = package;
            }
            SetRegionVisible(true);
        }
        else
        {
            _regionCell = null; _regionView = null; _regionPackage = null;
            SetRegionVisible(false);
        }
    }

    private void SetRegionVisible(bool visible)
    {
        if (RegionVisible == visible) return;
        RegionVisible = visible;
        foreach (var label in regionLabels) label.Visible = visible;
    }
}
