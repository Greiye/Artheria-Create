// Delta-style texture atlas (Michael, 2026-12-26): one 512x512 PNG,
// 8x8 grid of 64px tiles, chunky nearest-neighbour texels at a uniform
// 32 texels/metre (one tile per 2 m), albedo only. Same atlas + spec as
// Parkour-Movement (docs/delta-texture-style.md there); generator:
// tools/make_delta_atlas.py, asset: assets/textures/delta_atlas.png.
//
// World-space triplanar sampling is injected into MeshStandardMaterial via
// onBeforeCompile, so instanced blocks/walls, pieces, decor and roofs all
// share materials and draw calls are unchanged. The sampled tile is divided
// by its average luminance, so material colour / instance colour (paint,
// integrity, overlay) keeps its exact average and the tile adds pattern.

export const TILES = [
  'stone_block', 'cracked_stone', 'cave_rock', 'cobble_floor', 'wood_planks', 'wood_dark', 'bark', 'dirt',
  'moss_ground', 'grass', 'plaster', 'roof_tile', 'brick', 'metal_grate', 'rust_metal', 'iron_plate',
  'gold', 'rune_stone', 'emissive_cyan', 'emissive_amber', 'emissive_red', 'cloth_red', 'canvas', 'sand',
  'snow', 'water_teal', 'lava', 'bone', 'leather', 'thatch', 'stone_dark', 'marble',
];

// Average tile luminance (printed by tools/make_delta_atlas.py).
export const TILE_LUM = [
  0.401, 0.352, 0.259, 0.321, 0.337, 0.229, 0.249, 0.288,
  0.338, 0.428, 0.614, 0.352, 0.332, 0.319, 0.318, 0.414,
  0.530, 0.323, 0.270, 0.264, 0.174, 0.244, 0.580, 0.673,
  0.863, 0.369, 0.301, 0.744, 0.295, 0.483, 0.239, 0.779,
];

// catalog material `look` -> atlas tile
export const LOOK_TILE = {
  planks: 'wood_planks', blocks: 'stone_block', brick: 'brick',
  plain: 'plaster', straw: 'thatch', marble: 'marble', metal: 'iron_plate',
};

export const tileIndex = name => Math.max(0, TILES.indexOf(name));

/** Tile for a flat css colour, by hue family (mirrors Godot DeltaTextures.Paint). */
export function tileForColor(css) {
  const n = parseInt(String(css).replace('#', ''), 16);
  if (Number.isNaN(n)) return 'stone_block';
  const r = (n >> 16 & 255) / 255, g = (n >> 8 & 255) / 255, b = (n & 255) / 255;
  const lum = 0.2126 * r + 0.7152 * g + 0.0722 * b;
  const sat = Math.max(r, g, b) - Math.min(r, g, b);
  if (sat > 0.35 && (lum > 0.62 || (r > 0.93 && g < 0.5))) return g > r ? 'emissive_cyan' : 'emissive_amber';
  if (g > r * 1.25 && g > b * 1.25) return lum > 0.3 ? 'grass' : 'moss_ground';
  if (b > r * 1.3 && b > g * 1.15) return 'water_teal';
  if (r > b * 1.6 && g > r * 0.72 && lum > 0.45) return 'gold';
  if (r > g * 2.2 && r > b * 1.7) return 'cloth_red';
  if (r > b * 1.45 && r >= g) return lum < 0.22 ? 'wood_dark' : 'wood_planks';
  if (lum < 0.14) return 'cave_rock';
  if (lum < 0.24) return 'stone_dark';
  if (lum > 0.72) return 'marble';
  return 'stone_block';
}

/**
 * Patch a MeshStandardMaterial (must have .map set) to sample one atlas tile
 * in world space. uniforms: uTile (vec2 grid cell), uTileLum, uAtlasOn
 * (0 = flat colour, map not sampled at all; before load / on load failure).
 */
export function patchAtlasMaterial(mat, tileName, shared) {
  const i = tileIndex(tileName);
  mat.onBeforeCompile = shader => {
    shader.uniforms.uTile = { value: { x: i % 8, y: Math.floor(i / 8) } };
    shader.uniforms.uTileLum = { value: TILE_LUM[i] };
    shader.uniforms.uAtlasOn = shared.on;
    shader.vertexShader = shader.vertexShader
      .replace('#include <common>', '#include <common>\nvarying vec3 vAtlasWp;\nvarying vec3 vAtlasWn;')
      .replace('#include <begin_vertex>', `#include <begin_vertex>
        #ifdef USE_INSTANCING
          vAtlasWp = (modelMatrix * instanceMatrix * vec4(position, 1.0)).xyz;
          vAtlasWn = normalize(mat3(modelMatrix) * mat3(instanceMatrix) * normal);
        #else
          vAtlasWp = (modelMatrix * vec4(position, 1.0)).xyz;
          vAtlasWn = normalize(mat3(modelMatrix) * normal);
        #endif`);
    shader.fragmentShader = shader.fragmentShader
      .replace('#include <common>', `#include <common>
        varying vec3 vAtlasWp; varying vec3 vAtlasWn;
        uniform vec2 uTile; uniform float uTileLum; uniform float uAtlasOn;`)
      .replace('#include <map_fragment>', `
        #ifdef USE_MAP
          vec4 sampledDiffuseColor;
          if (uAtlasOn > 0.5) {
            vec3 an = abs(normalize(vAtlasWn));
            vec2 p = (an.y > an.x && an.y > an.z) ? vAtlasWp.xz : (an.x > an.z ? vAtlasWp.zy : vAtlasWp.xy);
            vec2 cell = fract(p * 0.5); // one 64px tile per 2 m = 32 texels/m
            // atlas rows are top-down in the PNG; flipY=false set on the texture
            sampledDiffuseColor = texture2D(map, (uTile + cell) / 8.0);
            sampledDiffuseColor.rgb /= max(uTileLum, 0.05); // keep paint colour average
          } else {
            // Atlas not loaded (or failed): flat colour. Never sample map
            // here — it may have no image yet, and sampling an imageless /
            // incomplete texture returns black.
            sampledDiffuseColor = vec4(1.0);
          }
          diffuseColor *= sampledDiffuseColor;
          float dth = fract(sin(dot(gl_FragCoord.xy, vec2(12.9898, 78.233))) * 43758.5453);
          diffuseColor.rgb = floor(diffuseColor.rgb * 24.0 + dth) / 24.0; // dithered colour steps
        #endif`);
  };
  // distinct programs per tile would defeat sharing; tile is a uniform, so one program
  mat.customProgramCacheKey = () => 'delta-atlas';
  return mat;
}
