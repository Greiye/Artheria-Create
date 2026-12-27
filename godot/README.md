# Artheria Create (Godot)

Standalone Godot version of the building module. The JS sandbox at the repo
root stays as-is on GitHub Pages (hiatus); this `godot/` project is the
developed version. It exports to **Artheria: Delver** and **Iron Sparrow**
through the shared building-file contract.

## Run

- Open this folder in Godot 4.8 (.NET/mono build) and run, or:
  `godot --path godot/`
- Viewer only for now: drag = orbit, wheel = zoom, `1` = parkour yard
  fixture, `2` = tavern fixture, `-- --building=<path>` loads another
  `.building.json`.
- Tests (headless, no Godot needed):
  `dotnet run --project godot/tests -c Release`

## Slice status

**Slice 1 — core + export proof (this).**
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
- No decor placement/host-fall, wiring, stamps, snapping, or editing UI.

**Next:** slice 2 builder UI (ghost preview, place/carve/paint, walls,
pieces, decor, walls-down, save/load, export buttons); slice 3 roofs,
blueprints, terrain, electrical, pawn builder; slice 4 walk mode.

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
