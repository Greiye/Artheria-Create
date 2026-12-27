// Artheria Create slice 2 — the Godot builder.
// Sims-style orbit camera, bottom-dock tools mirroring the online sandbox,
// ghost preview, dirty-chunk rendering (see ChunkRenderer/MeshBuilder).
// Keys: 0 seed plot, 1 parkour yard, 2 tavern, R rotate, Ctrl+Z/Y undo/redo,
// WASD pan, Q/E rotate camera, right/middle drag orbit, wheel zoom.
// Capture/bench: -- --capture=<png> --scene=seed|yard|tavern [--demo-edit]
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using ArtheriaCreate.Core;
using Godot;

namespace ArtheriaCreate.Demo;

public partial class Main : Node3D
{
    private enum ToolKind { Wall, Room, Piece, Stamp, Decor, Paint, Carve, Replace }

    private Camera3D _camera = null!;
    private ChunkRenderer _renderer = null!;
    private BuildWorld _world = new();
    private BuildingFileData _data = new() { Name = "Seed house" };

    private Vector3 _target = new(0, 1, 0);
    private float _yaw = 0.7f, _pitch = 0.62f, _dist = 26f;
    private bool _orbiting;

    private ToolKind _tool = ToolKind.Wall;
    private string _toolId = "wall";
    private string _mat = "plaster";
    private int _heightM = 3;
    private bool _thin = true;
    private int _yawSteps;
    private bool _wallsDown;
    private bool _textures = true;

    private bool _dragging;
    private (int x, int z) _dragStart;
    private int _dragBaseY;
    private string _ghostSig = "";
    private List<(Vector3 min, Vector3 max, NodeKey? key, int decorId)> _hitBoxes = new();

    private string? _capturePath;
    private int _captureFrames = -1;
    private double _frameMsAccum;
    private long _lastTick;

    private static readonly string[] Fixtures =
        { "res://tests/fixtures/parkour-yard.building.json", "res://tests/fixtures/tavern.building.json" };

    public override void _Ready()
    {
        var sun = new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-50, -35, 0),
            ShadowEnabled = true,
            DirectionalShadowMaxDistance = 220,
        };
        AddChild(sun);
        AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color,
                BackgroundColor = new Color(0.62f, 0.72f, 0.8f),
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color(0.55f, 0.58f, 0.62f),
                AmbientLightEnergy = 0.75f,
                TonemapMode = Godot.Environment.ToneMapper.Linear,
            },
        });
        AddChild(MakeGround());
        AddChild(MakeTrees());
        _renderer = new ChunkRenderer();
        AddChild(_renderer);
        _camera = new Camera3D { Fov = 55, Far = 600 };
        AddChild(_camera);
        BuildUi();

        string scene = "seed";
        bool demoEdit = false;
        string? buildingArg = null;
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            if (arg.StartsWith("--capture=")) _capturePath = arg["--capture=".Length..];
            else if (arg.StartsWith("--scene=")) scene = arg["--scene=".Length..];
            else if (arg == "--demo-edit") demoEdit = true;
            else if (arg.StartsWith("--building=")) buildingArg = arg["--building=".Length..];
        }
        if (buildingArg is not null) LoadBuilding(buildingArg);
        else if (scene == "tavern") LoadBuilding(Fixtures[1]);
        else if (scene == "yard") LoadBuilding(Fixtures[0]);
        else LoadSeed();
        if (demoEdit) DemoEdit();
        UpdateCamera();
        RefreshStats();
        if (_capturePath is not null)
        {
            _captureFrames = 36;
            _lastTick = (long)Time.GetTicksMsec();
        }
    }

    // ---------- scenes ----------
    private void LoadSeed()
    {
        _data = new BuildingFileData { Name = "Seed house", Front = "+z" };
        _world = _data.World;
        _world.Place(BuilderOps.RoomKeys(-8, -6, 8, 6, 1, 6, thin: true), "plaster");
        _world.Carve(BuilderOps.WallRunKeys(-2, 6, 2, 6, 1, 4, thin: true)); // door
        // Gables at the x ends (triangle in the z/y plane), ridge along x.
        var gable = new List<NodeKey>();
        for (int z = -6; z < 6; z++)
        {
            int h = 4 - Math.Abs(z + 1) / 2;
            for (int y = 0; y < h; y++)
            {
                gable.Add(NodeKey.Cell(-8, 7 + y, z));
                gable.Add(NodeKey.Cell(7, 7 + y, z));
            }
        }
        _world.Place(gable, "thatch");
        for (int x = -3; x <= 3; x += 2)
        {
            _world.PlacePiece("roof45", "thatch", new Vec3(x, 4.5, -2), 0);
            _world.PlacePiece("roof45", "thatch", new Vec3(x, 4.5, 2), Math.PI);
            _world.PlacePiece("floor", "thatch", new Vec3(x, 5.45, 0), 0); // ridge cap
        }
        _world.PlaceDecor(BuilderOps.DecorJson("table", new Vec3(-1.5, 0.5, 0), 0));
        _world.PlaceDecor(BuilderOps.DecorJson("chair", new Vec3(-1.5, 0.5, 1.25), Math.PI));
        _world.PlaceDecor(BuilderOps.DecorJson("hearth", new Vec3(-3, 0.5, -2), 0));
        _world.PlaceDecor(BuilderOps.DecorJson("bed", new Vec3(2.5, 0.5, -1.5), 0));
        _world.PlaceDecor(BuilderOps.DecorJson("barrel", new Vec3(3.25, 0.5, 2.25), 0));
        _world.PlaceDecor(BuilderOps.DecorJson("bookshelf", new Vec3(0.5, 0.5, -2.75), 0));
        _target = new Vector3(0, 1.2f, 0);
        _dist = 24f;
        AfterLoad();
    }

    private void LoadBuilding(string path)
    {
        string json = path.StartsWith("res://")
            ? FileAccess.GetFileAsString(path)
            : System.IO.File.ReadAllText(path);
        _data = BuildingExport.Parse(json);
        _world = _data.World;
        var bounds = WorldBounds();
        _target = bounds.GetCenter();
        _dist = Mathf.Max(14f, bounds.Size.Length() * 0.85f);
        AfterLoad();
    }

    private void LoadEmpty()
    {
        _data = new BuildingFileData { Name = "Untitled" };
        _world = _data.World;
        _target = new Vector3(0, 1, 0);
        _dist = 24f;
        AfterLoad();
    }

    private void AfterLoad()
    {
        _renderer.RebuildAll(_world, HideCut());
        RebuildHitBoxes();
        _renderer.ClearGhost();
        _ghostSig = "";
        UpdateCamera();
        RefreshStats();
    }

    private double? HideCut() => _wallsDown ? 1.6 : null;

    private Aabb WorldBounds()
    {
        var bounds = new Aabb();
        bool first = true;
        foreach (var k in _world.AllNodes())
        {
            var (min, max) = k.IsPiece
                ? _world.PieceAabb(_world.Pieces[k.PieceId]) : _world.BoxOf(k);
            var a = new Aabb(V(min), V(max) - V(min));
            bounds = first ? a : bounds.Merge(a);
            first = false;
        }
        return first ? new Aabb(Vector3.Zero, Vector3.One * 8) : bounds;
    }

    private void RebuildHitBoxes()
    {
        _hitBoxes = new List<(Vector3, Vector3, NodeKey?, int)>();
        foreach (var (id, p) in _world.Pieces)
        {
            var (min, max) = _world.PieceAabb(p);
            _hitBoxes.Add((V(min), V(max), NodeKey.Piece(id), 0));
        }
        foreach (var n in _world.Decor)
            if (MeshBuilder.DecorBounds(n) is { } b && n is JsonObject d)
                _hitBoxes.Add((V(b.min), V(b.max), null, d["id"]?.GetValue<int>() ?? 0));
    }

    private void DemoEdit()
    {
        ApplyPlace(BuilderOps.WallRunKeys(12, -4, 12, 6, 0, 6, thin: true));
        _world.PlaceDecor(BuilderOps.DecorJson("table", new Vec3(7.5, 0, -1), 0));
        _renderer.RebuildChunks(_world,
            MeshBuilder.ChunksForBox(new Vec3(6, 0, 1), new Vec3(8, 2, 5)), HideCut());
        RebuildHitBoxes();
        var ghostKeys = BuilderOps.WallRunKeys(-16, 14, -8, 14, 0, 6, thin: true);
        _renderer.SetGhost(GhostBoxes(ghostKeys), BuilderOps.PlacementValid(_world, ghostKeys));
        RefreshStats();
    }

    // ---------- editing ----------
    private void DirtyFor(IEnumerable<NodeKey> keys, IEnumerable<NodeKey>? extra = null)
    {
        var chunks = new HashSet<ChunkKey>();
        void Add(NodeKey k)
        {
            Vec3 min, max;
            if (k.IsPiece && _world.Pieces.TryGetValue(k.PieceId, out var p))
                (min, max) = _world.PieceAabb(p);
            else (min, max) = _world.BoxOf(k);
            foreach (var ch in MeshBuilder.ChunksForBox(min, max)) chunks.Add(ch);
        }
        foreach (var k in keys) Add(k);
        if (extra is not null) foreach (var k in extra) Add(k);
        _renderer.RebuildChunks(_world, chunks, HideCut());
        RebuildHitBoxes();
        RefreshStats();
    }

    private void ApplyPlace(List<NodeKey> keys)
    {
        if (keys.Count == 0) return;
        DirtyFor(keys, _world.Place(keys, _mat));
    }

    private void ApplyCarve(List<NodeKey> keys)
    {
        if (keys.Count == 0) return;
        DirtyFor(keys, _world.Carve(keys));
    }

    private void DoUndo()
    {
        if (_world.Undo()) { _renderer.RebuildAll(_world, HideCut()); RebuildHitBoxes(); RefreshStats(); }
    }

    private void DoRedo()
    {
        if (_world.Redo()) { _renderer.RebuildAll(_world, HideCut()); RebuildHitBoxes(); RefreshStats(); }
    }

    // ---------- raycast ----------
    private readonly record struct Hit(bool Has, Vector3 Point, Vector3 Normal,
        NodeKey? Key, int DecorId, bool Ground);

    private Hit Raycast(Vector2 screen)
    {
        Vector3 o = _camera.ProjectRayOrigin(screen);
        Vector3 d = _camera.ProjectRayNormal(screen);
        float bestT = float.MaxValue;
        Hit best = default;
        if (d.Y < -0.0001f)
        {
            float t = -o.Y / d.Y;
            if (t > 0) { bestT = t; best = new Hit(true, o + d * t, Vector3.Up, null, 0, true); }
        }
        foreach (var (min, max, key, decorId) in _hitBoxes)
        {
            if (RayBox(o, d, min, max, out float t, out Vector3 n) && t < bestT)
            {
                bestT = t;
                best = new Hit(true, o + d * t, n, key, decorId, false);
            }
        }
        float marchTo = Math.Min(bestT, 260f);
        for (float t = 0.05f; t < marchTo; t += 0.05f)
        {
            Vector3 p = o + d * t;
            int cx = (int)Math.Floor(p.X / 0.5), cy = (int)Math.Floor(p.Y / 0.5),
                cz = (int)Math.Floor(p.Z / 0.5);
            NodeKey? hitKey = null;
            if (cy >= 0 && _world.Cells.ContainsKey(BuildWorld.K(cx, cy, cz)))
                hitKey = NodeKey.Cell(cx, cy, cz);
            else
            {
                int wz = (int)Math.Round(p.Z / 0.5), wx = (int)Math.Round(p.X / 0.5);
                double half = _world.Thin / 2 + 0.02;
                if (Math.Abs(p.Z - wz * 0.5) < half
                    && _world.Walls.ContainsKey(BuildWorld.EK(cx, cy, wz, 0)))
                    hitKey = NodeKey.Wall(cx, cy, wz, 0);
                else if (Math.Abs(p.X - wx * 0.5) < half
                    && _world.Walls.ContainsKey(BuildWorld.EK(wx, cy, cz, 1)))
                    hitKey = NodeKey.Wall(wx, cy, cz, 1);
            }
            if (hitKey is { } hk)
                return new Hit(true, p, DominantNormal(d), hk, 0, false);
        }
        return best;
    }

    private static Vector3 DominantNormal(Vector3 d)
    {
        float ax = Math.Abs(d.X), ay = Math.Abs(d.Y), az = Math.Abs(d.Z);
        if (ay >= ax && ay >= az) return d.Y < 0 ? Vector3.Up : Vector3.Down;
        if (ax >= az) return d.X < 0 ? Vector3.Right : Vector3.Left;
        return d.Z < 0 ? Vector3.Back : Vector3.Forward;
    }

    private static bool RayBox(Vector3 o, Vector3 d, Vector3 min, Vector3 max,
        out float tHit, out Vector3 normal)
    {
        tHit = 0; normal = Vector3.Up;
        float tmin = 0, tmax = float.MaxValue;
        int axis = -1; float sign = 0;
        float[] oo = { o.X, o.Y, o.Z }, dd = { d.X, d.Y, d.Z };
        float[] lo = { min.X, min.Y, min.Z }, hi = { max.X, max.Y, max.Z };
        for (int i = 0; i < 3; i++)
        {
            if (Math.Abs(dd[i]) < 1e-8f)
            {
                if (oo[i] < lo[i] || oo[i] > hi[i]) return false;
                continue;
            }
            float inv = 1f / dd[i];
            float t0 = (lo[i] - oo[i]) * inv, t1 = (hi[i] - oo[i]) * inv;
            float s = -1;
            if (t0 > t1) { (t0, t1) = (t1, t0); s = 1; }
            if (t0 > tmin) { tmin = t0; axis = i; sign = s; }
            tmax = Math.Min(tmax, t1);
            if (tmax < tmin) return false;
        }
        tHit = tmin;
        normal = axis switch
        {
            0 => new Vector3(sign, 0, 0),
            1 => new Vector3(0, sign, 0),
            _ => new Vector3(0, 0, sign),
        };
        return true;
    }

    // ---------- tool targets / ghost ----------
    private static (int x, int z) GridPoint(Vector3 p) =>
        ((int)Math.Round(p.X / 0.5), (int)Math.Round(p.Z / 0.5));

    private static (int x, int y, int z) TargetCell(Hit hit)
    {
        Vector3 p = hit.Point + hit.Normal * 0.26f;
        return ((int)Math.Floor(p.X / 0.5),
                Math.Max(0, (int)Math.Floor(p.Y / 0.5)),
                (int)Math.Floor(p.Z / 0.5));
    }

    private List<NodeKey> CurrentKeys(Hit hit)
    {
        int h = _heightM * 2;
        switch (_tool)
        {
            case ToolKind.Wall:
            case ToolKind.Room:
            {
                var end = GridPoint(hit.Point);
                var start = _dragging ? _dragStart : end;
                int baseY = _dragging ? _dragBaseY
                    : Math.Max(0, (int)Math.Round(hit.Point.Y / 0.5));
                return _tool == ToolKind.Wall
                    ? BuilderOps.WallRunKeys(start.x, start.z, end.x, end.z, baseY, h, _thin)
                    : BuilderOps.RoomKeys(start.x, start.z, end.x, end.z, baseY, h, _thin);
            }
            case ToolKind.Stamp:
            {
                var stamp = BuilderCatalog.Stamps[_toolId];
                var (tx, ty, tz) = TargetCell(hit);
                bool rot = _yawSteps % 2 == 1;
                int sx = rot ? stamp.Sz : stamp.Sx, sz = rot ? stamp.Sx : stamp.Sz;
                return BuilderOps.StampKeys(stamp, tx - sx / 2, ty, tz - sz / 2, _yawSteps);
            }
            default:
                return new List<NodeKey>();
        }
    }

    private List<(Vector3 min, Vector3 max)> GhostBoxes(IReadOnlyList<NodeKey> keys)
    {
        var boxes = new List<(Vector3, Vector3)>(keys.Count);
        foreach (var k in keys)
        {
            var (min, max) = _world.BoxOf(k);
            boxes.Add((V(min), V(max)));
        }
        return boxes;
    }

    private (Vec3 pos, double yaw) PieceTarget(Hit hit)
    {
        var def = Catalog.Pieces[_toolId];
        double x = Math.Round(hit.Point.X / 0.5) * 0.5;
        double z = Math.Round(hit.Point.Z / 0.5) * 0.5;
        double y = def.Pitch != 0
            ? hit.Point.Y + Math.Abs(Math.Sin(def.Pitch)) * def.Sz / 2
            : hit.Point.Y + def.Sy / 2;
        return (new Vec3(x, y, z), _yawSteps * Math.PI / 2);
    }

    private Vec3 DecorTarget(Hit hit) => new(
        Math.Round(hit.Point.X / 0.5) * 0.5,
        Math.Max(0, hit.Point.Y),
        Math.Round(hit.Point.Z / 0.5) * 0.5);

    private void UpdateGhost(Vector2 screen)
    {
        var hit = Raycast(screen);
        if (!hit.Has) { _renderer.ClearGhost(); _ghostSig = ""; return; }
        string sig = $"{_tool}|{_toolId}|{_mat}|{_heightM}|{_thin}|{_yawSteps}|" +
                     $"{hit.Point.X:F1},{hit.Point.Y:F1},{hit.Point.Z:F1}|{_dragging}|{_dragStart}";
        if (sig == _ghostSig) return;
        _ghostSig = sig;
        switch (_tool)
        {
            case ToolKind.Wall:
            case ToolKind.Room:
            case ToolKind.Stamp:
            {
                var keys = CurrentKeys(hit);
                _renderer.SetGhost(GhostBoxes(keys), BuilderOps.PlacementValid(_world, keys));
                break;
            }
            case ToolKind.Piece:
            {
                var (pos, yaw) = PieceTarget(hit);
                var probe = new PieceNode { DefId = _toolId, Mat = _mat, Pos = pos, Yaw = yaw };
                var (min, max) = _world.PieceAabb(probe);
                _renderer.SetGhost(
                    new List<(Vector3, Vector3)> { (V(min), V(max)) }, min.Y >= -0.01);
                break;
            }
            case ToolKind.Decor:
            {
                var json = BuilderOps.DecorJson(_toolId, DecorTarget(hit), _yawSteps * Math.PI / 2);
                var b = MeshBuilder.DecorBounds(json)!.Value;
                _renderer.SetGhost(new List<(Vector3, Vector3)> { (V(b.min), V(b.max)) }, true);
                break;
            }
            case ToolKind.Paint:
            case ToolKind.Carve:
            case ToolKind.Replace:
            {
                if (hit.Key is { } k)
                {
                    var (min, max) = k.IsPiece
                        ? _world.PieceAabb(_world.Pieces[k.PieceId]) : _world.BoxOf(k);
                    _renderer.SetGhost(new List<(Vector3, Vector3)> { (V(min), V(max)) },
                        _tool != ToolKind.Carve);
                }
                else _renderer.ClearGhost();
                break;
            }
        }
    }

    private void ClickTool(Vector2 screen, bool pressed)
    {
        var hit = Raycast(screen);
        if (!hit.Has) return;
        if (_tool is ToolKind.Wall or ToolKind.Room)
        {
            if (pressed)
            {
                _dragging = true;
                _dragStart = GridPoint(hit.Point);
                _dragBaseY = Math.Max(0, (int)Math.Round(hit.Point.Y / 0.5));
            }
            else if (_dragging)
            {
                var keys = CurrentKeys(hit);
                _dragging = false;
                ApplyPlace(keys);
            }
            _ghostSig = "";
            UpdateGhost(screen);
            return;
        }
        if (!pressed) return;
        switch (_tool)
        {
            case ToolKind.Stamp:
                ApplyPlace(CurrentKeys(hit));
                break;
            case ToolKind.Piece:
            {
                var (pos, yaw) = PieceTarget(hit);
                _world.PlacePiece(_toolId, _mat, pos, yaw);
                var def = Catalog.Pieces[_toolId];
                _renderer.RebuildChunks(_world, MeshBuilder.ChunksForBox(
                    pos - new Vec3(def.Sx, def.Sy, def.Sz),
                    pos + new Vec3(def.Sx, def.Sy, def.Sz)), HideCut());
                RebuildHitBoxes();
                RefreshStats();
                break;
            }
            case ToolKind.Decor:
            {
                var pos = DecorTarget(hit);
                _world.PlaceDecor(BuilderOps.DecorJson(_toolId, pos, _yawSteps * Math.PI / 2));
                _renderer.RebuildChunks(_world, MeshBuilder.ChunksForBox(
                    pos - new Vec3(2, 0, 2), pos + new Vec3(2, 2, 2)), HideCut());
                RebuildHitBoxes();
                RefreshStats();
                break;
            }
            case ToolKind.Paint:
                if (hit.Key is { } pk)
                {
                    _world.Paint(new[] { pk }, Catalog.Materials[_mat].Color);
                    DirtyFor(new[] { pk });
                }
                break;
            case ToolKind.Replace:
                if (hit.Key is { } rk)
                {
                    _world.ReplaceMaterial(new[] { rk }, _mat);
                    DirtyFor(new[] { rk });
                }
                break;
            case ToolKind.Carve:
                if (hit.DecorId > 0)
                {
                    _world.RemoveDecor(hit.DecorId);
                    _renderer.RebuildChunks(_world, MeshBuilder.ChunksForBox(
                        new Vec3(hit.Point.X - 2, 0, hit.Point.Z - 2),
                        new Vec3(hit.Point.X + 2, 2, hit.Point.Z + 2)), HideCut());
                    RebuildHitBoxes();
                    RefreshStats();
                }
                else if (hit.Key is { } ck) ApplyCarve(new List<NodeKey> { ck });
                break;
        }
        _ghostSig = "";
        UpdateGhost(screen);
    }

    // ---------- input / camera ----------
    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventMouseButton mb)
        {
            if (mb.ButtonIndex is MouseButton.Right or MouseButton.Middle)
                _orbiting = mb.Pressed;
            else if (mb.ButtonIndex == MouseButton.Left)
                ClickTool(mb.Position, mb.Pressed);
            else if (mb.Pressed && mb.ButtonIndex == MouseButton.WheelUp)
            { _dist = Mathf.Max(3, _dist * 0.9f); UpdateCamera(); }
            else if (mb.Pressed && mb.ButtonIndex == MouseButton.WheelDown)
            { _dist = Mathf.Min(300, _dist * 1.1f); UpdateCamera(); }
        }
        else if (e is InputEventMouseMotion mm)
        {
            if (_orbiting)
            {
                _yaw -= mm.Relative.X * 0.005f;
                _pitch = Mathf.Clamp(_pitch + mm.Relative.Y * 0.005f, 0.05f, 1.45f);
                UpdateCamera();
            }
            else UpdateGhost(mm.Position);
        }
        else if (e is InputEventKey { Pressed: true } key)
        {
            if (key.CtrlPressed && key.Keycode == Key.Z) DoUndo();
            else if (key.CtrlPressed && key.Keycode == Key.Y) DoRedo();
            else if (key.Keycode == Key.R) { _yawSteps = (_yawSteps + 1) % 4; _ghostSig = ""; }
            else if (key.Keycode == Key.Key0) LoadSeed();
            else if (key.Keycode == Key.Key1) LoadBuilding(Fixtures[0]);
            else if (key.Keycode == Key.Key2) LoadBuilding(Fixtures[1]);
            else if (key.Keycode == Key.Escape) { _dragging = false; _renderer.ClearGhost(); }
        }
    }

    public override void _Process(double delta)
    {
        Vector3 fwd = new(-Mathf.Sin(_yaw), 0, -Mathf.Cos(_yaw));
        Vector3 right = new(Mathf.Cos(_yaw), 0, -Mathf.Sin(_yaw));
        Vector3 move = Vector3.Zero;
        if (Input.IsKeyPressed(Key.W)) move += fwd;
        if (Input.IsKeyPressed(Key.S)) move -= fwd;
        if (Input.IsKeyPressed(Key.D)) move += right;
        if (Input.IsKeyPressed(Key.A)) move -= right;
        if (move != Vector3.Zero)
        {
            float speed = _dist * 0.55f * (Input.IsKeyPressed(Key.Shift) ? 2.5f : 1f);
            _target += move.Normalized() * speed * (float)delta;
            UpdateCamera();
        }
        if (Input.IsKeyPressed(Key.Q)) { _yaw += (float)delta * 1.2f; UpdateCamera(); }
        if (Input.IsKeyPressed(Key.E)) { _yaw -= (float)delta * 1.2f; UpdateCamera(); }

        if (_captureFrames > 0)
        {
            long now = (long)Time.GetTicksMsec();
            _frameMsAccum += now - _lastTick;
            _lastTick = now;
            if (--_captureFrames == 0) FinishCapture();
        }
    }

    private void FinishCapture()
    {
        double avgMs = _frameMsAccum / 36.0;
        long drawCalls = (long)Performance.GetMonitor(
            Performance.Monitor.RenderTotalDrawCallsInFrame);
        long prims = (long)Performance.GetMonitor(
            Performance.Monitor.RenderTotalPrimitivesInFrame);
        GD.Print($"PERF scene={_data.Name} chunks={_renderer.ChunkCount} " +
                 $"meshTris={_renderer.Triangles} drawCalls={drawCalls} prims={prims} " +
                 $"frameMs={avgMs:F2} rebuildMs={_renderer.LastRebuildMs:F2} " +
                 $"cells={_world.Cells.Count} walls={_world.Walls.Count} " +
                 $"pieces={_world.Pieces.Count} decor={_world.Decor.Count} " +
                 $"cost={BuilderOps.Cost(_world)}");
        var img = GetViewport().GetTexture().GetImage();
        img.SavePng(_capturePath!);
        GD.Print($"CAPTURE saved {_capturePath} {img.GetWidth()}x{img.GetHeight()}");
        GetTree().Quit();
    }

    private void UpdateCamera()
    {
        var offset = new Vector3(
            Mathf.Cos(_pitch) * Mathf.Sin(_yaw),
            Mathf.Sin(_pitch),
            Mathf.Cos(_pitch) * Mathf.Cos(_yaw)) * _dist;
        _camera.Position = _target + offset;
        _camera.LookAt(_target, Vector3.Up);
    }

    private static Vector3 V(Vec3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

    private static MeshInstance3D MakeGround()
    {
        var mat = new ShaderMaterial
        {
            Shader = new Shader
            {
                Code = """
                    shader_type spatial;
                    render_mode diffuse_lambert, specular_disabled;
                    varying vec3 wp;
                    void vertex() { wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz; }
                    void fragment() {
                        vec3 grass = vec3(0.36, 0.50, 0.26);
                        vec2 g = abs(fract(wp.xz / 0.5) - 0.5);
                        float line = smoothstep(0.46, 0.5, max(g.x, g.y));
                        float fade = clamp(1.0 - length(wp.xz) / 90.0, 0.0, 1.0);
                        ALBEDO = mix(grass, vec3(0.55, 0.62, 0.45), line * 0.55 * fade);
                        ROUGHNESS = 1.0;
                    }
                    """,
            },
        };
        return new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(240, 240) },
            MaterialOverride = mat,
            Position = new Vector3(0, -0.02f, 0),
        };
    }

    // One merged mesh of low-poly pines (trunk + 3 cones, vertex colours).
    private static MeshInstance3D MakeTrees()
    {
        var verts = new List<Vector3>();
        var normals = new List<Vector3>();
        var colors = new List<Color>();
        var indices = new List<int>();
        var rng = new Random(20261226);
        void Cone(Vector3 centre, float radius, float height, Color col)
        {
            const int seg = 7;
            int b = verts.Count;
            verts.Add(centre + Vector3.Up * height);
            normals.Add(Vector3.Up);
            colors.Add(col);
            for (int i = 0; i < seg; i++)
            {
                float a = i * Mathf.Tau / seg;
                var p = centre + new Vector3(Mathf.Cos(a) * radius, 0, Mathf.Sin(a) * radius);
                verts.Add(p);
                normals.Add(new Vector3(Mathf.Cos(a), 0.4f, Mathf.Sin(a)).Normalized());
                colors.Add(col);
            }
            for (int i = 0; i < seg; i++)
            {
                indices.Add(b);
                indices.Add(b + 1 + (i + 1) % seg);
                indices.Add(b + 1 + i);
            }
        }
        void Trunk(Vector3 pos, float h)
        {
            int b = verts.Count;
            var col = new Color(0.35f, 0.25f, 0.16f);
            for (int i = 0; i < 8; i++)
            {
                float x = (i & 1) != 0 ? 0.14f : -0.14f;
                float y = (i & 2) != 0 ? h : 0;
                float z = (i & 4) != 0 ? 0.14f : -0.14f;
                verts.Add(pos + new Vector3(x, y, z));
                normals.Add(Vector3.Up);
                colors.Add(col);
            }
            int[] quads = { 1,5,7,3, 0,2,6,4, 4,6,7,5, 0,1,3,2 };
            for (int q = 0; q < 4; q++)
            {
                int a = quads[q * 4], bb = quads[q * 4 + 1],
                    c = quads[q * 4 + 2], d = quads[q * 4 + 3];
                indices.AddRange(new[] { b + a, b + bb, b + c, b + a, b + c, b + d });
            }
        }
        for (int i = 0; i < 46; i++)
        {
            float x = (float)(rng.NextDouble() * 110 - 55);
            float z = (float)(rng.NextDouble() * 110 - 55);
            if (Math.Abs(x) < 13 && Math.Abs(z) < 11) continue; // keep the plot clear
            float s = 0.8f + (float)rng.NextDouble() * 0.9f;
            var pos = new Vector3(x, 0, z);
            Trunk(pos, 1.1f * s);
            var green = new Color(0.16f, 0.36f + (float)rng.NextDouble() * 0.10f, 0.20f);
            Cone(pos + Vector3.Up * 0.9f * s, 1.5f * s, 2.2f * s, green);
            Cone(pos + Vector3.Up * 2.0f * s, 1.15f * s, 1.9f * s, green);
            Cone(pos + Vector3.Up * 3.0f * s, 0.75f * s, 1.6f * s, green);
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.Color] = colors.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return new MeshInstance3D
        {
            Mesh = mesh,
            MaterialOverride = new StandardMaterial3D
            {
                VertexColorUseAsAlbedo = true,
                Roughness = 1f,
            },
        };
    }
}
