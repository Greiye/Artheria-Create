// Slice-1 viewer: loads a .building.json and renders it (merged box mesh per
// material, pieces as boxes, decor as bounds boxes), orbit camera.
// No editing UI yet — that is slice 2. Keys 1/2 switch the bundled fixtures;
// --building=<path> loads another file. Drag = orbit, wheel = zoom.
using System.Collections.Generic;
using System.Text.Json.Nodes;
using ArtheriaCreate.Core;
using Godot;

namespace ArtheriaCreate.Demo;

public partial class Main : Node3D
{
    private Camera3D _camera = null!;
    private Node3D _buildingRoot = null!;
    private Label _label = null!;
    private Vector3 _target = Vector3.Zero;
    private float _yaw = 0.7f, _pitch = 0.55f, _dist = 40f;
    private bool _dragging;

    private static readonly string[] Fixtures =
        { "res://tests/fixtures/parkour-yard.building.json", "res://tests/fixtures/tavern.building.json" };

    public override void _Ready()
    {
        var sun = new DirectionalLight3D { RotationDegrees = new Vector3(-50, -35, 0), ShadowEnabled = true };
        AddChild(sun);
        var env = new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color,
                BackgroundColor = new Color(0.62f, 0.72f, 0.8f),
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color(0.55f, 0.58f, 0.62f),
                AmbientLightEnergy = 0.7f,
            },
        };
        AddChild(env);
        var ground = new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(200, 200) },
            MaterialOverride = Mat(new Color(0.35f, 0.48f, 0.25f)),
        };
        AddChild(ground);
        _camera = new Camera3D { Fov = 55 };
        AddChild(_camera);
        _buildingRoot = new Node3D();
        AddChild(_buildingRoot);
        _label = new Label { Position = new Vector2(12, 10) };
        _label.AddThemeColorOverride("font_color", Colors.White);
        _label.AddThemeColorOverride("font_shadow_color", Colors.Black);
        var hud = new CanvasLayer();
        hud.AddChild(_label);
        AddChild(hud);

        string path = Fixtures[1];
        foreach (var arg in OS.GetCmdlineUserArgs())
            if (arg.StartsWith("--building=")) path = arg["--building=".Length..];
        LoadBuilding(path);
    }

    private void LoadBuilding(string path)
    {
        foreach (var child in _buildingRoot.GetChildren()) child.QueueFree();
        string json = path.StartsWith("res://")
            ? FileAccess.GetFileAsString(path)
            : System.IO.File.ReadAllText(path);
        var data = BuildingExport.Parse(json);
        var world = data.World;

        // Merged boxes grouped by colour (material colour, or cell paint).
        var groups = new Dictionary<string, List<(Vector3 min, Vector3 max)>>();
        void AddBox(string color, Vec3 min, Vec3 max)
        {
            if (!groups.TryGetValue(color, out var list)) groups[color] = list = new();
            list.Add((V(min), V(max)));
        }
        foreach (var (k, c) in world.Cells)
        {
            var (min, max) = world.BoxOf(new NodeKey(k, 0));
            AddBox(c.Paint?.GetValue<string>() ?? Catalog.Materials[c.Mat].Color, min, max);
        }
        foreach (var (k, w) in world.Walls)
        {
            var (min, max) = world.BoxOf(new NodeKey(k, 0));
            AddBox(Catalog.Materials[w.Mat].Color, min, max);
        }
        foreach (var (_, p) in world.Pieces)
        {
            var d = Catalog.Pieces[p.DefId];
            var inst = new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3((float)d.Sx, (float)d.Sy, (float)d.Sz) },
                MaterialOverride = Mat(Hex(Catalog.Materials[p.Mat].Color)),
                Position = V(p.Pos),
                Rotation = new Vector3((float)d.Pitch, (float)p.Yaw, 0),
            };
            _buildingRoot.AddChild(inst);
        }
        foreach (var n in world.Decor)
        {
            if (n is not JsonObject d || d["bounds"] is not JsonObject b) continue;
            double minx = b["minx"]!.GetValue<double>(), maxx = b["maxx"]!.GetValue<double>();
            double minz = b["minz"]!.GetValue<double>(), maxz = b["maxz"]!.GetValue<double>();
            double top = b["top"]!.GetValue<double>();
            double baseY = d["pos"]?["y"]?.GetValue<double>() ?? 0;
            AddBox("#8a6a4a", new Vec3(minx, baseY, minz), new Vec3(maxx, top, maxz));
        }
        foreach (var (color, boxes) in groups)
            _buildingRoot.AddChild(new MeshInstance3D
            {
                Mesh = BoxMeshMerged(boxes),
                MaterialOverride = Mat(Hex(color)),
            });

        // Frame the building.
        var bounds = new Aabb();
        bool first = true;
        foreach (var k in world.AllNodes())
        {
            var (min, max) = k.IsPiece ? world.PieceAabb(world.Pieces[k.PieceId]) : world.BoxOf(k);
            var a = new Aabb(V(min), V(max) - V(min));
            bounds = first ? a : bounds.Merge(a);
            first = false;
        }
        _target = bounds.GetCenter();
        _dist = Mathf.Max(12f, bounds.Size.Length() * 0.9f);
        _label.Text = $"{data.Name} — {world.Cells.Count} cells, {world.Walls.Count} walls, " +
                      $"{world.Pieces.Count} pieces, {world.Decor.Count} decor   [1] parkour yard  [2] tavern";
        UpdateCamera();
    }

    private static Vector3 V(Vec3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
    private static Color Hex(string hex) => Color.FromHtml(hex);
    private static StandardMaterial3D Mat(Color c) => new() { AlbedoColor = c, Roughness = 0.9f };

    private static ArrayMesh BoxMeshMerged(List<(Vector3 min, Vector3 max)> boxes)
    {
        var verts = new List<Vector3>();
        var normals = new List<Vector3>();
        var indices = new List<int>();
        // 6 faces: (normal, 4 corner offsets as min/max selectors)
        (Vector3 n, int[] c)[] faces =
        {
            (Vector3.Right, new[] { 1,0,1, 1,1,1, 1,1,0, 1,0,0 }),
            (Vector3.Left,  new[] { 0,0,0, 0,1,0, 0,1,1, 0,0,1 }),
            (Vector3.Up,    new[] { 0,1,1, 1,1,1, 1,1,0, 0,1,0 }),
            (Vector3.Down,  new[] { 0,0,0, 1,0,0, 1,0,1, 0,0,1 }),
            (Vector3.Back,  new[] { 0,0,1, 0,1,1, 1,1,1, 1,0,1 }),
            (Vector3.Forward, new[] { 1,0,0, 1,1,0, 0,1,0, 0,0,0 }),
        };
        foreach (var (min, max) in boxes)
            foreach (var (n, c) in faces)
            {
                int baseIdx = verts.Count;
                for (int i = 0; i < 4; i++)
                {
                    verts.Add(new Vector3(
                        c[i * 3] == 0 ? min.X : max.X,
                        c[i * 3 + 1] == 0 ? min.Y : max.Y,
                        c[i * 3 + 2] == 0 ? min.Z : max.Z));
                    normals.Add(n);
                }
                indices.AddRange(new[] { baseIdx, baseIdx + 1, baseIdx + 2, baseIdx, baseIdx + 2, baseIdx + 3 });
            }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventMouseButton mb)
        {
            if (mb.ButtonIndex == MouseButton.Left) _dragging = mb.Pressed;
            if (mb.Pressed && mb.ButtonIndex == MouseButton.WheelUp) _dist = Mathf.Max(3, _dist * 0.9f);
            if (mb.Pressed && mb.ButtonIndex == MouseButton.WheelDown) _dist = Mathf.Min(300, _dist * 1.1f);
            UpdateCamera();
        }
        else if (e is InputEventMouseMotion mm && _dragging)
        {
            _yaw -= mm.Relative.X * 0.005f;
            _pitch = Mathf.Clamp(_pitch + mm.Relative.Y * 0.005f, 0.05f, 1.45f);
            UpdateCamera();
        }
        else if (e is InputEventKey { Pressed: true } key)
        {
            if (key.Keycode == Key.Key1) LoadBuilding(Fixtures[0]);
            if (key.Keycode == Key.Key2) LoadBuilding(Fixtures[1]);
        }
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
}
