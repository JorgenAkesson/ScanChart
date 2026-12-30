import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';
import { test } from 'node:test';
import assert from 'node:assert/strict';

const script = readFileSync(new URL('../../backend/BrowserCoordinates.js', import.meta.url), 'utf8');
function inspect({ missing = false, moving = false, invalid = false, centerMismatch = false, longitudeOffset = 0, width = 800 } = {}) {
  const canvas = { clientWidth: width, clientHeight: 600,
    getBoundingClientRect: () => ({ left: 20, top: 30, width, height: 600 }) };
  const map = {
    getCanvas: () => canvas,
    isMoving: () => moving,
    getBearing: () => 0,
    getPitch: () => 0,
    getZoom: () => 12,
    areTilesLoaded: () => true,
    getCenter: () => ({ lng: longitudeOffset + (centerMismatch ? 5 : 0), lat: 0 }),
    unproject: ([x, y]) => ({ lng: invalid ? NaN : longitudeOffset + (x / width - 0.5) * 20, lat: (0.5 - y / 600) * 10 }),
  };
  const container = { querySelector: () => canvas };
  if (!missing) container.__reactFiber$test = { return: { stateNode: { map } } };
  return JSON.parse(JSON.stringify(runInNewContext(`(${script})()`, {
    document: { querySelectorAll: () => [container] },
    window: { innerWidth: 1000, innerHeight: 800 },
  })));
}
test('reads actual canvas screen corners, in longitude/latitude order', () => {
  const result = inspect();
  assert.equal(result.status, 'available');
  assert.deepEqual(result.corners, {
    northWest: { longitude: -10, latitude: 5 }, northEast: { longitude: 10, latitude: 5 },
    southWest: { longitude: -10, latitude: -5 }, southEast: { longitude: 10, latitude: -5 },
  });
  assert.deepEqual(result.canvas, { x: 20, y: 30, width: 800, height: 600, viewportWidth: 1000, viewportHeight: 800 });
  assert.equal(result.bearing, 0);
  assert.equal(result.pitch, 0);
});
test('clears coordinates when reference, dimensions or projection validation fail', () => {
  for (const options of [{ missing: true }, { width: 0 }, { invalid: true }, { centerMismatch: true }]) {
    const result = inspect(options);
    assert.equal(result.status, 'unavailable');
    assert.equal(result.corners, null);
    assert.ok(result.reason);
  }
});
test('never publishes coordinates during movement', () => {
  const result = inspect({ moving: true });
  assert.equal(result.status, 'moving');
  assert.equal(result.corners, null);
});
test('normalizes longitude across the antimeridian without changing latitude', () => {
  const result = inspect({ longitudeOffset: 180 });
  assert.equal(result.status, 'available');
  assert.equal(result.corners.northWest.longitude, 170);
  assert.equal(result.corners.northEast.longitude, -170);
  assert.equal(result.corners.northEast.latitude, 5);
});
