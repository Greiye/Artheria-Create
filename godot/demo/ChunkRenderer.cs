// Chunk renderer: one MeshInstance3D per 32 m chunk, ONE shared shader
// material for the whole building (vertex colour + Delta atlas tile in UV,
// triplanar world-space sampling — same method as the JS deltaAtlas.js).
// Edits rebuild only dirty chunks. Ghost is a single pooled mesh instance.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using ArtheriaCreate.Core;
using Godot;

namespace ArtheriaCreate.Demo;

public sealed partial class ChunkRenderer : Node3D
{
    private readonly Dictionary<ChunkKey, MeshInstance3D> _chunks = new();
    private readonly ShaderMaterial _material;
    private readonly MeshInstance3D _ghost;
    private readonly ShaderMaterial _ghostMat;
    public int ChunkCount => _chunks.Count;
    public long Triangles { get; private set; }
    public double LastRebuildMs { get; private set; }
    private readonly Dictionary<ChunkKey, int> _chunkTris = new();

    private const string ShaderCode = """
        shader_type spatial;
        render_mode diffuse_lambert, specular_disabled;
        uniform sampler2D atlas : filter_nearest, repeat_disable;
        uniform float atlas_on = 1.0;
        varying vec3 wp;
        varying vec3 wn;
        varying vec3 vcol;
        varying vec2 vtile;
        void vertex() {
            wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
            wn = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
            vcol = COLOR.rgb;
            vtile = UV;
        }
        void fragment() {
            vec3 col = vcol;
            if (atlas_on > 0.5) {
                vec3 an = abs(normalize(wn));
                vec2 p = (an.y > an.x && an.y > an.z) ? wp.xz
                       : (an.x > an.z ? wp.zy : wp.xy);
                vec2 cell = fract(p * 0.5); // one 64px tile per 2 m = 32 texels/m
                float tile = vtile.x;
                vec2 uv = (vec2(mod(tile, 8.0), floor(tile / 8.0)) + cell) / 8.0;
                vec3 sampled = texture(atlas, uv).rgb;
                col *= sampled / max(vtile.y, 0.05); // keep paint colour average
            }
            ALBEDO = col;
            ROUGHNESS = 0.95;
        }
        """;

    public ChunkRenderer()
    {
        _material = new ShaderMaterial
        {
            Shader = new Shader { Code = ShaderCode },
        };
        _material.SetShaderParameter("atlas", MakeAtlasTexture());
        _ghostMat = new ShaderMaterial
        {
            Shader = new Shader
            {
                Code = """
                    shader_type spatial;
                    render_mode unshaded, blend_mix, depth_draw_opaque, cull_disabled;
                    uniform vec4 tint : source_color = vec4(0.2, 1.0, 0.6, 0.45);
                    void fragment() { ALBEDO = tint.rgb; ALPHA = tint.a; }
                    """,
            },
        };
        _ghost = new MeshInstance3D { MaterialOverride = _ghostMat, Visible = false };
        AddChild(_ghost);
    }

    public void SetAtlasOn(bool on) =>
        _material.SetShaderParameter("atlas_on", on ? 1.0f : 0.0f);

    public void RebuildAll(BuildWorld world, double? hideAboveY)
    {
        var sw = Stopwatch.StartNew();
        foreach (var inst in _chunks.Values) inst.QueueFree();
        _chunks.Clear();
        _chunkTris.Clear();
        Triangles = 0;
        foreach (var (chunk, mesh) in MeshBuilder.BuildAll(world, hideAboveY))
            SetChunk(chunk, mesh);
        sw.Stop();
        LastRebuildMs = sw.Elapsed.TotalMilliseconds;
    }

    public void RebuildChunks(BuildWorld world, IEnumerable<ChunkKey> chunks,
        double? hideAboveY)
    {
        var sw = Stopwatch.StartNew();
        foreach (var chunk in chunks)
            SetChunk(chunk, MeshBuilder.BuildChunk(world, chunk, hideAboveY));
        sw.Stop();
        LastRebuildMs = sw.Elapsed.TotalMilliseconds;
    }

    private void SetChunk(ChunkKey chunk, MeshData mesh)
    {
        if (_chunkTris.TryGetValue(chunk, out int old)) Triangles -= old;
        if (mesh.IsEmpty)
        {
            if (_chunks.TryGetValue(chunk, out var dead))
            {
                dead.QueueFree();
                _chunks.Remove(chunk);
            }
            _chunkTris.Remove(chunk);
            return;
        }
        if (!_chunks.TryGetValue(chunk, out var inst))
        {
            inst = new MeshInstance3D { MaterialOverride = _material };
            _chunks[chunk] = inst;
            AddChild(inst);
        }
        inst.Mesh = ToArrayMesh(mesh);
        _chunkTris[chunk] = mesh.Triangles;
        Triangles += mesh.Triangles;
    }

    private static ArrayMesh ToArrayMesh(MeshData m)
    {
        int n = m.Vertices.Length / 3;
        var verts = new Vector3[n];
        var normals = new Vector3[n];
        var colors = new Color[n];
        var uvs = new Vector2[n];
        for (int i = 0; i < n; i++)
        {
            verts[i] = new Vector3(m.Vertices[i * 3], m.Vertices[i * 3 + 1], m.Vertices[i * 3 + 2]);
            normals[i] = new Vector3(m.Normals[i * 3], m.Normals[i * 3 + 1], m.Normals[i * 3 + 2]);
            colors[i] = new Color(m.Colors[i * 3], m.Colors[i * 3 + 1], m.Colors[i * 3 + 2]);
            uvs[i] = new Vector2(m.Uvs[i * 2], m.Uvs[i * 2 + 1]);
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.Color] = colors;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Mesh.ArrayType.Index] = m.Indices;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    // ---- ghost (pooled, rebuilt only when the target changes) ----
    public void SetGhost(IReadOnlyList<(Vector3 min, Vector3 max)> boxes, bool valid)
    {
        if (boxes.Count == 0) { _ghost.Visible = false; return; }
        var verts = new List<Vector3>();
        var indices = new List<int>();
        foreach (var (min, max) in boxes)
        {
            int b = verts.Count;
            for (int i = 0; i < 8; i++)
                verts.Add(new Vector3(
                    (i & 1) != 0 ? max.X : min.X,
                    (i & 2) != 0 ? max.Y : min.Y,
                    (i & 4) != 0 ? max.Z : min.Z));
            int[] quads = { 1,5,7,3, 0,2,6,4, 2,3,7,6, 0,4,5,1, 4,6,7,5, 0,1,3,2 };
            for (int q = 0; q < 6; q++)
            {
                int a = quads[q * 4], bb = quads[q * 4 + 1],
                    c = quads[q * 4 + 2], d = quads[q * 4 + 3];
                indices.AddRange(new[] { b + a, b + bb, b + c, b + a, b + c, b + d });
            }
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        _ghost.Mesh = mesh;
        _ghostMat.SetShaderParameter("tint", valid
            ? new Color(0.2f, 1f, 0.6f, 0.45f)
            : new Color(1f, 0.25f, 0.2f, 0.5f));
        _ghost.Visible = true;
    }

    public void ClearGhost() => _ghost.Visible = false;

    // ---- procedural Delta atlas ----
    // The 512x512 atlas PNG lives at the repo root (Pages); snapshot pushes
    // are text-only, so the Godot build generates an equivalent atlas in
    // code: same 32 tiles, same order, chunky nearest texels. If the PNG is
    // present next to the project (running from the repo), it wins.
    private static Texture2D MakeAtlasTexture()
    {
        string repoPng = System.IO.Path.Combine(
            ProjectSettings.GlobalizePath("res://"), "..", "assets", "textures",
            "delta_atlas.png");
        if (System.IO.File.Exists(repoPng))
        {
            var img = Image.LoadFromFile(repoPng);
            if (img is not null) return ImageTexture.CreateFromImage(img);
        }
        return ImageTexture.CreateFromImage(GenerateAtlas());
    }

    private static readonly Dictionary<string, Color> TileBase = new()
    {
        ["stone_block"] = new(0.62f, 0.62f, 0.60f), ["cracked_stone"] = new(0.55f, 0.54f, 0.52f),
        ["cave_rock"] = new(0.42f, 0.40f, 0.42f), ["cobble_floor"] = new(0.55f, 0.53f, 0.50f),
        ["wood_planks"] = new(0.66f, 0.48f, 0.28f), ["wood_dark"] = new(0.45f, 0.30f, 0.17f),
        ["bark"] = new(0.40f, 0.30f, 0.20f), ["dirt"] = new(0.48f, 0.36f, 0.24f),
        ["moss_ground"] = new(0.35f, 0.52f, 0.28f), ["grass"] = new(0.42f, 0.62f, 0.30f),
        ["plaster"] = new(0.90f, 0.86f, 0.76f), ["roof_tile"] = new(0.62f, 0.34f, 0.24f),
        ["brick"] = new(0.66f, 0.38f, 0.28f), ["metal_grate"] = new(0.42f, 0.44f, 0.48f),
        ["rust_metal"] = new(0.58f, 0.36f, 0.22f), ["iron_plate"] = new(0.48f, 0.50f, 0.55f),
        ["gold"] = new(0.85f, 0.68f, 0.25f), ["rune_stone"] = new(0.45f, 0.48f, 0.55f),
        ["emissive_cyan"] = new(0.25f, 0.85f, 0.90f), ["emissive_amber"] = new(0.95f, 0.65f, 0.20f),
        ["emissive_red"] = new(0.90f, 0.25f, 0.20f), ["cloth_red"] = new(0.62f, 0.22f, 0.24f),
        ["canvas"] = new(0.82f, 0.76f, 0.62f), ["sand"] = new(0.86f, 0.76f, 0.52f),
        ["snow"] = new(0.94f, 0.96f, 0.98f), ["water_teal"] = new(0.20f, 0.55f, 0.58f),
        ["lava"] = new(0.90f, 0.38f, 0.12f), ["bone"] = new(0.88f, 0.84f, 0.72f),
        ["leather"] = new(0.52f, 0.36f, 0.22f), ["thatch"] = new(0.78f, 0.64f, 0.36f),
        ["stone_dark"] = new(0.36f, 0.36f, 0.38f), ["marble"] = new(0.92f, 0.93f, 0.95f),
    };

    private static Image GenerateAtlas()
    {
        var img = Image.CreateEmpty(512, 512, false, Image.Format.Rgb8);
        for (int t = 0; t < 32; t++)
        {
            string name = BuilderCatalog.Tiles[t];
            Color baseCol = TileBase.TryGetValue(name, out var bc) ? bc : Colors.Gray;
            int ox = (t % 8) * 64, oy = (t / 8) * 64;
            for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                // deterministic per-texel hash variation, chunky 4px cells
                int hx = x / 4, hy = y / 4;
                uint h = (uint)(hx * 374761393 + hy * 668265263 + t * 2246822519u);
                h = (h ^ (h >> 13)) * 1274126177u;
                float v = 0.82f + ((h >> 8) & 255) / 255f * 0.36f;
                if (name.Contains("plank") || name == "bark" || name == "thatch")
                    v *= (y % 16 < 2) ? 0.62f : 1f;              // board / straw rows
                else if (name is "brick" or "stone_block" or "cracked_stone")
                    v *= (y % 16 < 2 || (x + (y / 16 % 2) * 16) % 32 < 2) ? 0.66f : 1f;
                else if (name is "cobble_floor" or "cave_rock")
                    v *= (x % 16 < 2 || y % 16 < 2) ? 0.7f : 1f;
                else if (name.Contains("metal") || name == "iron_plate")
                    v *= (x % 32 < 2 || y % 32 < 2) ? 0.72f : 1f; // plate seams
                img.SetPixel(ox + x, oy + y, new Color(
                    Math.Clamp(baseCol.R * v, 0, 1),
                    Math.Clamp(baseCol.G * v, 0, 1),
                    Math.Clamp(baseCol.B * v, 0, 1)));
            }
        }
        return img;
    }
}
