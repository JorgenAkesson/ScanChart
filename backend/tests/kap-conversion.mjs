import assert from 'node:assert/strict';
import { deflateSync } from 'node:zlib';
import { test } from 'node:test';

const base = process.env.SCANCHART_TEST_URL ?? 'http://127.0.0.1:5080';
const coordinates = {
  status: 'available', reason: null, bearing: 0, pitch: 0,
  corners: {
    northWest: { latitude: 1, longitude: -1 }, northEast: { latitude: 1, longitude: 1 },
    southWest: { latitude: -1, longitude: -1 }, southEast: { latitude: -1, longitude: 1 },
  },
  canvas: { x: 0, y: 0, width: 128, height: 128, viewportWidth: 128, viewportHeight: 128 },
};

function crc32(bytes) {
  let crc = 0xffffffff;
  for (const byte of bytes) {
    crc ^= byte;
    for (let bit = 0; bit < 8; bit++) crc = (crc >>> 1) ^ ((crc & 1) ? 0xedb88320 : 0);
  }
  return (crc ^ 0xffffffff) >>> 0;
}

function chunk(type, data) {
  const contents = Buffer.concat([Buffer.from(type), data]);
  const length = Buffer.alloc(4);
  const crc = Buffer.alloc(4);
  length.writeUInt32BE(data.length);
  crc.writeUInt32BE(crc32(contents));
  return Buffer.concat([length, contents, crc]);
}

function png(view) {
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(128, 0); ihdr.writeUInt32BE(128, 4);
  ihdr[8] = 8; ihdr[9] = 2;
  const pixels = Buffer.alloc((128 * 3 + 1) * 128, 200);
  for (let row = 0; row < 128; row++) pixels[row * (128 * 3 + 1)] = 0;
  const meta = Buffer.from(`ScanChart\0\0\0\0\0${JSON.stringify({ capturedAt: '2026-01-01T00:00:00Z', coordinates: view })}`);
  return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', ihdr),
    chunk('IDAT', deflateSync(pixels)), chunk('iTXt', meta), chunk('IEND', Buffer.alloc(0))]);
}

async function convert(image) {
  return fetch(`${base}/api/browser/kap`, { method: 'POST', headers: { 'Content-Type': 'image/png' }, body: image });
}

test('creates a test-only KAP with the capture dimensions and reference points', async () => {
  const response = await convert(png(coordinates));
  assert.equal(response.status, 200, await response.clone().text());
  assert.match(response.headers.get('content-disposition'), /NW_1\.00_-1\.00_SE_-1\.00_1\.00\.kap/);
  const bytes = Buffer.from(await response.arrayBuffer());
  const header = bytes.subarray(0, bytes.indexOf(Buffer.from([0x1a, 0]))).toString('ascii');
  assert.match(header, /TEST ONLY - NOT FOR NAVIGATION/);
  assert.match(header, /RA=128,128/);
  assert.match(header, /REF\/1,0,0,1\.000000,-1\.000000/);
  assert.match(header, /REF\/3,128,128,-1\.000000,1\.000000/);
  assert.ok(bytes.length > header.length + 128);
});

test('uses rounded signed corner coordinates without negative zero in the filename', async () => {
  const view = structuredClone(coordinates);
  view.corners.northWest = { latitude: 0.004, longitude: -0.004 };
  view.corners.northEast = { latitude: 0.004, longitude: 2.466 };
  view.corners.southWest = { latitude: -2.466, longitude: -0.004 };
  view.corners.southEast = { latitude: -2.466, longitude: 2.466 };
  const response = await convert(png(view));
  assert.equal(response.status, 200, await response.clone().text());
  assert.match(response.headers.get('content-disposition'), /NW_0\.00_0\.00_SE_-2\.47_2\.47\.kap/);
});

for (const [name, alter] of [
  ['missing orientation', c => { c.bearing = null; }],
  ['rotated view', c => { c.bearing = 5; }],
  ['pitched view', c => { c.pitch = 5; }],
  ['unavailable coordinates', c => { c.status = 'unavailable'; }],
  ['partial canvas', c => { c.canvas.x = 10; }],
  ['antimeridian', c => { c.corners.northEast.longitude = -179; c.corners.southEast.longitude = -179; }],
]) {
  test(`rejects ${name}`, async () => {
    const view = structuredClone(coordinates);
    alter(view);
    const response = await convert(png(view));
    assert.equal(response.status, 409);
  });
}

test('rejects damaged PNG metadata', async () => {
  const image = png(coordinates);
  const offset = image.indexOf(Buffer.from('ScanChart'));
  image[offset + 14] ^= 1;
  assert.equal((await convert(image)).status, 400);
});
