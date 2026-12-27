// Chunked merged-mesh builder — the performance core of slice 2.
//
// One mesh per 32 m chunk (64 cells), one shared material for the whole
// building: vertex colour carries the material/paint colour, UV.x carries
// the Delta atlas tile index and UV.y its average luminance, and the shader
// samples the atlas triplanar in world space (same method as the JS
// deltaAtlas.js). Cell faces are culled against neighbours and greedy-merged
// into rectangles; edge walls merge into runs; pieces and decor bounds are
// baked into the same chunk mesh. Tavern fixture (10,164 cells + 3,706
// walls) lands in single-digit draw calls instead of one mesh per colour
// plus one per piece.
//
// Pure C# (no Godot types) so tests can benchmark it headless. The Godot
// side only uploads arrays and rebuilds dirty chunks after an edit.
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace ArtheriaCreate.Core;

public readonly record struct ChunkKey(int X, int Z);

public sealed class MeshData
{
    public float[] Vertices = Array.Empty<float>(); // xyz
    public float[] Normals = Array.Empty<float>();  // xyz
    public float[] Colors = Array.Empty<float>();   // rgb, linear-ish material colour
    public float[] Uvs = Array.Empty<float>();      // (tile index, tile luminance)
    public int[] Indices = Array.Empty<int>();
    public int Triangles => Indices.Length / 3;
    public bool IsEmpty => Indices.Length == 0;
}

public static class MeshBuilder
{
    public const int ChunkCells = 64; // 32 m chunks: tavern = 6 chunks

    public static ChunkKey ChunkOfCell(int x, int z) =>
        new(FloorDiv(x, ChunkCells), FloorDiv(z, ChunkCells));

    public static ChunkKey ChunkOfPoint(double x, double z) =>
        ChunkOfCell((int)Math.Floor(x / Catalog.Cell), (int)Math.Floor(z / Catalog.Cell));

    private static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);

    /// <summary>Chunks touched by a world-space box, padded by one cell so
    /// face culling across a chunk border stays correct after an edit.</summary>
    public static IEnumerable<ChunkKey> ChunksForBox(Vec3 min, Vec3 max)
    {
        double c = Catalog.Cell;
        var a = ChunkOfCell((int)Math.Floor((min.X - c) / c), (int)Math.Floor((min.Z - c) / c));
        var b = ChunkOfCell((int)Math.Floor((max.X + c) / c), (int)Math.Floor((max.Z + c) / c));
        for (int x = a.X; x <= b.X; x++)
            for (int z = a.Z; z <= b.Z; z++)
                yield return new ChunkKey(x, z);
    }

    public static HashSet<ChunkKey> AllChunks(BuildWorld world)
    {
        var set = new HashSet<ChunkKey>();
        foreach (var k in world.Cells.Keys)
        {
            var (x, _, z) = BuildWorld.UnK(k);
            set.Add(ChunkOfCell(x, z));
        }
        foreach (var k in world.Walls.Keys)
        {
            var (x, _, z, _) = BuildWorld.UnEK(k);
            set.Add(ChunkOfCell(x, z));
        }
        foreach (var (_, p) in world.Pieces) set.Add(ChunkOfPoint(p.Pos.X, p.Pos.Z));
        foreach (var n in world.Decor)
            if (DecorBounds(n) is { } b)
                set.Add(ChunkOfPoint((b.min.X + b.max.X) / 2, (b.min.Z + b.max.Z) / 2));
        return set;
    }

    public static Dictionary<ChunkKey, MeshData> BuildAll(
        BuildWorld world, double? hideAboveY = null)
    {
        var result = new Dictionary<ChunkKey, MeshData>();
        foreach (var chunk in AllChunks(world))
        {
            var mesh = BuildChunk(world, chunk, hideAboveY);
            if (!mesh.IsEmpty) result[chunk] = mesh;
        }
        return result;
    }

    // Face templates: (normal, corner min/max selectors), winding proven in
    // the slice-1 viewer. Index: 0 +x, 1 -x, 2 +y, 3 -y, 4 +z, 5 -z.
    private static readonly (double nx, double ny, double nz, int[] c)[] Faces =
    {
        (1, 0, 0, new[] { 1,0,1, 1,1,1, 1,1,0, 1,0,0 }),
        (-1, 0, 0, new[] { 0,0,0, 0,1,0, 0,1,1, 0,0,1 }),
        (0, 1, 0, new[] { 0,1,1, 1,1,1, 1,1,0, 0,1,0 }),
        (0, -1, 0, new[] { 0,0,0, 1,0,0, 1,0,1, 0,0,1 }),
        (0, 0, 1, new[] { 0,0,1, 0,1,1, 1,1,1, 1,0,1 }),
        (0, 0, -1, new[] { 1,0,0, 1,1,0, 0,1,0, 0,0,0 }),
    };

    private sealed class Acc
    {
        public readonly List<float> V = new(), N = new(), C = new(), U = new();
        public readonly List<int> I = new();

        public void Quad(Vec3 min, Vec3 max, int face, (double r, double g, double b) col, int tile)
        {
            var (nx, ny, nz, c) = Faces[face];
            int baseIdx = V.Count / 3;
            double[] lo = { min.X, min.Y, min.Z }, hi = { max.X, max.Y, max.Z };
            for (int i = 0; i < 4; i++)
            {
                V.Add((float)(c[i * 3] == 0 ? lo[0] : hi[0]));
                V.Add((float)(c[i * 3 + 1] == 0 ? lo[1] : hi[1]));
                V.Add((float)(c[i * 3 + 2] == 0 ? lo[2] : hi[2]));
                N.Add((float)nx); N.Add((float)ny); N.Add((float)nz);
                C.Add((float)col.r); C.Add((float)col.g); C.Add((float)col.b);
                U.Add(tile); U.Add((float)BuilderCatalog.TileLum[tile]);
            }
            I.Add(baseIdx); I.Add(baseIdx + 1); I.Add(baseIdx + 2);
            I.Add(baseIdx); I.Add(baseIdx + 2); I.Add(baseIdx + 3);
        }

        public void Box(Vec3 min, Vec3 max, (double r, double g, double b) col, int tile)
        {
            for (int f = 0; f < 6; f++) Quad(min, max, f, col, tile);
        }

        // Rotated box (piece): corners from centre + basis, faces as quads.
        public void OrientedBox(Vec3 centre, Vec3[] corners,
            (double r, double g, double b) col, int tile)
        {
            // corners indexed by (sx, sy, sz) bits: i = (sx>0?1:0)|(sy>0?2:0)|(sz>0?4:0)
            // Corner bits x=1, y=2, z=4; each quad is a planar loop
            // (winding fixed by the normal check below).
            int[][] quads =
            {
                new[] { 1, 5, 7, 3 }, // +x
                new[] { 0, 2, 6, 4 }, // -x
                new[] { 2, 3, 7, 6 }, // +y
                new[] { 0, 4, 5, 1 }, // -y
                new[] { 4, 6, 7, 5 }, // +z
                new[] { 0, 1, 3, 2 }, // -z
            };
            Vec3[] axes =
            {
                corners[1] - corners[0], corners[2] - corners[0], corners[4] - corners[0],
            };
            for (int f = 0; f < 6; f++)
            {
                int axis = f / 2;
                double sign = f % 2 == 0 ? 1 : -1;
                var n = axes[axis];
                double len = Math.Max(n.Length, 1e-9);
                n = new Vec3(n.X / len * sign, n.Y / len * sign, n.Z / len * sign);
                var q = quads[f];
                // Ensure winding faces outward: cross(b-a, c-a) must agree with n.
                var a = corners[q[0]]; var b = corners[q[1]]; var cc = corners[q[2]];
                var cr = Cross(b - a, cc - a);
                if (cr.X * n.X + cr.Y * n.Y + cr.Z * n.Z < 0)
                    q = new[] { q[0], q[3], q[2], q[1] };
                int baseIdx = V.Count / 3;
                foreach (int ci in q)
                {
                    var p = corners[ci];
                    V.Add((float)p.X); V.Add((float)p.Y); V.Add((float)p.Z);
                    N.Add((float)n.X); N.Add((float)n.Y); N.Add((float)n.Z);
                    C.Add((float)col.r); C.Add((float)col.g); C.Add((float)col.b);
                    U.Add(tile); U.Add((float)BuilderCatalog.TileLum[tile]);
                }
                I.Add(baseIdx); I.Add(baseIdx + 1); I.Add(baseIdx + 2);
                I.Add(baseIdx); I.Add(baseIdx + 2); I.Add(baseIdx + 3);
            }
            _ = centre;
        }

        private static Vec3 Cross(Vec3 a, Vec3 b) => new(
            a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        public MeshData Done() => new()
        {
            Vertices = V.ToArray(), Normals = N.ToArray(), Colors = C.ToArray(),
            Uvs = U.ToArray(), Indices = I.ToArray(),
        };
    }

    private static (double r, double g, double b) ColorOf(string mat, string? paint)
    {
        string hex = paint ?? Catalog.Materials[mat].Color;
        return BuilderCatalog.TryParseHex(hex, out var r, out var g, out var b)
            ? (r, g, b) : (1, 1, 1);
    }

    private static int TileOf(string mat, string? paint) => paint is not null
        ? BuilderCatalog.TileForColor(paint)
        : BuilderCatalog.TileForMaterial(mat);

    public static (Vec3 min, Vec3 max, string type)? DecorBounds(JsonNode? n)
    {
        if (n is not JsonObject d || d["bounds"] is not JsonObject b) return null;
        try
        {
            double baseY = d["pos"]?["y"]?.GetValue<double>() ?? 0;
            return (new Vec3(b["minx"]!.GetValue<double>(), baseY, b["minz"]!.GetValue<double>()),
                    new Vec3(b["maxx"]!.GetValue<double>(), b["top"]!.GetValue<double>(),
                             b["maxz"]!.GetValue<double>()),
                    d["type"]?.GetValue<string>() ?? "");
        }
        catch { return null; }
    }

    public static MeshData BuildChunk(BuildWorld world, ChunkKey chunk, double? hideAboveY = null)
    {
        var acc = new Acc();
        double c = Catalog.Cell;
        bool Hidden(double minY) => hideAboveY is { } cut && minY >= cut;

        // ---- cells: cull + greedy-merge faces per (dir, plane, colour, tile)
        // key: (face, planeCell, colourKey) -> set of (u, v) cell coords
        var faceSets = new Dictionary<(int face, int plane, string key),
            (HashSet<(int u, int v)> cells, (double r, double g, double b) col, int tile)>();
        (int dx, int dy, int dz)[] dirs = { (1,0,0), (-1,0,0), (0,1,0), (0,-1,0), (0,0,1), (0,0,-1) };

        foreach (var (k, cell) in world.Cells)
        {
            var (x, y, z) = BuildWorld.UnK(k);
            if (ChunkOfCell(x, z) != chunk || Hidden(y * c)) continue;
            string? paint = cell.Paint?.GetValue<string>();
            string key = paint ?? cell.Mat;
            var col = ColorOf(cell.Mat, paint);
            int tile = TileOf(cell.Mat, paint);
            int[] p = { x, y, z };
            for (int f = 0; f < 6; f++)
            {
                var (dx, dy, dz) = dirs[f];
                if (world.Cells.ContainsKey(BuildWorld.K(x + dx, y + dy, z + dz))
                    && !Hidden((y + dy) * c))
                    continue; // face buried in neighbour
                int axis = dx != 0 ? 0 : dy != 0 ? 1 : 2;
                int plane = p[axis] + (dx + dy + dz > 0 ? 1 : 0);
                int u = p[(axis + 1) % 3], v = p[(axis + 2) % 3];
                var fk = (f, plane, key);
                if (!faceSets.TryGetValue(fk, out var entry))
                    faceSets[fk] = entry = (new HashSet<(int, int)>(), col, tile);
                entry.cells.Add((u, v));
            }
        }

        foreach (var ((face, plane, _), (cells, col, tile)) in faceSets)
        {
            int axis = face / 2;
            int uAxis = (axis + 1) % 3, vAxis = (axis + 2) % 3;
            while (cells.Count > 0)
            {
                // seed: smallest (v, u)
                (int u, int v) seed = (int.MaxValue, int.MaxValue);
                foreach (var s in cells)
                    if (s.v < seed.v || (s.v == seed.v && s.u < seed.u)) seed = s;
                int w = 1;
                while (cells.Contains((seed.u + w, seed.v))) w++;
                int h = 1;
                bool grow = true;
                while (grow)
                {
                    for (int i = 0; i < w; i++)
                        if (!cells.Contains((seed.u + i, seed.v + h))) { grow = false; break; }
                    if (grow) h++;
                }
                for (int i = 0; i < w; i++)
                    for (int j = 0; j < h; j++)
                        cells.Remove((seed.u + i, seed.v + j));
                double[] lo = new double[3], hi = new double[3];
                lo[axis] = hi[axis] = plane * c;
                lo[uAxis] = seed.u * c; hi[uAxis] = (seed.u + w) * c;
                lo[vAxis] = seed.v * c; hi[vAxis] = (seed.v + h) * c;
                acc.Quad(new Vec3(lo[0], lo[1], lo[2]), new Vec3(hi[0], hi[1], hi[2]),
                         face, col, tile);
            }
        }

        // ---- edge walls: merge contiguous runs (same axis/line/y/material)
        var wallRuns = new Dictionary<(int a, int y, int line, string key),
            (SortedSet<int> along, (double r, double g, double b) col, int tile)>();
        foreach (var (k, wall) in world.Walls)
        {
            var (x, y, z, a) = BuildWorld.UnEK(k);
            if (ChunkOfCell(x, z) != chunk || Hidden(y * c)) continue;
            string? paint = wall.Paint0?.GetValue<string>();
            string key = paint ?? wall.Mat;
            int line = a == 0 ? z : x;
            int along = a == 0 ? x : z;
            var rk = (a, y, line, key);
            if (!wallRuns.TryGetValue(rk, out var entry))
                wallRuns[rk] = entry = (new SortedSet<int>(),
                    ColorOf(wall.Mat, paint), TileOf(wall.Mat, paint));
            entry.along.Add(along);
        }
        double half = world.Thin / 2;
        foreach (var ((a, y, line, _), (along, col, tile)) in wallRuns)
        {
            int start = int.MinValue, prev = int.MinValue;
            void Flush(int s, int e)
            {
                if (s == int.MinValue) return;
                Vec3 min, max;
                if (a == 0)
                {
                    min = new Vec3(s * c, y * c, line * c - half);
                    max = new Vec3((e + 1) * c, (y + 1) * c, line * c + half);
                }
                else
                {
                    min = new Vec3(line * c - half, y * c, s * c);
                    max = new Vec3(line * c + half, (y + 1) * c, (e + 1) * c);
                }
                acc.Box(min, max, col, tile);
            }
            foreach (int t in along)
            {
                if (start == int.MinValue) { start = prev = t; continue; }
                if (t == prev + 1) { prev = t; continue; }
                Flush(start, prev);
                start = prev = t;
            }
            Flush(start, prev);
        }

        // ---- pieces: rotated boxes baked in
        foreach (var (_, p) in world.Pieces)
        {
            if (ChunkOfPoint(p.Pos.X, p.Pos.Z) != chunk) continue;
            var d = Catalog.Pieces[p.DefId];
            if (Hidden(p.Pos.Y - d.Sy / 2)) continue;
            double cy = Math.Cos(p.Yaw), sy = Math.Sin(p.Yaw);
            double cp = Math.Cos(d.Pitch), sp = Math.Sin(d.Pitch);
            var corners = new Vec3[8];
            for (int i = 0; i < 8; i++)
            {
                double lx = ((i & 1) != 0 ? 1 : -1) * d.Sx / 2;
                double ly = ((i & 2) != 0 ? 1 : -1) * d.Sy / 2;
                double lz = ((i & 4) != 0 ? 1 : -1) * d.Sz / 2;
                double y1 = cp * ly - sp * lz, z1 = sp * ly + cp * lz;
                corners[i] = new Vec3(
                    p.Pos.X + cy * lx + sy * z1,
                    p.Pos.Y + y1,
                    p.Pos.Z - sy * lx + cy * z1);
            }
            acc.OrientedBox(p.Pos, corners, ColorOf(p.Mat, null), TileOf(p.Mat, null));
        }

        // ---- decor bounds boxes
        foreach (var n in world.Decor)
        {
            if (DecorBounds(n) is not { } b) continue;
            if (ChunkOfPoint((b.min.X + b.max.X) / 2, (b.min.Z + b.max.Z) / 2) != chunk)
                continue;
            if (Hidden(b.min.Y)) continue;
            string hex = BuilderCatalog.Decor.TryGetValue(b.type, out var def)
                ? def.Color : "#8a6a4a";
            BuilderCatalog.TryParseHex(hex, out var r, out var g, out var bl);
            acc.Box(b.min, b.max, (r, g, bl), BuilderCatalog.TileForColor(hex));
        }

        return acc.Done();
    }
}
