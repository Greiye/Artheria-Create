import { test } from 'node:test';
import assert from 'node:assert/strict';
import { BuildWorld, CELL, K } from '../core/BuildWorld.js';
import { makeBlueprint, stampBlueprint } from '../core/blueprint.js';
import { toBuildingFile, extractStructure, measureSave } from '../core/BuildingFile.js';
import { roofGeometry, applyRoof, roofShellCells } from '../core/roof.js';
import { upgradeTier } from '../core/tiers.js';

const floor = (w, n = 12) => { const c = []; for (let x = 0; x < n; x++) for (let z = 0; z < n; z++) c.push([x, 0, z]); assert.ok(w.place(c, 'stone').valid); return w; };
const turn = ([x, z], r) => [[x, z], [-z, x], [-x, -z], [z, -x]][r];
const near = (a, b, msg) => assert.ok(Math.abs(a - b) < 1e-6, `${msg}: ${a} != ${b}`);

test('furniture stays under the cursor wherever in the cell you point', () => {
  const w = floor(new BuildWorld());
  for (const type of ['chair', 'barrel', 'table', 'bed']) for (const r of [0, 1]) for (let i = 0; i < 100; i++) {
    const x = 2 + (i % 10) / 10 * 1.5 + 0.02, z = 2 + Math.floor(i / 10) / 10 * 1.5 + 0.02;
    const pv = w.decorPreview(type, { cell: [Math.floor(x / CELL), 0, Math.floor(z / CELL)], normal: [0, 1, 0], point: { x, y: CELL, z } }, r);
    assert.ok(pv.valid, pv.reason);
    const fp = w.decorDefs[type].fp, [fw, fd] = r ? [fp[1], fp[0]] : fp;
    assert.ok(Math.abs(pv.pos.x - x) <= fw * CELL / 2 + 1e-9 && Math.abs(pv.pos.z - z) <= fd * CELL / 2 + 1e-9, `${type} r${r} at ${x},${z} landed at ${pv.pos.x},${pv.pos.z}`);
  }
});

test('each tier upgrade is its own undo step', () => {
  const w = new BuildWorld(), k = K(0, 0, 0);
  w.place([[0, 0, 0], [1, 0, 0]], 'thatch');
  w.replace([[1, 0, 0]].map(c => K(...c)), 'plaster');
  upgradeTier(w, [k, K(1, 0, 0)]); upgradeTier(w, [k, K(1, 0, 0)]);
  assert.deepEqual([w.cells.get(k).m, w.cells.get(K(1, 0, 0)).m], ['core', 'stone']);
  w.undo(); assert.deepEqual([w.cells.get(k).m, w.cells.get(K(1, 0, 0)).m], ['wood', 'brick']);
  w.undo(); assert.deepEqual([w.cells.get(k).m, w.cells.get(K(1, 0, 0)).m], ['thatch', 'plaster']);
});

test('each roof change is its own undo step, stepped blocks included', () => {
  const w = floor(new BuildWorld(), 6), roof = pitch => ({ kind: 'gable', x0: 0, z0: 0, x1: 3, z1: 3, y: 1, pitch, overhang: 0.3, color: '#b39a5e' });
  w.place([[0, 1, 0]], 'thatch');
  applyRoof(w, roof(30), [[0, 1, 0]]); applyRoof(w, roof(60));
  assert.ok(!w.has(K(0, 1, 0)));
  w.undo(); assert.equal(w.roofs[0]?.pitch, 30); assert.ok(!w.has(K(0, 1, 0)));
  w.undo(); assert.equal(w.roofs.length, 0); assert.ok(w.has(K(0, 1, 0)));
});

test('turned blueprints keep each wall\'s paint on the same side', () => {
  const w = floor(new BuildWorld(), 6);
  const EW = [[2, 1, 2, 0], [2, 1, 2, 1]];
  w.place(EW, 'plaster');
  for (const e of EW) { const n = w.walls.get([...w.walls.keys()].find(k => w.boxOf(k)[e[3] ? 5 : 3] - w.boxOf(k)[e[3] ? 2 : 0] > 0.4)); n.p0 = '#110000'; n.p1 = '#001100'; }
  const bp = makeBlueprint(w);
  // side of the wall (unit normal) that carries the red paint; p0 faces the minus side on both axes
  const red = (world) => [...world.walls].map(([k, n]) => { const b = world.boxOf(k), a = b[3] - b[0] > 0.4 ? 0 : 1, s = n.p0 === '#110000' ? -1 : 1; return a ? [s, 0] : [0, s]; }).map(v => v.map(x => x || 0).join()).sort();
  const base = red(w).map(s => s.split(',').map(Number));
  for (const r of [0, 1, 2, 3]) {
    const t = new BuildWorld(); stampBlueprint(t, bp, { dx: 20, dz: 20, dy: 0, rot: r });
    assert.equal(t.walls.size, 2);
    assert.deepEqual(red(t), base.map(v => turn(v, r).map(x => x || 0).join()).sort(), `rot ${r}`);
  }
});

test('turned blueprints turn pieces and furniture with the walls', () => {
  const w = floor(new BuildWorld());
  w.placePiece(w.evaluatePiece('stairs', 'wood', { x: 3, y: 1.5, z: 3 }, 0));
  const pv = w.decorPreview('chair', { cell: [9, 0, 9], normal: [0, 1, 0], point: { x: 4.75, y: 0.5, z: 4.75 } }, 1);
  assert.ok(pv.valid, pv.reason); w.placeDecor(pv);
  const bp = makeBlueprint(w), src = [...w.pieces.values()][0], chair = [...w.decor.values()][0];
  const facing = yaw => [Math.sin(yaw), Math.cos(yaw)];
  for (const r of [0, 1, 2, 3]) {
    const t = new BuildWorld(); const out = stampBlueprint(t, bp, { dx: 40, dz: 40, rot: r });
    assert.equal(out.skipped, 0, `rot ${r} skipped`);
    const got = [...t.pieces.values()][0];
    const want = src.corners.map(c => { const [x, z] = turn([c.x, c.z], r); return [x + 20, c.y, z + 20]; });
    for (const c of want) assert.ok(got.corners.some(g => Math.hypot(g.x - c[0], g.y - c[1], g.z - c[2]) < 1e-6), `rot ${r}: stairs corner missing at ${c}`);
    const d = [...t.decor.values()][0], f = turn(facing(chair.yaw), r), g = facing(d.yaw);
    near(g[0], f[0], `rot ${r} chair x`); near(g[1], f[1], `rot ${r} chair z`);
    const h = facing(d.r * Math.PI / 2); near(h[0], f[0], `rot ${r} chair r`); near(h[1], f[1], `rot ${r} chair r`);
  }
});

test('building files carry smooth roofs as blocks that follow the slope', () => {
  for (const kind of ['gable', 'hip']) for (const pitch of [30, 45, 60]) {
    const w = floor(new BuildWorld(), 16);
    const roof = { kind, x0: 0, z0: 0, x1: 8, z1: 6, y: 3, pitch, overhang: 0.3, color: '#5d6a72' };
    w.setRoofs([roof]);
    const f = toBuildingFile(w, { name: 'House' }), baked = f.world.cells.filter(c => c[5] === 'roof');
    assert.ok(baked.length > 0, 'roof cells exported');
    assert.ok(baked.every(c => f.world.mats[c[3]] === 'thatch' && c[4] === roof.color));
    const top = (Math.max(...baked.map(c => c[1])) + 1) * CELL, ridge = roof.y + roofGeometry(roof).rise;
    assert.ok(Math.abs(top - ridge) <= CELL, `${kind} ${pitch}: top ${top}, ridge ${ridge}`);
    assert.equal(new Set(f.world.cells.map(c => c.slice(0, 3).join())).size, f.world.cells.length, 'no cell twice');
    assert.equal(measureSave(w).h, top);
    // blueprints and saves keep the smooth roof only; loading an export does not double it
    assert.equal(extractStructure(w).cells.length, w.cells.size);
    const back = new BuildWorld(); back.load(JSON.parse(JSON.stringify(f.world)));
    assert.equal(back.cells.size, w.cells.size); assert.deepEqual(back.roofs, [roof]);
  }
});

test('the exported roof shell closes the gable ends and leaves the attic hollow', () => {
  const cells = roofShellCells({ kind: 'gable', x0: 0, z0: 0, x1: 8, z1: 6, y: 3, pitch: 45, overhang: 0 });
  const set = new Set(cells.map(c => c.join()));
  for (let y = 6; y <= 10; y++) assert.ok(set.has([0, y, 6].join()) && set.has([15, y, 6].join()), `end wall at ${y}`);
  assert.ok(!set.has([8, 8, 6].join()), 'attic is hollow');
});
