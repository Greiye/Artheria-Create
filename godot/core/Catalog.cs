// Catalog data ported from the JS core (core/catalog.js at repo root, hiatus).
// Pure C#: no Godot types anywhere in core/, so the test project can compile
// these files headless and Delver can vendor them later.
using System.Collections.Generic;

namespace ArtheriaCreate.Core;

public sealed record MaterialDef(string Name, double MaxSupport, double MinSupport,
    double VLoss, double HLoss, int Hp, int Price, string Color, string Look);

public sealed record PieceDef(string Name, string Kind, double Cost,
    double Sx, double Sy, double Sz, double Pitch = 0, bool Passable = false);

public static class Catalog
{
    public const double Cell = 0.5;          // metres per cell, as JS CELL
    public const double DefaultThin = 0.15;  // edge-wall thickness, metres

    // Insertion order matters: serialize() writes mats in this order, matching
    // Object.keys(MATERIALS) in the JS core.
    public static readonly IReadOnlyList<string> MaterialOrder = new[]
        { "wood", "core", "stone", "brick", "plaster", "thatch", "marble", "iron" };

    public static readonly IReadOnlyDictionary<string, MaterialDef> Materials =
        new Dictionary<string, MaterialDef>
    {
        ["wood"]    = new("Wood",       100,  10,  0.03125, 0.05,  100, 4,  "#a87a46", "planks"),
        ["core"]    = new("Core wood",  140,  10,  0.025,   0.04,  180, 7,  "#6f4a2c", "planks"),
        ["stone"]   = new("Stone",      1000, 100, 0.03125, 0.25,  300, 6,  "#9a9c95", "blocks"),
        ["brick"]   = new("Clay brick", 600,  60,  0.03,    0.2,   220, 5,  "#a85a3f", "brick"),
        ["plaster"] = new("Plaster",    300,  30,  0.04,    0.2,   120, 3,  "#e4dccb", "plain"),
        ["thatch"]  = new("Thatch",     60,   6,   0.05,    0.07,  60,  2,  "#c9a75a", "straw"),
        ["marble"]  = new("Marble",     1200, 120, 0.03,    0.3,   400, 12, "#e8eaec", "marble"),
        ["iron"]    = new("Iron",       1500, 20,  0.0175,  0.0175, 500, 15, "#5d636b", "metal"),
    };

    private const double T = 0.2; // piece board thickness
    private static double Hyp(double a, double b) => System.Math.Sqrt(a * a + b * b);
    private static PieceDef Slope(string name, string kind, double run, double rise, double cost) =>
        new(name, kind, cost, 2, T, Hyp(run, rise), Pitch: -System.Math.Atan2(rise, run));

    // Sizes/anchors from core/catalog.js PIECES (incl. parkour pieces).
    // Snaps/anchors are builder-UI data (slice 2); slice 1 needs size + pitch.
    public static readonly IReadOnlyDictionary<string, PieceDef> Pieces =
        new Dictionary<string, PieceDef>
    {
        ["floor"]       = new("Floor 2x2",    "floor", 2, 2, T, 2),
        ["floorS"]      = new("Floor 1x1",    "floor", 1, 1, T, 1),
        ["wall"]        = new("Wall 2x2",     "wall",  2, 2, 2, T),
        ["halfWall"]    = new("Half wall",    "wall",  1, 2, 1, T),
        ["beam"]        = new("Beam 2m",      "beam",  1, 2, T, T),
        ["pole"]        = new("Pole 2m",      "pole",  1, T, 2, T),
        ["poleS"]       = new("Pole 1m",      "pole",  1, T, 1, T),
        ["roof26"]      = Slope("Roof 26", "roof",   2, 1, 2),
        ["roof45"]      = Slope("Roof 45", "roof",   2, 2, 2),
        ["stairs"]      = Slope("Stairs",  "stairs", 2, 2, 2),
        ["balanceBeam"] = new("Balance beam 4m", "beam", 2, 4, T, T),
        ["bar"]         = new("Swing bar 2m",    "beam", 1, 2, 0.08, 0.08),
        ["pipe"]        = new("Pipe 4m",         "beam", 2, 4, 0.12, 0.12),
        ["climbPole"]   = new("Climbing pole 3m", "pole", 1, 0.08, 3, 0.08),
        ["handhold"]    = new("Handhold 2m",     "ledge", 1, 2, 0.2, 0.3),
        ["log"]         = new("Log 2m",          "log", 3, 2, 0.8, 0.8),
        ["roundTower"]  = new("Round tower 4m",  "tower", 60, 4, 3, 4),
        ["zipLine"]     = new("Zip line 8m",     "cable", 2, 0.04, 0.04, Hyp(8, 2),
                              Pitch: -System.Math.Atan2(2, 8), Passable: true),
    };
}
