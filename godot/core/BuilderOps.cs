// Builder placement helpers + cost: pure functions the UI and tests share.
// Grid coordinates are 0.5 m cells (Catalog.Cell); wall drag endpoints are
// grid points (cell corners), as in the online sandbox.
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace ArtheriaCreate.Core;

public static class BuilderOps
{
    /// <summary>Total build cost, same shape as the sandbox readout:
    /// cells/walls per-cell material price, pieces pieceCost, decor price.</summary>
    public static long Cost(BuildWorld world)
    {
        long total = 0;
        foreach (var (_, c) in world.Cells) total += Catalog.Materials[c.Mat].Price;
        foreach (var (_, w) in world.Walls) total += Catalog.Materials[w.Mat].Price;
        foreach (var (_, p) in world.Pieces)
            total += (long)Math.Ceiling(
                Catalog.Pieces[p.DefId].Cost * 2 * Catalog.Materials[p.Mat].Price);
        foreach (var n in world.Decor)
            if (n is JsonObject d && d["type"]?.GetValue<string>() is { } t
                && BuilderCatalog.Decor.TryGetValue(t, out var def))
                total += def.Price;
        return total;
    }

    /// <summary>Edge-wall (thin) or block-wall keys along an axis-aligned run
    /// between grid points (x0,z0)-(x1,z1), heightCells tall from baseY.</summary>
    public static List<NodeKey> WallRunKeys(int x0, int z0, int x1, int z1,
        int baseY, int heightCells, bool thin)
    {
        var keys = new List<NodeKey>();
        if (x0 != x1 && z0 != z1)
        {
            // L-shaped drag: snap to the dominant axis, as the sandbox does.
            if (Math.Abs(x1 - x0) >= Math.Abs(z1 - z0)) z1 = z0; else x1 = x0;
        }
        int dx = Math.Sign(x1 - x0), dz = Math.Sign(z1 - z0);
        int steps = Math.Max(Math.Abs(x1 - x0), Math.Abs(z1 - z0));
        for (int s = 0; s < steps; s++)
        {
            int gx = x0 + dx * s, gz = z0 + dz * s;
            for (int y = 0; y < heightCells; y++)
            {
                if (thin)
                    keys.Add(dx != 0
                        ? NodeKey.Wall(Math.Min(gx, gx + dx), baseY + y, gz, 0)
                        : NodeKey.Wall(gx, baseY + y, Math.Min(gz, gz + dz), 1));
                else
                    keys.Add(NodeKey.Cell(dx != 0 ? Math.Min(gx, gx + dx) : gx,
                                          baseY + y,
                                          dz != 0 ? Math.Min(gz, gz + dz) : gz));
            }
        }
        return keys;
    }

    /// <summary>Room: perimeter walls (thin or block) + one floor layer of
    /// cells inside the grid-point rectangle.</summary>
    public static List<NodeKey> RoomKeys(int x0, int z0, int x1, int z1,
        int baseY, int heightCells, bool thin)
    {
        int xa = Math.Min(x0, x1), xb = Math.Max(x0, x1);
        int za = Math.Min(z0, z1), zb = Math.Max(z0, z1);
        var keys = new List<NodeKey>();
        keys.AddRange(WallRunKeys(xa, za, xb, za, baseY, heightCells, thin));
        keys.AddRange(WallRunKeys(xb, za, xb, zb, baseY, heightCells, thin));
        keys.AddRange(WallRunKeys(xb, zb, xa, zb, baseY, heightCells, thin));
        keys.AddRange(WallRunKeys(xa, zb, xa, za, baseY, heightCells, thin));
        for (int x = xa; x < xb; x++)
            for (int z = za; z < zb; z++)
                keys.Add(NodeKey.Cell(x, baseY - 1, z)); // floor layer under walls
        return keys;
    }

    /// <summary>Stamp cells at origin cell, rotated yawSteps * 90 degrees.</summary>
    public static List<NodeKey> StampKeys(StampDef stamp, int ox, int oy, int oz,
        int yawSteps)
    {
        var keys = new List<NodeKey>();
        for (int x = 0; x < stamp.Sx; x++)
        for (int y = 0; y < stamp.Sy; y++)
        for (int z = 0; z < stamp.Sz; z++)
        {
            if (stamp.Filter is not null && !stamp.Filter(x, y, z)) continue;
            var (rx, rz) = Rotate(x, z, stamp.Sx, stamp.Sz, yawSteps);
            keys.Add(NodeKey.Cell(ox + rx, oy + y, oz + rz));
        }
        return keys;
    }

    private static (int x, int z) Rotate(int x, int z, int sx, int sz, int steps)
    {
        steps = ((steps % 4) + 4) % 4;
        return steps switch
        {
            0 => (x, z),
            1 => (sz - 1 - z, x),
            2 => (sx - 1 - x, sz - 1 - z),
            _ => (z, sx - 1 - x),
        };
    }

    /// <summary>Decor JSON in the JS shape (id assigned by PlaceDecor).</summary>
    public static JsonObject DecorJson(string type, Vec3 pos, double yaw)
    {
        var def = BuilderCatalog.Decor[type];
        double c = Catalog.Cell;
        bool rotated = Math.Abs(Math.Sin(yaw)) > 0.5;
        double w = (rotated ? def.FpD : def.FpW) * c;
        double d = (rotated ? def.FpW : def.FpD) * c;
        double baseY = def.Rule == "wall" ? pos.Y : pos.Y;
        return new JsonObject
        {
            ["type"] = type,
            ["r"] = 0,
            ["pos"] = new JsonObject
                { ["x"] = pos.X, ["y"] = baseY, ["z"] = pos.Z },
            ["yaw"] = yaw,
            ["occ"] = new JsonArray(),
            ["host"] = new JsonObject { ["cells"] = new JsonArray() },
            ["bounds"] = new JsonObject
            {
                ["minx"] = pos.X - w / 2, ["maxx"] = pos.X + w / 2,
                ["minz"] = pos.Z - d / 2, ["maxz"] = pos.Z + d / 2,
                ["top"] = baseY + def.H,
            },
        };
    }

    /// <summary>Ghost validity: every target empty and at least one grounded
    /// or touching existing structure (unsupported placements collapse).</summary>
    public static bool PlacementValid(BuildWorld world, IReadOnlyList<NodeKey> keys)
    {
        if (keys.Count == 0) return false;
        var own = new HashSet<NodeKey>(keys);
        bool supported = false;
        foreach (var k in keys)
        {
            if (world.Has(k)) return false;
            if (world.Grounded(k)) supported = true;
            else if (!supported)
                foreach (var (nk, _) in world.Neighbors(k))
                    if (!own.Contains(nk) && world.Has(nk)) { supported = true; break; }
        }
        return supported;
    }
}
