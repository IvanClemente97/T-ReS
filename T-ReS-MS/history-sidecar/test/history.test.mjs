import { test, before, after } from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const script = join(here, '..', 'tres-history.mjs');
const token = 'test-token';
let proc;
let base;
let dir;

async function call(method, path, body) {
  const res = await fetch(base + path, {
    method,
    headers: { 'content-type': 'application/json', 'x-tres-token': token },
    body: body ? JSON.stringify(body) : undefined
  });
  return { status: res.status, body: await res.json() };
}

before(async () => {
  dir = mkdtempSync(join(tmpdir(), 'tres-history-'));
  proc = spawn(process.execPath, [script, '--db', join(dir, 'history.db'), '--token', token],
    { stdio: ['ignore', 'pipe', 'inherit'] });
  const port = await new Promise((resolve, reject) => {
    let buffer = '';
    proc.stdout.on('data', (chunk) => {
      buffer += chunk;
      const match = buffer.match(/READY (\d+)/);
      if (match) resolve(Number(match[1]));
    });
    proc.on('exit', () => reject(new Error('sidecar exited early')));
  });
  base = `http://127.0.0.1:${port}`;
});

after(() => {
  proc.kill();
  rmSync(dir, { recursive: true, force: true });
});

test('health reports version 0.2.0 and rejects bad token', async () => {
  const ok = await call('GET', '/health');
  assert.equal(ok.body.version, '0.2.0');
  const bad = await fetch(base + '/health');
  assert.equal(bad.status, 401);
});

test('ingest, list, detail, chunks, favorite, retention, delete', async () => {
  const session = {
    id: 's1', simulator: 'f1', track: 'Melbourne', sessionType: 'Carrera',
    packetFormat: 2026, startedAt: '2026-12-20T14:03:12Z',
    playerName: 'HADJAR', playerNumber: 6, totalLaps: 57
  };
  const trace = Array.from({ length: 200 }, (_, i) => [i * 0.05, 300, 1, 0, 8]);
  const ingest = await call('POST', '/ingest', {
    session,
    participants: [
      { id: 'f1-car:6', name: 'HADJAR', raceNumber: 6, team: 'RB', isPlayer: true },
      { id: 'f1-car:16', name: 'LECLERC', raceNumber: 16, team: 'Ferrari' }
    ],
    laps: [
      { participantId: 'f1-car:6', lapNumber: 1, lapMs: 81402, sector1Ms: 27214, sector2Ms: 25891, sector3Ms: 27877, valid: true, compound: 'Blando' },
      { participantId: 'f1-car:16', lapNumber: 1, lapMs: 81402, sector1Ms: 27102, sector2Ms: 25579, sector3Ms: 27708, valid: true, compound: 'Medio' }
    ],
    events: [
      { seq: 0, code: 'LGOT', label: 'Salida', sessionTime: 10 },
      { seq: 1, code: 'SCAR', label: 'Safety car', detail: 'desplegado', sessionTime: 900 }
    ],
    setupChanges: [{ seq: 0, field: 'Alerón delantero', before: '31', after: '32', verdict: 'Mejora' }],
    notes: [{ seq: 0, kind: 'recommendation', text: 'Prueba +1 de alerón delantero' }],
    finalClassification: [
      { position: 1, vehicleIndex: 16, participantId: 'f1-car:16', name: 'LECLERC', raceNumber: 16, points: 25, pitStops: 1, bestLapMs: 81402 },
      { position: 6, vehicleIndex: 6, participantId: 'f1-car:6', name: 'HADJAR', raceNumber: 6, isPlayer: true, points: 8, pitStops: 1, bestLapMs: 81402 }
    ],
    chunks: [{ kind: 'player', seq: 0, tStart: 0, hz: 20, samples: trace }],
    meta: { playerSetup: { frontWing: 32 } },
    summary: { playerPosition: 6, playerBestLapMs: 81402 },
    close: { complete: true, durationSeconds: 5400 }
  });
  assert.equal(ingest.status, 200);
  assert.ok(ingest.body.sizeBytes > 0);

  const list = await call('GET', '/sessions');
  assert.equal(list.body.sessions.length, 1);
  assert.equal(list.body.sessions[0].playerPosition, 6);
  assert.equal(list.body.sessions[0].official, true);
  assert.equal(list.body.sessions[0].complete, true);

  const detail = await call('GET', '/sessions/s1');
  assert.equal(detail.body.laps.length, 2);
  assert.equal(detail.body.events.length, 2);
  assert.equal(detail.body.finalClassification[1].points, 8);
  assert.equal(detail.body.meta.playerSetup.frontWing, 32);
  assert.equal(detail.body.chunkStats[0].samples, 200);

  const chunks = await call('GET', '/sessions/s1/chunks?kind=player');
  assert.equal(chunks.body.chunks[0].samples.length, 200);

  const stats = await call('GET', '/circuit-stats?simulator=f1&track=Melbourne&sessionType=Carrera&exclude=s1');
  assert.equal(stats.body.bestSectors.s1, 27214);

  await call('POST', '/favorite', { id: 's1', favorite: true });
  const retention = await call('POST', '/retention', { maxSessions: 0, maxBytes: 1 });
  assert.deepEqual(retention.body.deleted, [], 'favorite survives retention');

  await call('POST', '/favorite', { id: 's1', favorite: false });
  const retention2 = await call('POST', '/retention', { maxSessions: 0, maxBytes: 1 });
  assert.deepEqual(retention2.body.deleted, ['s1']);
  const empty = await call('GET', '/sessions');
  assert.equal(empty.body.sessions.length, 0);
});
