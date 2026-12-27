// Builder catalog data for slice 2: decor, stamps, Delta atlas tiles.
// Ported from the JS core (core/catalog.js + adapters/three/deltaAtlas.js at
// repo root, hiatus). Pure C#, no Godot types.
using System;
using System.Collections.Generic;

namespace ArtheriaCreate.Core;

public sealed record DecorDef(string Name, string Rule, int FpW, int FpD,
    double H, int Price, string Color);

public sealed record StampDef(string Name, int Sx, int Sy, int Sz,
    Func<int, int, int, bool>? Filter = null, string Group = "blocks");

public static class BuilderCatalog
{
    // Floor/wall/ceiling/surface decor from JS DECOR (electrical omitted:
    // Power tab is slice 3). Colour is the proxy-box tint until GLB props.
    public static readonly IReadOnlyDictionary<string, DecorDef> Decor =
        new Dictionary<string, DecorDef>
    {
        ["table"]     = new("Table", "floor", 2, 2, 0.78, 40, "#8a6238"),
        ["chair"]     = new("Chair", "floor", 1, 1, 0.95, 20, "#7a5630"),
        ["bed"]       = new("Bed", "floor", 2, 4, 0.6, 90, "#7a4a5a"),
        ["chest"]     = new("Chest", "floor", 2, 1, 0.5, 35, "#6f4a2c"),
        ["barrel"]    = new("Barrel", "floor", 1, 1, 0.9, 15, "#8a6a4a"),
        ["bookshelf"] = new("Bookshelf", "floor", 2, 1, 1.9, 60, "#5d4028"),
        ["rug"]       = new("Rug", "floor", 4, 3, 0.02, 30, "#8a3a3a"),
        ["hearth"]    = new("Hearth", "floor", 2, 2, 1.0, 80, "#6a6a6a"),
        ["workbench"] = new("Workbench", "floor", 3, 2, 0.9, 50, "#7d5c36"),
        ["fern"]      = new("Potted fern", "floor", 1, 1, 0.9, 15, "#3f7a3a"),
        ["torch"]     = new("Torch", "wall", 1, 1, 0.5, 5, "#c98a3a"),
        ["banner"]    = new("Banner", "wall", 1, 1, 1.4, 25, "#8a2f3a"),
        ["painting"]  = new("Painting", "wall", 1, 1, 0.6, 45, "#4a5a7a"),
        ["lantern"]   = new("Lantern", "ceiling", 1, 1, 0.55, 20, "#c9a44a"),
        ["candle"]    = new("Candle", "surface", 1, 1, 0.2, 3, "#e8dcc0"),
        ["mug"]       = new("Mug", "surface", 1, 1, 0.12, 2, "#9a5a3a"),
        ["books"]     = new("Books", "surface", 1, 1, 0.15, 6, "#5a4a7a"),
        ["pot"]       = new("Small plant", "surface", 1, 1, 0.3, 5, "#4a7a44"),
    };

    // Cell stamps from JS STAMPS + PARKOUR_STAMPS (sizes in 0.5 m cells).
    public static readonly IReadOnlyDictionary<string, StampDef> Stamps =
        new Dictionary<string, StampDef>
    {
        ["b05"]    = new("Block 0.5", 1, 1, 1),
        ["b1"]     = new("Block 1", 2, 2, 2),
        ["b2"]     = new("Block 2", 4, 4, 4),
        ["slab"]   = new("Floor 2x2", 4, 1, 4),
        ["wallStamp"] = new("Wall 2x3", 4, 6, 1),
        ["pillar"] = new("Pillar 3m", 1, 6, 1),
        ["beamStamp"] = new("Beam 2m", 4, 1, 1),
        ["stairsStamp"] = new("Stairs", 4, 4, 4, (x, y, z) => y <= z),
        ["roofStamp"] = new("Roof slope", 4, 4, 4, (x, y, z) => y == z || y == z - 1),
        ["lowWall"]     = new("Low wall 1m", 4, 2, 1, Group: "parkour"),
        ["vaultBox"]    = new("Vault box", 4, 2, 2, Group: "parkour"),
        ["midWall"]     = new("Wall 2m", 4, 4, 1, Group: "parkour"),
        ["highWall"]    = new("High wall 4m", 4, 8, 1, Group: "parkour"),
        ["ledgeWall"]   = new("Ledge wall 6m", 6, 12, 2,
            (x, y, z) => z == 0 || (y != 6 && y != 9), "parkour"),
        ["runWall"]     = new("Run wall 6m", 12, 6, 1, Group: "parkour"),
        ["slideGate"]   = new("Slide gate", 6, 4, 1,
            (x, y, z) => y >= 2 || x == 0 || x == 5, "parkour"),
        ["vaultWindow"] = new("Vault window", 6, 7, 1,
            (x, y, z) => y < 2 || y > 4 || x < 2 || x > 3, "parkour"),
        ["post"]        = new("Post 1m", 1, 2, 1, Group: "parkour"),
    };

    // Delta atlas: 8x8 tiles of 64px, same order/luminance as deltaAtlas.js.
    public static readonly string[] Tiles =
    {
        "stone_block", "cracked_stone", "cave_rock", "cobble_floor", "wood_planks", "wood_dark", "bark", "dirt",
        "moss_ground", "grass", "plaster", "roof_tile", "brick", "metal_grate", "rust_metal", "iron_plate",
        "gold", "rune_stone", "emissive_cyan", "emissive_amber", "emissive_red", "cloth_red", "canvas", "sand",
        "snow", "water_teal", "lava", "bone", "leather", "thatch", "stone_dark", "marble",
    };

    public static readonly double[] TileLum =
    {
        0.401, 0.352, 0.259, 0.321, 0.337, 0.229, 0.249, 0.288,
        0.338, 0.428, 0.614, 0.352, 0.332, 0.319, 0.318, 0.414,
        0.530, 0.323, 0.270, 0.264, 0.174, 0.244, 0.580, 0.673,
        0.863, 0.369, 0.301, 0.744, 0.295, 0.483, 0.239, 0.779,
    };

    private static readonly Dictionary<string, string> LookTile = new()
    {
        ["planks"] = "wood_planks", ["blocks"] = "stone_block", ["brick"] = "brick",
        ["plain"] = "plaster", ["straw"] = "thatch", ["marble"] = "marble",
        ["metal"] = "iron_plate",
    };

    public static int TileIndex(string name)
    {
        int i = Array.IndexOf(Tiles, name);
        return i < 0 ? 0 : i;
    }

    public static int TileForMaterial(string mat) =>
        Catalog.Materials.TryGetValue(mat, out var d) && LookTile.TryGetValue(d.Look, out var t)
            ? TileIndex(t) : 0;

    /// <summary>Tile for a flat hex colour, by hue family (port of tileForColor).</summary>
    public static int TileForColor(string css)
    {
        if (!TryParseHex(css, out double r, out double g, out double b))
            return TileIndex("stone_block");
        double lum = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        double sat = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
        string tile;
        if (sat > 0.35 && (lum > 0.62 || (r > 0.93 && g < 0.5)))
            tile = g > r ? "emissive_cyan" : "emissive_amber";
        else if (g > r * 1.25 && g > b * 1.25) tile = lum > 0.3 ? "grass" : "moss_ground";
        else if (b > r * 1.3 && b > g * 1.15) tile = "water_teal";
        else if (r > b * 1.6 && g > r * 0.72 && lum > 0.45) tile = "gold";
        else if (r > g * 2.2 && r > b * 1.7) tile = "cloth_red";
        else if (r > b * 1.45 && r >= g) tile = lum < 0.22 ? "wood_dark" : "wood_planks";
        else if (lum < 0.14) tile = "cave_rock";
        else if (lum < 0.24) tile = "stone_dark";
        else if (lum > 0.72) tile = "marble";
        else tile = "stone_block";
        return TileIndex(tile);
    }

    public static bool TryParseHex(string? css, out double r, out double g, out double b)
    {
        r = g = b = 0;
        if (css is null) return false;
        css = css.TrimStart('#');
        if (css.Length != 6 || !int.TryParse(css,
                System.Globalization.NumberStyles.HexNumber, null, out int n))
            return false;
        r = ((n >> 16) & 255) / 255.0;
        g = ((n >> 8) & 255) / 255.0;
        b = (n & 255) / 255.0;
        return true;
    }
}
