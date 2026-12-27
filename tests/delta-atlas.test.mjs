import { test } from 'node:test';
import assert from 'node:assert';
import { TILES, TILE_LUM, LOOK_TILE, tileForColor, tileIndex, patchAtlasMaterial } from '../adapters/three/deltaAtlas.js';
import { MATERIALS } from '../core/catalog.js';

test('atlas tiles: 32 named tiles with luminance, every catalog look mapped', () => {
  assert.equal(TILES.length, 32);
  assert.equal(TILE_LUM.length, 32);
  assert.ok(TILE_LUM.every(l => l > 0 && l < 1));
  for (const def of Object.values(MATERIALS)) assert.ok(TILES.includes(LOOK_TILE[def.look]), def.look);
});

test('tileForColor mirrors Godot Paint hue families', () => {
  assert.equal(tileForColor('#7a5232'), 'wood_planks');
  assert.equal(tileForColor('#2f2015'), 'wood_dark');
  assert.equal(tileForColor('#3f7a3a'), 'grass');
  assert.equal(tileForColor('#8e3b3b'), 'cloth_red');
  assert.equal(tileForColor('#9a9c95'), 'stone_block');
  assert.equal(tileForColor('#e8eaec'), 'marble');
  assert.equal(tileForColor('junk'), 'stone_block');
});

test('patchAtlasMaterial injects world-space sampling, one shared program', () => {
  const mat = { map: {} };
  const shared = { on: { value: 0 } };
  patchAtlasMaterial(mat, 'brick', shared);
  const shader = {
    uniforms: {},
    vertexShader: '#include <common>\n#include <begin_vertex>',
    fragmentShader: '#include <common>\n#include <map_fragment>',
  };
  mat.onBeforeCompile(shader);
  assert.equal(shader.uniforms.uTile.value.x, tileIndex('brick') % 8);
  assert.equal(shader.uniforms.uAtlasOn, shared.on);
  assert.match(shader.vertexShader, /USE_INSTANCING/);
  assert.match(shader.fragmentShader, /fract\(p \* 0\.5\)/);
  assert.equal(mat.customProgramCacheKey(), 'delta-atlas');
});
