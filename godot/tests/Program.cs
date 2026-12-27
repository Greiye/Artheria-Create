// Slice-1 tests: round-trip the two Artheria: Delver fixtures and exercise
// support/collapse/undo/export validation. Plain console asserts, no test
// framework dependency. Exit code 0 = all pass.
// Fixtures copied from Artheria-Delver demo/buildings/ (2026-12-26).
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using ArtheriaCreate.Core;

int pass = 0, fail = 0;
void Check(bool ok, string name)
{
    if (ok) { pass++; Console.WriteLine($"PASS {name}"); }
    else { fail++; Console.WriteLine($"FAIL {name}"); }
}

// Semantic JSON equality: object key order ignored, array order significant,
// numbers compared by value. (Field order in our export matches the JS
// writer, but cell/wall iteration order is dictionary order, so byte
// equality is not claimed.)
bool JsonEqual(JsonNode? a, JsonNode? b)
{
    if (a is null || b is null) return a is null && b is null;
    if (a is JsonObject oa && b is JsonObject ob)
        return oa.Count == ob.Count && oa.All(kv => ob.TryGetPropertyValue(kv.Key, out var v) && JsonEqual(kv.Value, v));
    if (a is JsonArray aa && b is JsonArray ab)
    {
        if (aa.Count != ab.Count) return false;
        // cells/walls/pieces arrays: order-insensitive via sorted text
        var sa = aa.Select(n => n?.ToJsonString() ?? "null").OrderBy(s => s).ToList();
        var sb = ab.Select(n => n?.ToJsonString() ?? "null").OrderBy(s => s).ToList();
        if (sa.SequenceEqual(sb)) return true;
        return aa.Zip(ab).All(p => JsonEqual(p.First, p.Second));
    }
    if (a is JsonValue va && b is JsonValue vb)
    {
        if (va.TryGetValue<double>(out var da) && vb.TryGetValue<double>(out var db))
            return Math.Abs(da - db) < 1e-9;
        return va.ToJsonString() == vb.ToJsonString();
    }
    return false;
}

string fixtureDir = Path.Combine(AppContext.BaseDirectory, "fixtures");
foreach (var file in new[] { "parkour-yard.building.json", "tavern.building.json" })
{
    string json = File.ReadAllText(Path.Combine(fixtureDir, file));
    var original = JsonNode.Parse(json);
    var data = BuildingExport.Parse(json);
    Check(data.World.Cells.Count > 0, $"{file}: loads cells ({data.World.Cells.Count})");
    foreach (var target in new[] { ExportTarget.Delver, ExportTarget.IronSparrow })
    {
        var exported = BuildingExport.ToBuildingFile(data, target);
        Check(JsonEqual(original, exported), $"{file}: round-trip semantic-equal for {target}");
    }
    // Re-parse the export and re-export: stable fixed point.
    var again = BuildingExport.Parse(BuildingExport.ExportJson(data, ExportTarget.Delver));
    Check(JsonEqual(original, BuildingExport.ToBuildingFile(again, ExportTarget.Delver)),
        $"{file}: second round-trip stable");
}

// Support + collapse: grounded column stands, floating block falls.
{
    var w = new BuildWorld();
    var col = Enumerable.Range(0, 6).Select(y => NodeKey.Cell(0, y, 0)).ToList();
    var collapsed = w.Place(col, "wood");
    Check(collapsed.Count == 0 && w.Cells.Count == 6, "support: grounded column stands");
    Check(w.Ratio(NodeKey.Cell(0, 0, 0)) == 1, "support: grounded ratio 1");
    var fell = w.Place(new[] { NodeKey.Cell(10, 10, 10) }, "wood");
    Check(fell.Count == 1 && !w.Has(NodeKey.Cell(10, 10, 10)), "collapse: floating block falls");
    // JS undo semantics: one record per edit, undo returns to the pre-edit
    // state (block never placed), redo reapplies place+collapse.
    Check(w.Undo() && !w.Has(NodeKey.Cell(10, 10, 10)) && w.Cells.Count == 6, "undo: back to pre-place state");
    Check(w.Redo() && !w.Has(NodeKey.Cell(10, 10, 10)), "redo: collapse reapplied");
    w.Carve(new[] { NodeKey.Cell(0, 0, 0) });
    Check(w.Cells.Count == 0, $"collapse: carving base drops whole column (left {w.Cells.Count})");
    Check(w.Undo() && w.Cells.Count == 6, "undo: carve + collapse restored as one step");
}

// Edge walls + pieces survive serialize/load.
{
    var w = new BuildWorld();
    w.Place(new[] { NodeKey.Wall(0, 0, 0, 0), NodeKey.Wall(0, 1, 0, 0), NodeKey.Cell(0, 0, 0) }, "plaster");
    int pid = w.PlacePiece("beam", "wood", new Vec3(0.5, 0.1, 0.5));
    Check(pid > 0 && w.Pieces.Count == 1, "pieces: grounded beam placed");
    var w2 = new BuildWorld();
    w2.Load(w.Serialize());
    Check(w2.Walls.Count == 2 && w2.Cells.Count == 1 && w2.Pieces.Count == 1,
        "serialize/load: walls+cells+pieces preserved");
    Check(JsonEqual(w.Serialize(), w2.Serialize()), "serialize/load: semantic-equal");
}

// Export validation + metadata.
{
    var data = new BuildingFileData { Name = "Test hut", Front = "-z", Vines = 2, Districts = new() { "residential" } };
    data.World.Place(new[] { NodeKey.Cell(0, 0, 0) }, "stone");
    var file = BuildingExport.ToBuildingFile(data, ExportTarget.IronSparrow);
    Check(file["format"]!.GetValue<string>() == "iron-sparrow-building"
          && file["districts"] is JsonArray && file["vines"]!.GetValue<double>() == 2,
        "export: Iron Sparrow metadata written");
    Check(BuildingExport.BuildingFileName("Burgh tenement") == "burgh-tenement.building.json",
        "export: file name slug");
    bool threw = false;
    try { BuildingExport.ToBuildingFile(new BuildingFileData { Name = "x" }, ExportTarget.Delver); }
    catch (InvalidOperationException) { threw = true; }
    Check(threw, "export: empty world rejected");
    threw = false;
    try
    {
        var bad = new BuildingFileData { Name = "x", Districts = new() { "nowhere" } };
        bad.World.Place(new[] { NodeKey.Cell(0, 0, 0) }, "stone");
        BuildingExport.ToBuildingFile(bad, ExportTarget.IronSparrow);
    }
    catch (InvalidOperationException) { threw = true; }
    Check(threw, "export: unknown district rejected");
}

// Bare build-world save parses (Delver reader accepts it too).
{
    var w = new BuildWorld();
    w.Place(new[] { NodeKey.Cell(0, 0, 0) }, "brick");
    var data = BuildingExport.Parse(w.Serialize().ToJsonString());
    Check(data.World.Cells.Count == 1, "parse: bare build-world save");
}

Console.WriteLine($"\n{pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
