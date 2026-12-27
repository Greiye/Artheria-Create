// Builder UI: top bar + bottom dock mirroring the online sandbox layout
// (Build/Edit/Furnish tabs, Structure/Blocks/Parkour groups, material
// swatches, height, thickness). Terrain/Power/Generate tabs are present
// but disabled — slice 3. Panels are dark + semi-transparent.
using System;
using System.Collections.Generic;
using System.Linq;
using ArtheriaCreate.Core;
using Godot;

namespace ArtheriaCreate.Demo;

public partial class Main
{
    private Label _costLabel = null!;
    private Label _perfLabel = null!;
    private Label _hintLabel = null!;
    private Button _undoBtn = null!;
    private Button _redoBtn = null!;
    private GridContainer _toolGrid = null!;
    private HBoxContainer _groupRow = null!;
    private PanelContainer _exportPanel = null!;
    private LineEdit _exportName = null!;
    private OptionButton _exportFront = null!;
    private OptionButton _exportDistrict = null!;
    private FileDialog _saveDialog = null!;
    private FileDialog _loadDialog = null!;
    private FileDialog _exportDialog = null!;
    private ExportTarget _exportTarget;

    private string _tab = "Build";
    private string _group = "Structure";
    private readonly List<(Button btn, string id)> _tabBtns = new();
    private readonly List<(Button btn, string id)> _groupBtns = new();
    private readonly List<(Button btn, string id)> _toolBtns = new();
    private readonly List<(Button btn, string id)> _matBtns = new();
    private readonly List<(Button btn, int id)> _heightBtns = new();
    private readonly List<(Button btn, bool id)> _thickBtns = new();

    private static readonly Color PanelCol = new(0.07f, 0.09f, 0.10f, 0.90f);
    private static readonly Color BtnCol = new(0.14f, 0.17f, 0.18f, 0.95f);
    private static readonly Color Accent = new(0.16f, 0.75f, 0.72f);

    private static StyleBoxFlat Box(Color bg, int border = 0) => new()
    {
        BgColor = bg,
        BorderColor = Accent,
        BorderWidthLeft = border, BorderWidthRight = border,
        BorderWidthTop = border, BorderWidthBottom = border,
        CornerRadiusTopLeft = 6, CornerRadiusTopRight = 6,
        CornerRadiusBottomLeft = 6, CornerRadiusBottomRight = 6,
        ContentMarginLeft = 10, ContentMarginRight = 10,
        ContentMarginTop = 6, ContentMarginBottom = 6,
    };

    private Button MakeBtn(string text, Action onPress, string tooltip = "")
    {
        var b = new Button { Text = text, TooltipText = tooltip };
        b.AddThemeStyleboxOverride("normal", Box(BtnCol));
        b.AddThemeStyleboxOverride("hover", Box(new Color(0.20f, 0.24f, 0.25f, 0.95f)));
        b.AddThemeStyleboxOverride("pressed", Box(new Color(0.10f, 0.35f, 0.34f, 0.95f), 1));
        b.AddThemeStyleboxOverride("disabled", Box(new Color(0.10f, 0.11f, 0.12f, 0.7f)));
        b.AddThemeColorOverride("font_color", Colors.White);
        b.AddThemeColorOverride("font_disabled_color", new Color(0.5f, 0.52f, 0.55f));
        b.Pressed += onPress;
        return b;
    }

    private static Label MakeLabel(string text, int size = 14)
    {
        var l = new Label { Text = text };
        l.AddThemeColorOverride("font_color", Colors.White);
        l.AddThemeFontSizeOverride("font_size", size);
        return l;
    }

    private void BuildUi()
    {
        var layer = new CanvasLayer();
        AddChild(layer);

        // ---- top-left: undo/redo/toggles/scenes ----
        var topLeft = new HBoxContainer { Position = new Vector2(10, 10) };
        topLeft.AddThemeConstantOverride("separation", 6);
        layer.AddChild(topLeft);
        _undoBtn = MakeBtn("Undo", DoUndo, "Ctrl+Z");
        _redoBtn = MakeBtn("Redo", DoRedo, "Ctrl+Y");
        topLeft.AddChild(_undoBtn);
        topLeft.AddChild(_redoBtn);
        var wallsBtn = MakeBtn("Walls down", () =>
        {
            _wallsDown = !_wallsDown;
            _renderer.RebuildAll(_world, HideCut());
            RefreshStats();
        }, "Hide roofs and upper walls");
        wallsBtn.ToggleMode = true;
        topLeft.AddChild(wallsBtn);
        var texBtn = MakeBtn("Textures", () =>
        {
            _textures = !_textures;
            _renderer.SetAtlasOn(_textures);
        }, "Delta atlas on/off (flat colour fallback)");
        texBtn.ToggleMode = true;
        texBtn.ButtonPressed = true;
        topLeft.AddChild(texBtn);
        topLeft.AddChild(MakeBtn("New", LoadEmpty));
        topLeft.AddChild(MakeBtn("Seed", LoadSeed, "Key 0"));
        topLeft.AddChild(MakeBtn("Yard", () => LoadBuilding(Fixtures[0]), "Key 1"));
        topLeft.AddChild(MakeBtn("Tavern", () => LoadBuilding(Fixtures[1]), "Key 2"));

        // ---- top-right: cost / save / load / export ----
        var topRight = new HBoxContainer();
        topRight.SetAnchorsPreset(Control.LayoutPreset.TopRight);
        topRight.GrowHorizontal = Control.GrowDirection.Begin;
        topRight.Position = new Vector2(-10, 10);
        topRight.AddThemeConstantOverride("separation", 6);
        layer.AddChild(topRight);
        _costLabel = MakeLabel("Cost 0");
        topRight.AddChild(_costLabel);
        topRight.AddChild(MakeBtn("Save", () => _saveDialog.PopupCentered(new Vector2I(800, 520))));
        topRight.AddChild(MakeBtn("Load", () => _loadDialog.PopupCentered(new Vector2I(800, 520))));
        topRight.AddChild(MakeBtn("Export building", ShowExport));

        _perfLabel = MakeLabel("", 12);
        _perfLabel.SetAnchorsPreset(Control.LayoutPreset.CenterTop);
        _perfLabel.Position = new Vector2(-260, 50);
        _perfLabel.Size = new Vector2(520, 20);
        _perfLabel.HorizontalAlignment = HorizontalAlignment.Center;
        layer.AddChild(_perfLabel);

        // ---- bottom dock ----
        var dock = new PanelContainer();
        dock.SetAnchorsPreset(Control.LayoutPreset.BottomWide);
        dock.OffsetTop = -192;
        dock.AddThemeStyleboxOverride("panel", Box(PanelCol));
        layer.AddChild(dock);
        var margin = new MarginContainer();
        margin.AddThemeConstantOverride("margin_left", 12);
        margin.AddThemeConstantOverride("margin_right", 12);
        margin.AddThemeConstantOverride("margin_top", 8);
        margin.AddThemeConstantOverride("margin_bottom", 8);
        dock.AddChild(margin);
        var dockRow = new HBoxContainer();
        dockRow.AddThemeConstantOverride("separation", 18);
        margin.AddChild(dockRow);

        var left = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        left.AddThemeConstantOverride("separation", 6);
        dockRow.AddChild(left);

        var tabRow = new HBoxContainer();
        tabRow.AddThemeConstantOverride("separation", 6);
        left.AddChild(tabRow);
        foreach (string tab in new[] { "Build", "Edit", "Furnish", "Terrain", "Power", "Generate" })
        {
            string t = tab;
            var b = MakeBtn(t, () => { _tab = t; RebuildTools(); RefreshButtonStates(); });
            if (t is "Terrain" or "Power" or "Generate")
            {
                b.Disabled = true;
                b.TooltipText = "Slice 3";
            }
            _tabBtns.Add((b, t));
            tabRow.AddChild(b);
        }

        _groupRow = new HBoxContainer();
        _groupRow.AddThemeConstantOverride("separation", 6);
        left.AddChild(_groupRow);
        foreach (string group in new[] { "Structure", "Blocks", "Parkour" })
        {
            string g = group;
            var b = MakeBtn(g, () => { _group = g; RebuildTools(); RefreshButtonStates(); });
            _groupBtns.Add((b, g));
            _groupRow.AddChild(b);
        }

        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        left.AddChild(scroll);
        _toolGrid = new GridContainer { Columns = 7 };
        _toolGrid.AddThemeConstantOverride("h_separation", 6);
        _toolGrid.AddThemeConstantOverride("v_separation", 6);
        scroll.AddChild(_toolGrid);

        // ---- right side: material / height / thickness / hint ----
        var right = new VBoxContainer { CustomMinimumSize = new Vector2(320, 0) };
        right.AddThemeConstantOverride("separation", 6);
        dockRow.AddChild(right);
        right.AddChild(MakeLabel("Material"));
        var swatches = new HBoxContainer();
        swatches.AddThemeConstantOverride("separation", 5);
        right.AddChild(swatches);
        foreach (string mat in Catalog.MaterialOrder)
        {
            string m = mat;
            var b = new Button
            {
                CustomMinimumSize = new Vector2(34, 30),
                TooltipText = Catalog.Materials[m].Name,
            };
            b.Pressed += () => { _mat = m; _ghostSig = ""; RefreshButtonStates(); };
            _matBtns.Add((b, m));
            swatches.AddChild(b);
        }
        var heightRow = new HBoxContainer();
        heightRow.AddThemeConstantOverride("separation", 5);
        heightRow.AddChild(MakeLabel("Height"));
        for (int h = 1; h <= 4; h++)
        {
            int hh = h;
            var b = MakeBtn($"{hh} m", () =>
            {
                _heightM = hh; _ghostSig = ""; RefreshButtonStates();
            });
            _heightBtns.Add((b, hh));
            heightRow.AddChild(b);
        }
        right.AddChild(heightRow);
        var thickRow = new HBoxContainer();
        thickRow.AddThemeConstantOverride("separation", 5);
        thickRow.AddChild(MakeLabel("Thickness"));
        foreach (var (label, thin) in new[] { ("Thin 0.15 m", true), ("Block 0.5 m", false) })
        {
            bool t = thin;
            var b = MakeBtn(label, () =>
            {
                _thin = t; _ghostSig = ""; RefreshButtonStates();
            });
            _thickBtns.Add((b, t));
            thickRow.AddChild(b);
        }
        right.AddChild(thickRow);
        _hintLabel = MakeLabel("Drag between grid points to draw a wall. R rotates.", 12);
        _hintLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        right.AddChild(_hintLabel);

        BuildExportPanel(layer);
        BuildDialogs(layer);
        RebuildTools();
        RefreshButtonStates();
    }

    private IEnumerable<(ToolKind kind, string id, string label, string hint)> ToolDefs()
    {
        if (_tab == "Build" && _group == "Structure")
        {
            yield return (ToolKind.Room, "room", "Room", "Drag a rectangle: perimeter walls + floor.");
            yield return (ToolKind.Wall, "wall", "Wall", "Drag between grid points to draw a wall.");
            yield return (ToolKind.Piece, "floor", "Floor 2x2", "Click to place. R rotates.");
            yield return (ToolKind.Piece, "floorS", "Floor 1x1", "Click to place. R rotates.");
            yield return (ToolKind.Piece, "wall", "Wall 2x2", "Click to place. R rotates.");
            yield return (ToolKind.Piece, "halfWall", "Half wall", "Click to place. R rotates.");
            yield return (ToolKind.Piece, "beam", "Beam 2m", "Click to place. R rotates.");
            yield return (ToolKind.Piece, "pole", "Pole 2m", "Click to place.");
            yield return (ToolKind.Piece, "poleS", "Pole 1m", "Click to place.");
            yield return (ToolKind.Piece, "roof26", "Roof 26", "Click to place. R rotates.");
            yield return (ToolKind.Piece, "roof45", "Roof 45", "Click to place. R rotates.");
            yield return (ToolKind.Piece, "stairs", "Stairs", "Click to place. R rotates.");
        }
        else if (_tab == "Build" && _group == "Blocks")
        {
            foreach (var (id, def) in BuilderCatalog.Stamps.Where(s => s.Value.Group == "blocks"))
                yield return (ToolKind.Stamp, id, def.Name, "Click to stamp blocks. R rotates.");
        }
        else if (_tab == "Build" && _group == "Parkour")
        {
            foreach (var (id, def) in BuilderCatalog.Stamps.Where(s => s.Value.Group == "parkour"))
                yield return (ToolKind.Stamp, id, def.Name, "Parkour obstacle stamp. R rotates.");
            foreach (string id in new[]
                     { "balanceBeam", "bar", "pipe", "climbPole", "handhold", "log", "roundTower", "zipLine" })
                yield return (ToolKind.Piece, id, Catalog.Pieces[id].Name, "Click to place. R rotates.");
        }
        else if (_tab == "Edit")
        {
            yield return (ToolKind.Paint, "paint", "Paint", "Click a block/wall to paint it the material colour.");
            yield return (ToolKind.Replace, "replace", "Replace", "Click to change a node's material.");
            yield return (ToolKind.Carve, "carve", "Carve", "Click to remove. Unsupported structure collapses.");
        }
        else if (_tab == "Furnish")
        {
            foreach (var (id, def) in BuilderCatalog.Decor)
                yield return (ToolKind.Decor, id, def.Name, "Click to place furniture. R rotates.");
        }
    }

    private void RebuildTools()
    {
        foreach (var child in _toolGrid.GetChildren()) child.QueueFree();
        _toolBtns.Clear();
        _groupRow.Visible = _tab == "Build";
        foreach (var (kind, id, label, hint) in ToolDefs())
        {
            var k = kind; string i = id, h = hint;
            var b = MakeBtn(label, () =>
            {
                _tool = k; _toolId = i; _ghostSig = "";
                _hintLabel.Text = h;
                RefreshButtonStates();
            });
            b.CustomMinimumSize = new Vector2(104, 36);
            _toolBtns.Add((b, $"{kind}:{id}"));
            _toolGrid.AddChild(b);
        }
    }

    private void RefreshButtonStates()
    {
        void Mark(List<(Button btn, string id)> list, string current)
        {
            foreach (var (btn, id) in list)
                btn.AddThemeStyleboxOverride("normal",
                    Box(id == current ? new Color(0.10f, 0.35f, 0.34f, 0.95f) : BtnCol,
                        id == current ? 1 : 0));
        }
        Mark(_tabBtns, _tab);
        Mark(_groupBtns, _group);
        Mark(_toolBtns, $"{_tool}:{_toolId}");
        foreach (var (btn, id) in _matBtns)
        {
            var col = Color.FromHtml(Catalog.Materials[id].Color);
            btn.AddThemeStyleboxOverride("normal", Box(col, id == _mat ? 3 : 0));
            btn.AddThemeStyleboxOverride("hover", Box(col, 1));
        }
        foreach (var (btn, id) in _heightBtns)
            btn.AddThemeStyleboxOverride("normal",
                Box(id == _heightM ? new Color(0.10f, 0.35f, 0.34f, 0.95f) : BtnCol,
                    id == _heightM ? 1 : 0));
        foreach (var (btn, id) in _thickBtns)
            btn.AddThemeStyleboxOverride("normal",
                Box(id == _thin ? new Color(0.10f, 0.35f, 0.34f, 0.95f) : BtnCol,
                    id == _thin ? 1 : 0));
    }

    private void RefreshStats()
    {
        if (_costLabel is null) return;
        _costLabel.Text = $"{_data.Name}   Cost {BuilderOps.Cost(_world):N0}";
        _perfLabel.Text =
            $"chunks {_renderer.ChunkCount} · tris {_renderer.Triangles:N0} · " +
            $"rebuild {_renderer.LastRebuildMs:F1} ms · cells {_world.Cells.Count:N0} " +
            $"walls {_world.Walls.Count:N0} pieces {_world.Pieces.Count} decor {_world.Decor.Count}";
        _undoBtn.Disabled = !_world.CanUndo;
        _redoBtn.Disabled = !_world.CanRedo;
    }

    // ---------- save / load / export ----------
    private void BuildDialogs(CanvasLayer layer)
    {
        _saveDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.SaveFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Filters = new[] { "*.json ; Build-world save" },
            CurrentFile = "building.build-world.json",
        };
        _saveDialog.FileSelected += path =>
        {
            System.IO.File.WriteAllText(path,
                _world.Serialize().ToJsonString(
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            _hintLabel.Text = $"Saved {path}";
        };
        layer.AddChild(_saveDialog);

        _loadDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Filters = new[] { "*.json ; Building file / save" },
        };
        _loadDialog.FileSelected += path =>
        {
            try { LoadBuilding(path); }
            catch (Exception ex) { _hintLabel.Text = $"Load failed: {ex.Message}"; }
        };
        layer.AddChild(_loadDialog);

        _exportDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.SaveFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Filters = new[] { "*.building.json ; Building file" },
        };
        _exportDialog.FileSelected += path =>
        {
            try
            {
                _data.Name = _exportName.Text;
                _data.Front = BuildingExport.Fronts[_exportFront.Selected];
                _data.Districts = _exportDistrict.Selected == 0
                    ? null
                    : new List<string> { BuildingExport.Districts[_exportDistrict.Selected - 1] };
                _data.Vines ??= 1;
                System.IO.File.WriteAllText(path,
                    BuildingExport.ExportJson(_data, _exportTarget));
                _hintLabel.Text = $"Exported for {_exportTarget}: {path}";
                _exportPanel.Visible = false;
            }
            catch (Exception ex) { _hintLabel.Text = $"Export failed: {ex.Message}"; }
        };
        layer.AddChild(_exportDialog);
    }

    private void BuildExportPanel(CanvasLayer layer)
    {
        var center = new CenterContainer();
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        center.Visible = false;
        layer.AddChild(center);
        _exportPanel = new PanelContainer();
        _exportPanel.AddThemeStyleboxOverride("panel", Box(PanelCol, 1));
        center.AddChild(_exportPanel);
        // Show/hide via the wrapper so it centres.
        _exportPanel.SetMeta("wrapper", center);

        var vbox = new VBoxContainer { CustomMinimumSize = new Vector2(360, 0) };
        vbox.AddThemeConstantOverride("separation", 8);
        _exportPanel.AddChild(vbox);
        vbox.AddChild(MakeLabel("Export building", 18));
        vbox.AddChild(MakeLabel("Name"));
        _exportName = new LineEdit { Text = _data.Name };
        vbox.AddChild(_exportName);
        vbox.AddChild(MakeLabel("Front (door side)"));
        _exportFront = new OptionButton();
        foreach (string f in BuildingExport.Fronts) _exportFront.AddItem(f);
        vbox.AddChild(_exportFront);
        vbox.AddChild(MakeLabel("District (Iron Sparrow)"));
        _exportDistrict = new OptionButton();
        _exportDistrict.AddItem("anywhere");
        foreach (string d in BuildingExport.Districts) _exportDistrict.AddItem(d);
        vbox.AddChild(_exportDistrict);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        row.AddChild(MakeBtn("Export: Delver", () => StartExport(ExportTarget.Delver)));
        row.AddChild(MakeBtn("Export: Iron Sparrow", () => StartExport(ExportTarget.IronSparrow)));
        row.AddChild(MakeBtn("Close", () => SetExportVisible(false)));
        vbox.AddChild(row);
    }

    private void SetExportVisible(bool visible)
    {
        if (_exportPanel.GetMeta("wrapper").AsGodotObject() is Control wrapper)
            wrapper.Visible = visible;
    }

    private void ShowExport()
    {
        _exportName.Text = _data.Name;
        int front = Array.IndexOf(BuildingExport.Fronts, _data.Front);
        _exportFront.Selected = Math.Max(0, front);
        SetExportVisible(true);
    }

    private void StartExport(ExportTarget target)
    {
        _exportTarget = target;
        _exportDialog.CurrentFile = BuildingExport.BuildingFileName(
            string.IsNullOrWhiteSpace(_exportName.Text) ? "building" : _exportName.Text);
        _exportDialog.PopupCentered(new Vector2I(800, 520));
    }
}
