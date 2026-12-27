// BuildWorld — C# port of the JS building core subset needed for slice 1
// (core/BuildWorld.js at repo root, hiatus): cells, edge walls, pieces,
// decor/markers/roofs carried as raw JSON, one support graph with collapse,
// undo/redo, and build-world v3 serialize/load with identical field names.
//
// Slice-1 simplifications vs the JS core, stated plainly:
//  - Flat ground at y=0 for grounding (JS terrain heightfield not ported;
//    a terrain field in a save is preserved verbatim on round-trip).
//  - Piece contact uses fattened AABBs instead of OBB separating-axis tests.
//  - No decor placement/host-fall, wiring, stamps, or piece snapping yet
//    (builder UI is slice 2). Decor/markers/roofs/wires/terrain and any
//    unknown save fields are preserved verbatim so files round-trip.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace ArtheriaCreate.Core;

public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
}

public sealed class CellNode
{
    public required string Mat;
    public JsonNode? Paint;   // hex string or null, as JS c.p
    public JsonNode? Shape;   // JS c.s, optional
    public CellNode Clone() => new() { Mat = Mat, Paint = Paint?.DeepClone(), Shape = Shape?.DeepClone() };
}

public sealed class WallNode
{
    public required string Mat;
    public JsonNode? Paint0;  // -x/-z face, JS c.p0
    public JsonNode? Paint1;  // +x/+z face, JS c.p1
    public WallNode Clone() => new() { Mat = Mat, Paint0 = Paint0?.DeepClone(), Paint1 = Paint1?.DeepClone() };
}

public sealed class PieceNode
{
    public required string DefId;
    public required string Mat;
    public Vec3 Pos;
    public double Yaw;
    public PieceNode Clone() => new() { DefId = DefId, Mat = Mat, Pos = Pos, Yaw = Yaw };
}

/// <summary>Node identity: cell key &gt;= 0, edge-wall key &lt; 0, or piece id.</summary>
public readonly record struct NodeKey(long Grid, int PieceId)
{
    public bool IsPiece => PieceId > 0;
    public bool IsWall => PieceId == 0 && Grid < 0;
    public static NodeKey Cell(int x, int y, int z) => new(BuildWorld.K(x, y, z), 0);
    public static NodeKey Wall(int x, int y, int z, int a) => new(BuildWorld.EK(x, y, z, a), 0);
    public static NodeKey Piece(int id) => new(0, id);
    public override string ToString() => IsPiece ? "p" + PieceId : Grid.ToString();
}

public sealed class BuildWorld
{
    // Key packing identical to JS: OFF/SPAN/YS/YOFF.
    private const int Off = 1024, Span = 2048, Ys = 512, YOff = 128;
    public static long K(int x, int y, int z) => ((long)(x + Off) * Span + (z + Off)) * Ys + (y + YOff);
    public static (int x, int y, int z) UnK(long k)
    {
        long yy = k % Ys, t = (k - yy) / Ys;
        int z = (int)(t % Span) - Off;
        int x = (int)((t - (z + Off)) / Span) - Off;
        return (x, (int)yy - YOff, z);
    }
    public static long EK(int x, int y, int z, int a) => -(K(x, y, z) * 2 + a + 1);
    public static (int x, int y, int z, int a) UnEK(long k)
    {
        long n = -k - 1; int a = (int)(n % 2);
        var (x, y, z) = UnK((n - a) / 2);
        return (x, y, z, a);
    }

    public double Thin { get; private set; } = Catalog.DefaultThin;
    public Dictionary<long, CellNode> Cells { get; } = new();
    public Dictionary<long, WallNode> Walls { get; } = new();
    public Dictionary<int, PieceNode> Pieces { get; } = new();
    public JsonArray Decor { get; private set; } = new();
    public JsonArray Markers { get; private set; } = new();
    public JsonArray? Roofs { get; private set; }
    /// <summary>Save fields slice 1 does not model (terrain, wires, wired, unknown).</summary>
    public JsonObject ExtraFields { get; private set; } = new();
    public Dictionary<NodeKey, double> Support { get; } = new();
    public int NextPieceId { get; private set; } = 1;

    private readonly List<EditRecord> _undo = new();
    private readonly List<EditRecord> _redo = new();
    private EditRecord? _rec;

    private sealed class EditRecord
    {
        public Dictionary<NodeKey, (object? before, object? after)> Nodes = new();
        public List<NodeKey> Collapsed = new();
        public string? DecorBefore; // decor JSON snapshot when an edit touches decor
        public string? DecorAfter;
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    // ---------- queries ----------
    public bool Has(NodeKey k) => k.IsPiece ? Pieces.ContainsKey(k.PieceId)
        : k.IsWall ? Walls.ContainsKey(k.Grid) : Cells.ContainsKey(k.Grid);

    public string? MatOf(NodeKey k) => k.IsPiece
        ? (Pieces.TryGetValue(k.PieceId, out var p) ? p.Mat : null)
        : k.IsWall
            ? (Walls.TryGetValue(k.Grid, out var w) ? w.Mat : null)
            : (Cells.TryGetValue(k.Grid, out var c) ? c.Mat : null);

    public IEnumerable<NodeKey> AllNodes()
    {
        foreach (var k in Cells.Keys) yield return new NodeKey(k, 0);
        foreach (var k in Walls.Keys) yield return new NodeKey(k, 0);
        foreach (var id in Pieces.Keys) yield return NodeKey.Piece(id);
    }

    /// <summary>World AABB (min, max) of a cell or edge wall, as JS boxOf.</summary>
    public (Vec3 min, Vec3 max) BoxOf(NodeKey k)
    {
        double c = Catalog.Cell;
        if (!k.IsWall && !k.IsPiece)
        {
            var (x, y, z) = UnK(k.Grid);
            return (new Vec3(x * c, y * c, z * c), new Vec3((x + 1) * c, (y + 1) * c, (z + 1) * c));
        }
        var (wx, wy, wz, a) = UnEK(k.Grid);
        double h = Thin / 2;
        return a == 0
            ? (new Vec3(wx * c, wy * c, wz * c - h), new Vec3((wx + 1) * c, (wy + 1) * c, wz * c + h))
            : (new Vec3(wx * c - h, wy * c, wz * c), new Vec3(wx * c + h, (wy + 1) * c, (wz + 1) * c));
    }

    /// <summary>Piece AABB from rotated size corners (yaw, then pitch about X).</summary>
    public (Vec3 min, Vec3 max) PieceAabb(PieceNode p)
    {
        var d = Catalog.Pieces[p.DefId];
        double cy = Math.Cos(p.Yaw), sy = Math.Sin(p.Yaw);
        double cp = Math.Cos(d.Pitch), sp = Math.Sin(d.Pitch);
        var min = new Vec3(double.MaxValue, double.MaxValue, double.MaxValue);
        var max = new Vec3(double.MinValue, double.MinValue, double.MinValue);
        foreach (int i in new[] { -1, 1 }) foreach (int j in new[] { -1, 1 }) foreach (int m in new[] { -1, 1 })
        {
            // local -> Rx(pitch) -> Ry(yaw), matching JS basis(yaw, pitch)
            double lx = i * d.Sx / 2, ly = j * d.Sy / 2, lz = m * d.Sz / 2;
            double y1 = cp * ly - sp * lz, z1 = sp * ly + cp * lz;
            var w = new Vec3(p.Pos.X + cy * lx + sy * z1, p.Pos.Y + y1, p.Pos.Z - sy * lx + cy * z1);
            min = new Vec3(Math.Min(min.X, w.X), Math.Min(min.Y, w.Y), Math.Min(min.Z, w.Z));
            max = new Vec3(Math.Max(max.X, w.X), Math.Max(max.Y, w.Y), Math.Max(max.Z, w.Z));
        }
        return (min, max);
    }

    public Vec3 Centre(NodeKey k)
    {
        if (k.IsPiece) return Pieces[k.PieceId].Pos;
        var (min, max) = BoxOf(k);
        return new Vec3((min.X + max.X) / 2, (min.Y + max.Y) / 2, (min.Z + max.Z) / 2);
    }

    public bool Grounded(NodeKey k)
    {
        double bottom = k.IsPiece ? PieceAabb(Pieces[k.PieceId]).min.Y : BoxOf(k).min.Y;
        return bottom <= 0.05; // flat ground slice 1 (JS: terrain height + 0.05)
    }

    // ---------- support graph ----------
    private static readonly (int, int, int)[] Dirs =
        { (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1) };

    /// <summary>Support neighbours: (key, vertical) with vertical null = derive
    /// loss from centre distance/direction (piece contacts), as JS neighbors().</summary>
    public IEnumerable<(NodeKey key, bool? vertical)> Neighbors(NodeKey k)
    {
        if (k.IsPiece)
        {
            var (min, max) = PieceAabb(Pieces[k.PieceId]);
            foreach (var (id, _) in Pieces)
                if (id != k.PieceId && AabbTouch(min, max, PieceAabb(Pieces[id])))
                    yield return (NodeKey.Piece(id), null);
            foreach (var g in GridTouching(min, max)) yield return (g, null);
            yield break;
        }
        if (!k.IsWall)
        {
            var (x, y, z) = UnK(k.Grid);
            foreach (var (dx, dy, dz) in Dirs)
                yield return (NodeKey.Cell(x + dx, y + dy, z + dz), dy != 0);
            yield return (NodeKey.Wall(x, y, z, 0), false);
            yield return (NodeKey.Wall(x, y, z + 1, 0), false);
            yield return (NodeKey.Wall(x, y, z, 1), false);
            yield return (NodeKey.Wall(x + 1, y, z, 1), false);
            foreach (int yy in new[] { y + 1, y - 1 })
            {
                yield return (NodeKey.Wall(x, yy, z, 0), true);
                yield return (NodeKey.Wall(x, yy, z + 1, 0), true);
                yield return (NodeKey.Wall(x, yy, z, 1), true);
                yield return (NodeKey.Wall(x + 1, yy, z, 1), true);
            }
        }
        else
        {
            var (x, y, z, a) = UnEK(k.Grid);
            yield return (NodeKey.Wall(x, y + 1, z, a), true);
            yield return (NodeKey.Wall(x, y - 1, z, a), true);
            if (a == 0)
            {
                yield return (NodeKey.Wall(x - 1, y, z, 0), false);
                yield return (NodeKey.Wall(x + 1, y, z, 0), false);
                yield return (NodeKey.Wall(x, y, z - 1, 1), false);
                yield return (NodeKey.Wall(x, y, z, 1), false);
                yield return (NodeKey.Wall(x + 1, y, z - 1, 1), false);
                yield return (NodeKey.Wall(x + 1, y, z, 1), false);
                yield return (NodeKey.Cell(x, y, z - 1), false);
                yield return (NodeKey.Cell(x, y, z), false);
                foreach (int yy in new[] { y - 1, y + 1 })
                {
                    yield return (NodeKey.Cell(x, yy, z - 1), true);
                    yield return (NodeKey.Cell(x, yy, z), true);
                }
            }
            else
            {
                yield return (NodeKey.Wall(x, y, z - 1, 1), false);
                yield return (NodeKey.Wall(x, y, z + 1, 1), false);
                yield return (NodeKey.Wall(x - 1, y, z, 0), false);
                yield return (NodeKey.Wall(x, y, z, 0), false);
                yield return (NodeKey.Wall(x - 1, y, z + 1, 0), false);
                yield return (NodeKey.Wall(x, y, z + 1, 0), false);
                yield return (NodeKey.Cell(x - 1, y, z), false);
                yield return (NodeKey.Cell(x, y, z), false);
                foreach (int yy in new[] { y - 1, y + 1 })
                {
                    yield return (NodeKey.Cell(x - 1, yy, z), true);
                    yield return (NodeKey.Cell(x, yy, z), true);
                }
            }
        }
        if (Pieces.Count > 0)
        {
            var (min, max) = BoxOf(k);
            foreach (var (id, _) in Pieces)
                if (AabbTouch(min, max, PieceAabb(Pieces[id])))
                    yield return (NodeKey.Piece(id), null);
        }
    }

    private IEnumerable<NodeKey> GridTouching(Vec3 min, Vec3 max)
    {
        double c = Catalog.Cell;
        int F(double v) => (int)Math.Floor(v / c);
        for (int x = F(min.X - 0.1); x <= F(max.X + 0.1); x++)
        for (int y = F(min.Y - 0.1); y <= F(max.Y + 0.1); y++)
        for (int z = F(min.Z - 0.1); z <= F(max.Z + 0.1); z++)
            foreach (var k in new[] { NodeKey.Cell(x, y, z), NodeKey.Wall(x, y, z, 0), NodeKey.Wall(x, y, z, 1) })
                if (Has(k) && AabbTouch(min, max, BoxOf(k))) yield return k;
    }

    private static bool AabbTouch(Vec3 min, Vec3 max, (Vec3 min, Vec3 max) b, double pad = 0.03) =>
        min.X - pad < b.max.X && max.X + pad > b.min.X &&
        min.Y - pad < b.max.Y && max.Y + pad > b.min.Y &&
        min.Z - pad < b.max.Z && max.Z + pad > b.min.Z;

    private double Transfer(double s, bool? vertical, MaterialDef mat, NodeKey from, NodeKey to)
    {
        double loss;
        if (vertical is null)
        {
            var d = Centre(to) - Centre(from);
            double l = d.Length;
            if (l == 0) l = 1;
            double t = Math.Abs(d.Y) / l;
            loss = (mat.HLoss + (mat.VLoss - mat.HLoss) * t) * Math.Max(1, l / Catalog.Cell);
        }
        else loss = vertical.Value ? mat.VLoss : mat.HLoss;
        return Math.Min(s, mat.MaxSupport) - loss * mat.MaxSupport;
    }

    public double Ratio(NodeKey k)
    {
        var m = MatOf(k);
        if (m is null) return 0;
        if (Grounded(k)) return 1;
        var mat = Catalog.Materials[m];
        double s = Support.TryGetValue(k, out var v) ? v : double.NegativeInfinity;
        return Math.Max(0, Math.Min(1, (s - mat.MinSupport) / (mat.MaxSupport - mat.MinSupport)));
    }

    private void Recompute()
    {
        Support.Clear();
        var heap = new PriorityQueue<NodeKey, double>();
        foreach (var k in AllNodes())
            if (Grounded(k))
            {
                double v = Catalog.Materials[MatOf(k)!].MaxSupport;
                Support[k] = v;
                heap.Enqueue(k, -v);
            }
        while (heap.TryDequeue(out var k, out double negS))
        {
            double s = -negS;
            if (Support.TryGetValue(k, out var cur) && s < cur) continue;
            foreach (var (nk, vert) in Neighbors(k))
            {
                var m = MatOf(nk);
                if (m is null || Grounded(nk)) continue;
                double v = Transfer(s, vert, Catalog.Materials[m], k, nk);
                if (!Support.TryGetValue(nk, out var old) || v > old)
                {
                    Support[nk] = v;
                    heap.Enqueue(nk, -v);
                }
            }
        }
    }

    // ---------- edits (undoable) ----------
    private object? Snapshot(NodeKey k) => k.IsPiece
        ? (Pieces.TryGetValue(k.PieceId, out var p) ? p.Clone() : null)
        : k.IsWall
            ? (Walls.TryGetValue(k.Grid, out var w) ? w.Clone() : null)
            : (Cells.TryGetValue(k.Grid, out var c) ? c.Clone() : null);

    private void RawSet(NodeKey k, object? v)
    {
        if (k.IsPiece)
        {
            if (v is PieceNode p) { Pieces[k.PieceId] = p; NextPieceId = Math.Max(NextPieceId, k.PieceId + 1); }
            else Pieces.Remove(k.PieceId);
        }
        else if (k.IsWall)
        {
            if (v is WallNode w) Walls[k.Grid] = w; else Walls.Remove(k.Grid);
        }
        else
        {
            if (v is CellNode c) Cells[k.Grid] = c; else Cells.Remove(k.Grid);
        }
    }

    private void Set(NodeKey k, object? v)
    {
        if (_rec is not null)
        {
            if (_rec.Nodes.TryGetValue(k, out var e)) _rec.Nodes[k] = (e.before, v);
            else _rec.Nodes[k] = (Snapshot(k), v);
        }
        RawSet(k, v);
    }

    private void Begin() => _rec = new EditRecord { DecorBefore = Decor.ToJsonString() };

    private IReadOnlyList<NodeKey> Commit()
    {
        var r = _rec!;
        _rec = null;
        string decorAfter = Decor.ToJsonString();
        if (decorAfter == r.DecorBefore) { r.DecorBefore = null; }
        else r.DecorAfter = decorAfter;
        if (r.Nodes.Count > 0 || r.DecorAfter is not null)
        {
            _undo.Add(r);
            if (_undo.Count > 200) _undo.RemoveAt(0);
            _redo.Clear();
        }
        return r.Collapsed;
    }

    private void Settle()
    {
        for (int guard = 0; guard < 64; guard++)
        {
            Recompute();
            var weak = AllNodes()
                .Where(k => (Support.TryGetValue(k, out var s) ? s : double.NegativeInfinity)
                            < Catalog.Materials[MatOf(k)!].MinSupport)
                .OrderByDescending(k => Support.TryGetValue(k, out var s) ? s : -1e9)
                .ToList();
            if (weak.Count == 0) break;
            foreach (var k in weak)
            {
                _rec?.Collapsed.Add(k);
                Set(k, null);
            }
        }
        Recompute();
    }

    /// <summary>Place cells/walls (fills empties only). Returns collapsed keys.
    /// Unlike JS checkPlace, unsupported placements are placed then collapse in
    /// Settle — builder-UI validation is slice 2.</summary>
    public IReadOnlyList<NodeKey> Place(IEnumerable<NodeKey> items, string mat)
    {
        if (!Catalog.Materials.ContainsKey(mat)) throw new ArgumentException($"Unknown material {mat}");
        Begin();
        foreach (var k in items)
        {
            if (k.IsPiece || Has(k)) continue;
            Set(k, k.IsWall ? new WallNode { Mat = mat } : new CellNode { Mat = mat });
        }
        Settle();
        return Commit();
    }

    public IReadOnlyList<NodeKey> Carve(IEnumerable<NodeKey> items)
    {
        Begin();
        foreach (var k in items) if (Has(k)) Set(k, null);
        Settle();
        return Commit();
    }

    public int PlacePiece(string defId, string mat, Vec3 pos, double yaw = 0)
    {
        if (!Catalog.Pieces.ContainsKey(defId)) throw new ArgumentException($"Unknown piece {defId}");
        if (!Catalog.Materials.ContainsKey(mat)) throw new ArgumentException($"Unknown material {mat}");
        int id = NextPieceId++;
        Begin();
        Set(NodeKey.Piece(id), new PieceNode { DefId = defId, Mat = mat, Pos = pos, Yaw = yaw });
        Settle();
        Commit();
        return Has(NodeKey.Piece(id)) ? id : -1;
    }

    /// <summary>Paint cells/walls a hex colour (null clears), undoable.</summary>
    public void Paint(IEnumerable<NodeKey> items, string? hex)
    {
        Begin();
        foreach (var k in items)
        {
            if (k.IsPiece) continue;
            if (k.IsWall && Walls.TryGetValue(k.Grid, out var w))
            {
                var c = w.Clone();
                c.Paint0 = hex is null ? null : JsonValue.Create(hex);
                c.Paint1 = hex is null ? null : JsonValue.Create(hex);
                Set(k, c);
            }
            else if (!k.IsWall && Cells.TryGetValue(k.Grid, out var cell))
            {
                var c = cell.Clone();
                c.Paint = hex is null ? null : JsonValue.Create(hex);
                Set(k, c);
            }
        }
        Commit();
    }

    /// <summary>Change material of existing nodes in place, undoable.</summary>
    public void ReplaceMaterial(IEnumerable<NodeKey> items, string mat)
    {
        if (!Catalog.Materials.ContainsKey(mat)) throw new ArgumentException($"Unknown material {mat}");
        Begin();
        foreach (var k in items)
        {
            if (k.IsPiece && Pieces.TryGetValue(k.PieceId, out var p))
            { var c = p.Clone(); c.Mat = mat; Set(k, c); }
            else if (k.IsWall && Walls.TryGetValue(k.Grid, out var w))
            { var c = w.Clone(); c.Mat = mat; Set(k, c); }
            else if (!k.IsWall && Cells.TryGetValue(k.Grid, out var cell))
            { var c = cell.Clone(); c.Mat = mat; Set(k, c); }
        }
        Settle();
        Commit();
    }

    /// <summary>Add a decor object (raw JSON, JS shape), undoable. Returns its id.</summary>
    public int PlaceDecor(JsonObject decor)
    {
        int id = 1;
        foreach (var n in Decor)
            if (n is JsonObject d && d["id"]?.GetValue<int>() is { } i) id = Math.Max(id, i + 1);
        decor["id"] = id;
        Begin();
        Decor.Add(decor);
        Commit();
        return id;
    }

    public bool RemoveDecor(int id)
    {
        for (int i = 0; i < Decor.Count; i++)
            if (Decor[i] is JsonObject d && d["id"]?.GetValue<int>() == id)
            {
                Begin();
                Decor.RemoveAt(i);
                Commit();
                return true;
            }
        return false;
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        var r = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        foreach (var (k, e) in r.Nodes) RawSet(k, CloneNode(e.before));
        if (r.DecorBefore is not null) Decor = (JsonArray)JsonNode.Parse(r.DecorBefore)!;
        _redo.Add(r);
        Recompute();
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        var r = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        foreach (var (k, e) in r.Nodes) RawSet(k, CloneNode(e.after));
        if (r.DecorAfter is not null) Decor = (JsonArray)JsonNode.Parse(r.DecorAfter)!;
        _undo.Add(r);
        Recompute();
        return true;
    }

    private static object? CloneNode(object? v) => v switch
    {
        CellNode c => c.Clone(),
        WallNode w => w.Clone(),
        PieceNode p => p.Clone(),
        _ => null,
    };

    // ---------- persistence: build-world v3, same field names as JS ----------
    private static double R4(double v) => Math.Round(v * 1e4) / 1e4;
    private static bool Truthy(JsonNode? n) =>
        n is not null && !(n is JsonValue v && ((v.TryGetValue<double>(out var d) && d == 0)
            || (v.TryGetValue<string>(out var s) && s.Length == 0)));

    public JsonObject Serialize(bool includeExtra = true)
    {
        var mats = Catalog.MaterialOrder;
        var idx = mats.Select((m, i) => (m, i)).ToDictionary(t => t.m, t => t.i);
        var cells = new JsonArray();
        foreach (var (k, c) in Cells)
        {
            var (x, y, z) = UnK(k);
            var e = new JsonArray(x, y, z, idx[c.Mat]);
            if (Truthy(c.Paint) || Truthy(c.Shape)) e.Add(c.Paint?.DeepClone() ?? JsonValue.Create(0));
            if (Truthy(c.Shape)) e.Add(c.Shape!.DeepClone());
            cells.Add(e);
        }
        var walls = new JsonArray();
        foreach (var (k, w) in Walls)
        {
            var (x, y, z, a) = UnEK(k);
            var e = new JsonArray(x, y, z, a, idx[w.Mat]);
            if (Truthy(w.Paint0) || Truthy(w.Paint1))
            {
                e.Add(w.Paint0?.DeepClone() ?? JsonValue.Create(0));
                e.Add(w.Paint1?.DeepClone() ?? JsonValue.Create(0));
            }
            walls.Add(e);
        }
        var pieces = new JsonArray();
        foreach (var (id, p) in Pieces)
            pieces.Add(new JsonArray(id, p.DefId, idx[p.Mat],
                R4(p.Pos.X), R4(p.Pos.Y), R4(p.Pos.Z), R4(p.Yaw)));

        var save = new JsonObject
        {
            ["format"] = "build-world",
            ["version"] = 3,
            ["cell"] = Catalog.Cell,
            ["thin"] = Thin,
            ["mats"] = new JsonArray(mats.Select(m => (JsonNode)JsonValue.Create(m)).ToArray()),
            ["cells"] = cells,
            ["walls"] = walls,
            ["pieces"] = pieces,
            ["decor"] = Decor.DeepClone(),
            ["markers"] = Markers.DeepClone(),
        };
        if (Roofs is { Count: > 0 }) save["roofs"] = Roofs.DeepClone();
        if (includeExtra)
            foreach (var (key, value) in ExtraFields)
                save[key] = value?.DeepClone();
        return save;
    }

    public void Load(JsonObject data)
    {
        Cells.Clear(); Walls.Clear(); Pieces.Clear(); Support.Clear();
        _undo.Clear(); _redo.Clear(); _rec = null;
        NextPieceId = 1;
        Thin = data["thin"]?.GetValue<double>() ?? Catalog.DefaultThin;
        var mats = (data["mats"] as JsonArray)?.Select(n => n!.GetValue<string>()).ToList()
                   ?? Catalog.MaterialOrder.ToList();

        string? MatAt(JsonArray e, int i)
        {
            int mi = e[i]!.GetValue<int>();
            return mi >= 0 && mi < mats.Count && Catalog.Materials.ContainsKey(mats[mi]) ? mats[mi] : null;
        }

        foreach (var n in data["cells"] as JsonArray ?? new JsonArray())
        {
            var e = (JsonArray)n!;
            if (MatAt(e, 3) is not { } mat) continue;
            Cells[K(e[0]!.GetValue<int>(), e[1]!.GetValue<int>(), e[2]!.GetValue<int>())] = new CellNode
            {
                Mat = mat,
                Paint = e.Count > 4 && Truthy(e[4]) ? e[4]!.DeepClone() : null,
                Shape = e.Count > 5 && Truthy(e[5]) ? e[5]!.DeepClone() : null,
            };
        }
        foreach (var n in data["walls"] as JsonArray ?? new JsonArray())
        {
            var e = (JsonArray)n!;
            if (MatAt(e, 4) is not { } mat) continue;
            Walls[EK(e[0]!.GetValue<int>(), e[1]!.GetValue<int>(), e[2]!.GetValue<int>(), e[3]!.GetValue<int>())] =
                new WallNode
                {
                    Mat = mat,
                    Paint0 = e.Count > 5 && Truthy(e[5]) ? e[5]!.DeepClone() : null,
                    Paint1 = e.Count > 6 && Truthy(e[6]) ? e[6]!.DeepClone() : null,
                };
        }
        foreach (var n in data["pieces"] as JsonArray ?? new JsonArray())
        {
            var e = (JsonArray)n!;
            string defId = e[1]!.GetValue<string>();
            if (!Catalog.Pieces.ContainsKey(defId) || MatAt(e, 2) is not { } mat) continue;
            int id = e[0]!.GetValue<int>();
            Pieces[id] = new PieceNode
            {
                DefId = defId, Mat = mat,
                Pos = new Vec3(e[3]!.GetValue<double>(), e[4]!.GetValue<double>(), e[5]!.GetValue<double>()),
                Yaw = e[6]!.GetValue<double>(),
            };
            NextPieceId = Math.Max(NextPieceId, id + 1);
        }
        Decor = (JsonArray)(data["decor"]?.DeepClone() ?? new JsonArray());
        Markers = (JsonArray)(data["markers"]?.DeepClone() ?? new JsonArray());
        Roofs = data["roofs"] is JsonArray r ? (JsonArray)r.DeepClone() : null;
        ExtraFields = new JsonObject();
        var known = new HashSet<string>
            { "format", "version", "cell", "thin", "mats", "cells", "walls", "pieces", "decor", "markers", "roofs" };
        foreach (var (key, value) in data)
            if (!known.Contains(key)) ExtraFields[key] = value?.DeepClone();
        Recompute(); // load does not settle/collapse in slice 1: files load as authored
    }
}
