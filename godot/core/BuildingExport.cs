// Building-file export/import: iron-sparrow-building v1 wrapping build-world v3,
// the shared contract both Artheria: Delver and Iron Sparrow already read
// (JS reference: core/BuildingFile.js at repo root, hiatus).
//
// One wrapper format, two targets:
//  - Delver reads markers/props/fittings from the same file (its reader:
//    Artheria-Delver addons/building_module/BuildingFile.cs).
//  - Iron Sparrow reads name/front/districts/weight/vines metadata and
//    places the building in its grid wards.
// Unknown wrapper fields (power, fittings, decorDefs, roofs, ...) are
// preserved verbatim so a loaded file re-exports whole.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ArtheriaCreate.Core;

public enum ExportTarget { Delver, IronSparrow }

public sealed class BuildingFileData
{
    public string Name = "building";
    public string Front = "-z";
    public double Weight = 1;
    public double? Vines;
    public List<string>? Districts;
    public BuildWorld World = new();
    /// <summary>Wrapper fields slice 1 does not model (power/fittings/decorDefs/roofs/...).</summary>
    public JsonObject ExtraFields = new();
}

public static class BuildingExport
{
    public const string Format = "iron-sparrow-building";
    public const int Version = 1;
    public static readonly string[] Districts = { "downtown", "market", "industrial", "residential", "ruined" };
    public static readonly string[] Fronts = { "-z", "+z", "-x", "+x" };
    private static readonly Dictionary<string, string> SideFront =
        new() { ["n"] = "-z", ["s"] = "+z", ["w"] = "-x", ["e"] = "+x" };

    public static BuildingFileData Parse(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject
                   ?? throw new FormatException("Not a building file");
        return Parse(root);
    }

    public static BuildingFileData Parse(JsonObject root)
    {
        var data = new BuildingFileData();
        JsonObject worldJson;
        if (root["format"]?.GetValue<string>() == Format)
        {
            data.Name = root["name"]?.GetValue<string>() ?? "building";
            data.Front = root["front"]?.GetValue<string>() ?? "-z";
            data.Weight = root["weight"]?.GetValue<double>() ?? 1;
            data.Vines = root["vines"]?.GetValue<double>();
            data.Districts = (root["districts"] as JsonArray)
                ?.Select(n => n!.GetValue<string>()).ToList();
            worldJson = root["world"] as JsonObject
                        ?? throw new FormatException("Building file has no world");
            var known = new HashSet<string>
                { "format", "version", "name", "front", "weight", "vines", "districts", "world" };
            foreach (var (key, value) in root)
                if (!known.Contains(key)) data.ExtraFields[key] = value?.DeepClone();
        }
        else if (root["format"]?.GetValue<string>() == "build-world")
        {
            worldJson = root; // bare save, as Delver's reader also accepts
        }
        else throw new FormatException("Not a building file or a build-world save");

        if (worldJson["format"]?.GetValue<string>() != "build-world")
            throw new FormatException("World is not a build-world save");
        int version = worldJson["version"]?.GetValue<int>() ?? 0;
        if (version > 3)
            throw new FormatException($"build-world version {version} is newer than this reader (3)");
        data.World.Load(worldJson);
        return data;
    }

    /// <summary>Door side from the entrance marker, else null.
    /// (JS also guesses from doorway geometry; slice 1 keeps the marker rule.)</summary>
    public static string? GuessFront(BuildWorld world)
    {
        foreach (var n in world.Markers)
            if (n is JsonObject m && m["kind"]?.GetValue<string>() == "entrance"
                && m["side"]?.GetValue<string>() is { } side
                && SideFront.TryGetValue(side, out var front))
                return front;
        return null;
    }

    public static JsonObject ToBuildingFile(BuildingFileData data, ExportTarget target)
    {
        var world = data.World;
        if (world.Cells.Count == 0 && world.Walls.Count == 0 && world.Pieces.Count == 0)
            throw new InvalidOperationException("Nothing to export: no blocks, walls or pieces");
        string name = data.Name.Trim();
        if (name.Length == 0) throw new InvalidOperationException("Give the building a name");
        string front = string.IsNullOrEmpty(data.Front) ? GuessFront(world) ?? "-z" : data.Front;
        if (!Fronts.Contains(front))
            throw new InvalidOperationException($"Front must be one of {string.Join(" ", Fronts)}");
        if (!(data.Weight > 0 && data.Weight <= 100))
            throw new InvalidOperationException("Weight must be above 0 and at most 100");
        if (data.Vines is { } vn && !(vn >= 0 && vn <= 2))
            throw new InvalidOperationException("Vines must be from 0 to 2");
        var districts = data.Districts is { Count: > 0 }
            ? data.Districts.Distinct().ToList() : null;
        if (districts is not null)
            foreach (var d in districts)
                if (!Districts.Contains(d))
                    throw new InvalidOperationException($"Unknown district \"{d}\"");

        var file = new JsonObject
        {
            ["format"] = Format,
            ["version"] = Version,
            ["name"] = name,
        };
        // Iron Sparrow placement metadata. Delver's reader ignores districts/
        // weight/vines, but writing them for both keeps one file valid for
        // either game — that is the point of the shared contract.
        if (districts is not null)
            file["districts"] = new JsonArray(districts.Select(d => (JsonNode)JsonValue.Create(d)).ToArray());
        file["front"] = front;
        file["weight"] = data.Weight;
        if (data.Vines is not null) file["vines"] = data.Vines.Value;
        file["world"] = world.Serialize();
        foreach (var (key, value) in data.ExtraFields)
            file[key] = value?.DeepClone();
        _ = target; // both targets share the wrapper in slice 1; see header
        return file;
    }

    public static string ExportJson(BuildingFileData data, ExportTarget target) =>
        ToBuildingFile(data, target).ToJsonString(new JsonSerializerOptions { WriteIndented = false });

    /// <summary>"Burgh tenement" -> "burgh-tenement.building.json", as JS.</summary>
    public static string BuildingFileName(string name)
    {
        var slug = new string(name.ToLowerInvariant()
            .Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '-').ToArray());
        while (slug.Contains("--")) slug = slug.Replace("--", "-");
        slug = slug.Trim('-');
        return (slug.Length == 0 ? "building" : slug) + ".building.json";
    }
}
