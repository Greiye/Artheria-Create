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
  // Off branch (atlas not loaded) must not sample the map at all: an
  // imageless/incomplete texture samples black. Exactly one map sample.
  assert.match(shader.fragmentShader, /sampledDiffuseColor = vec4\(1\.0\);/);
  assert.equal(shader.fragmentShader.match(/texture2D\(map/g).length, 1);
  assert.equal(mat.customProgramCacheKey(), 'delta-atlas');
});

test('_atlasTex is the TextureLoader texture itself, no placeholder/swap (black-buildings regression)', async () => {
  const { ThreeBuildAdapter } = await import('../adapters/three/ThreeBuildAdapter.js');
  class FakeTex { constructor() { this.image = undefined; } }
  let onLoad, onError, loadedTex;
  const THREE = {
    NearestFilter: 1, sRGBEncoding: 3,
    TextureLoader: class {
      load(url, ok, _progress, err) {
        assert.equal(url, 'assets/textures/delta_atlas.png');
        onLoad = ok; onError = err;
        return (loadedTex = new FakeTex());
      }
    },
  };
  globalThis.document = {};
  try {
    const a = Object.create(ThreeBuildAdapter.prototype);
    a.T = THREE; a.propBase = ''; a.atlasUrl = 'assets/textures/delta_atlas.png';
    a._atlasShared = { on: { value: 0 } };
    const tex = a._atlasTex();
    assert.equal(tex, loadedTex, 'map must be the loader texture, not a placeholder');
    assert.equal(tex.image, undefined, 'no placeholder image is ever assigned');
    assert.equal(tex.magFilter, THREE.NearestFilter);
    assert.equal(tex.minFilter, THREE.NearestFilter, 'no mipmap min filter');
    assert.equal(tex.generateMipmaps, false);
    assert.equal(tex.flipY, false);
    assert.equal(tex.encoding, THREE.sRGBEncoding);
    assert.equal(a._atlasShared.on.value, 0, 'sampling stays off until load');
    onLoad(tex);
    assert.equal(a._atlasShared.on.value, 1, 'on flips only on load');
    assert.equal(tex.image, undefined, 'load handler never swaps tex.image');

    // Load failure: flat fallback, sampling never turns on.
    const b = Object.create(ThreeBuildAdapter.prototype);
    b.T = THREE; b.propBase = ''; b.atlasUrl = 'assets/textures/delta_atlas.png';
    b._atlasShared = { on: { value: 0 } };
    b._atlasTex();
    onError(new Error('404'));
    assert.equal(b._atlasFailed, true);
    assert.equal(b._atlasShared.on.value, 0);
  } finally {
    delete globalThis.document;
  }
});
