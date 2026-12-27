# Artheria Create (Godot)

Standalone Godot version of the building module. The JS sandbox at the repo
root stays as-is on GitHub Pages (hiatus); this `godot/` project is the
developed version. It exports to **Artheria: Delver** and **Iron Sparrow**
through the shared building-file contract.

## Run

- Open this folder in Godot 4.8 (.NET/mono build) and run, or:
  `godot --path godot/`
- Opens on a seed house plot. Right/middle drag = orbit, wheel = zoom,
  WASD = pan, Q/E = rotate camera, R = rotate tool, Ctrl+Z/Y = undo/redo,
  `0` seed, `1` parkour yard, `2` tavern, `-- --building=<path>` loads
  another `.building.json`.
- Bottom dock mirrors the online sandbox: Build (Structure/Blocks/Parkour),
  Edit (paint/replace/carve), Furnish; Terrain/Power/Generate are present
  but disabled (slice 3). Wall/room drag between grid points; stamps,
  pieces and decor click-place with a valid/invalid ghost. Material
  swatches, wall height 1-4 m, thin/block thickness. Top bar: undo/redo,
  walls-down, textures toggle, cost, Save/Load (build-world v3 JSON),
  Export building (Delver / Iron Sparrow, name/front/district fields).
- Tests (headless, no Godot needed):
  `dotnet run --project godot/tests -c Release`

## Slice status

**Slice 1 — core + export proof.**
- `core/` pure C# (no Godot types): cells, edge walls, pieces, one support
  graph with collapse, undo/redo, `build-world` v3 load/serialize with the
  same field names as the JS core. Decor/markers/roofs and unmodelled fields
  (terrain, wires, power, fittings, decorDefs) are preserved verbatim.
- `core/BuildingExport.cs`: `iron-sparrow-building` v1 wrapper for both
  targets. Delver reads markers/props/fittings; Iron Sparrow reads
  name/front/districts/weight/vines. One file stays valid for either game.
- Round-trip tests load both Delver fixtures
  (`tests/fixtures/`, copied from Artheria-Delver `demo/buildings/`),
  re-export for both targets, and check semantic JSON equality (key order
  ignored, numbers by value; byte equality not claimed — dictionary
  iteration order differs from the JS writer).
- `demo/` minimal viewer: merged box mesh per material, pieces as boxes,
  decor as bounds boxes, orbit camera. Flat material colours; Delta atlas
  and GLB props come with the builder UI.

Known slice-1 simplifications vs the JS core:
- Flat ground at y=0 for grounding (terrain heightfield not ported yet;
  terrain data in saves round-trips untouched).
- Piece contact via fattened AABBs, not OBB separating-axis tests.
- Load does not settle/collapse (files load as authored); edits do settle.
- No decor host-fall, wiring, piece snapping, or smooth-roof editing yet.

**Slice 2 — builder (this).**
- Full builder UI above; seed house plot; decor placement (proxy boxes,
  GLB props later); paint/replace/carve; walls-down; save/load/export.
- Delta atlas texturing: one shared shader material, vertex colour +
  atlas tile in UV, triplanar world-space sampling at 32 texels/m (same
  method as JS `deltaAtlas.js`). The atlas PNG at the repo root is loaded
  when running from the repo; otherwise an equivalent 32-tile atlas is
  generated in code (snapshot pushes are text-only, so no PNG copy in
  `godot/` yet). Textures toggle = flat-colour fallback.
- Performance design: one merged mesh per 32 m chunk, cell faces culled
  and greedy-merged, edge walls merged into runs, pieces/decor baked in.
  Edits rebuild only dirty chunks; ghost is one pooled mesh; camera/ghost
  update allocates nothing per frame.

### Benchmarks (slice 2, this VM)

Headless core mesh build (`dotnet run --project godot/tests -c Release`,
PERF lines; timings vary with machine load):

| Scene | Cells+walls | Chunk meshes (draw calls) | Triangles | Full mesh build | Worst dirty-chunk rebuild |
|---|---|---|---|---|---|
| Tavern fixture | 10,164 + 3,706 | 6 | 3,712 | ~15-55 ms | ~3.7 ms |
| Parkour yard | 1,470 + 1,662 | 3 | 4,838 | ~30-90 ms | ~4.0 ms |
| Seed house | 258 + 380 | 4 | 1,100 | <1 ms edit rebuild | — |

Whole-scene draw calls in-engine (xvfb, OpenGL software renderer,
1280x720, incl. UI + shadow pass): seed 118, tavern 121, yard 111 —
the building itself is the chunk count above plus ground/trees/ghost;
the rest is UI canvas items and shadow rendering. Frame ms under
software GL (~280-380 ms) is not representative of a real GPU; mesh
counts above are the portable numbers. For comparison the online
sandbox rendered the tavern shell as ~120 boxes / ~1.4k tris at
25 draw calls (one mesh per colour) before decor/pieces; slice 2
renders the whole tavern (cells+walls+decor) in 6 chunk meshes.

**Next:** slice 3 roofs (smooth prism), blueprints, terrain, electrical,
pawn builder; slice 4 walk mode.

## Export contract

```json
{
  "format": "iron-sparrow-building", "version": 1,
  "name": "Tavern", "front": "-z", "weight": 1, "vines": 0,
  "districts": ["residential"],
  "world": { "format": "build-world", "version": 3, "cell": 0.5, "thin": 0.15,
             "mats": ["wood", "..."], "cells": [[x,y,z,matIdx]],
             "walls": [[x,y,z,axis,matIdx]],
             "pieces": [[id,"beam",matIdx,x,y,z,yaw]],
             "decor": [], "markers": [] }
}
```

Optional wrapper fields (`power`, `fittings`, `decorDefs`, `roofs`) and
optional world fields (`roofs`, `wires`, `wired`, `terrain`) pass through
unchanged. Readers centre the footprint, ground the lowest point, and turn
`front` toward the street.
