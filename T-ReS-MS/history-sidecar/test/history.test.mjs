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

test('health reports version 0.3.0 and rejects bad token', async () => {
  const ok = await call('GET', '/health');
  assert.equal(ok.body.version, '0.3.0');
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

// ---- Setup library -------------------------------------------------------

const carSetup = (frontWing) => ({
  frontWing, rearWing: 30, differentialOnThrottlePercent: 55,
  differentialOffThrottlePercent: 50, frontCamberDegrees: -3.5,
  rearCamberDegrees: -2.0, frontToeDegrees: 0.05, rearToeDegrees: 0.2,
  frontSuspension: 30, rearSuspension: 10, frontAntiRollBar: 8,
  rearAntiRollBar: 4, frontRideHeight: 30, rearRideHeight: 40,
  brakePressurePercent: 100, brakeBiasPercent: 56, engineBrakingPercent: 80,
  tyrePressuresPsi: [22.5, 22.5, 21.0, 21.0], ballast: 0, fuelLoadKg: 10,
  nextFrontWing: null
});

const savedSetup = (overrides = {}) => ({
  id: 'setup-1', simulatorId: 'f1', trackId: 'melbourne', layout: null,
  phase: 'qualifying', carLabel: 'RB', savedAt: '2026-12-21T10:00:00Z',
  setup: carSetup(32), bestLapSeconds: 81.402, sector1Seconds: 27.214,
  sector2Seconds: 25.891, sector3Seconds: 27.877, conditions: 'seco',
  isFavorite: false, ...overrides
});

const bestSetup = (query) => call('GET', `/setups/best?${query}`);
const melbourneQ = 'simulatorId=f1&trackId=melbourne&phase=qualifying';

test('setups: empty group is 200 null, bad params 400, bad token 401', async () => {
  const empty = await bestSetup(melbourneQ);
  assert.equal(empty.status, 200);
  assert.equal(empty.body.setup, null);
  assert.equal((await bestSetup('simulatorId=f1&trackId=melbourne')).status, 400);
  assert.equal((await fetch(`${base}/setups/best?${melbourneQ}`)).status, 401);
  assert.equal((await call('POST', '/setups', savedSetup({ phase: '' }))).status, 400);
  assert.equal((await call('POST', '/setups', savedSetup({ setup: null }))).status, 400);
});

test('setups: fastest valid lap is recommended, slower save never overwrites', async () => {
  const fast = await call('POST', '/setups', savedSetup());
  assert.equal(fast.status, 200);
  assert.equal(fast.body.deduped, false);
  assert.equal(fast.body.isRecommended, true);

  const slower = await call('POST', '/setups', savedSetup({
    id: 'setup-2', setup: carSetup(28), bestLapSeconds: 82.900,
    savedAt: '2026-12-21T11:00:00Z'
  }));
  assert.equal(slower.body.isRecommended, false);

  const best = await bestSetup(melbourneQ);
  assert.equal(best.body.setup.id, 'setup-1');
  assert.equal(best.body.setup.isRecommended, true);
  assert.equal(best.body.setup.setup.frontWing, 32);
  assert.deepEqual(best.body.setup.setup.tyrePressuresPsi, [22.5, 22.5, 21.0, 21.0]);
  assert.equal(best.body.setup.sector2Seconds, 25.891);

  // Isolation: phase, layout, track and simulator are separate histories.
  assert.equal((await bestSetup('simulatorId=f1&trackId=melbourne&phase=race')).body.setup, null);
  assert.equal((await bestSetup(`${melbourneQ}&layout=gp`)).body.setup, null);
  assert.equal((await bestSetup('simulatorId=f1&trackId=suzuka&phase=qualifying')).body.setup, null);
  assert.equal((await bestSetup('simulatorId=acc&trackId=melbourne&phase=qualifying')).body.setup, null);
});

test('setups: favorite beats fastest lap, one favorite per group', async () => {
  await call('POST', '/setups/favorite', { id: 'setup-2', favorite: true });
  let best = await bestSetup(melbourneQ);
  assert.equal(best.body.setup.id, 'setup-2', 'favorite is the recommendation');
  assert.equal(best.body.setup.isFavorite, true);
  assert.equal(best.body.setup.isRecommended, true);

  // Marking another favorite clears the previous one in the group.
  await call('POST', '/setups/favorite', { id: 'setup-1', favorite: true });
  best = await bestSetup(melbourneQ);
  assert.equal(best.body.setup.id, 'setup-1');
  await call('POST', '/setups/favorite', { id: 'setup-1', favorite: false });
  best = await bestSetup(melbourneQ);
  assert.equal(best.body.setup.id, 'setup-1', 'back to fastest lap, not old favorite');
  assert.equal(best.body.setup.isFavorite, false);

  assert.equal((await call('POST', '/setups/favorite', { id: 'nope', favorite: true })).status, 404);
});

test('setups: dedupe same values merges and only improves the best lap', async () => {
  // Same values as setup-1, different id and key order, worse lap: no dup,
  // stored best lap/sectors kept, row takes the incoming id.
  const reversed = Object.fromEntries(Object.entries(carSetup(32)).reverse());
  const again = await call('POST', '/setups', savedSetup({
    id: 'setup-1b', setup: reversed, bestLapSeconds: 83.500,
    sector1Seconds: 28.0, savedAt: '2026-12-21T12:00:00Z'
  }));
  assert.equal(again.body.deduped, true);
  assert.equal(again.body.id, 'setup-1b');
  let best = await bestSetup(melbourneQ);
  assert.equal(best.body.setup.id, 'setup-1b');
  assert.equal(best.body.setup.bestLapSeconds, 81.402, 'worse lap does not worsen stored best');
  assert.equal(best.body.setup.sector1Seconds, 27.214);

  // Same setup again with a better lap: lap and its sectors update.
  const better = await call('POST', '/setups', savedSetup({
    id: 'setup-1c', bestLapSeconds: 80.900, sector1Seconds: 27.0,
    sector2Seconds: 25.8, sector3Seconds: 27.7, conditions: 'seco, 24C',
    savedAt: '2026-12-21T13:00:00Z'
  }));
  assert.equal(better.body.deduped, true);
  best = await bestSetup(melbourneQ);
  assert.equal(best.body.setup.id, 'setup-1c');
  assert.equal(best.body.setup.bestLapSeconds, 80.900);
  assert.equal(best.body.setup.sector1Seconds, 27.0);
  assert.equal(best.body.setup.conditions, 'seco, 24C');

  // The deduped-away id is gone; the current id works for favorite/delete.
  assert.equal((await call('POST', '/setups/favorite', { id: 'setup-1', favorite: true })).status, 404);
});

test('setups: no/invalid lap never wins; fallback is not recommended', async () => {
  const q = 'simulatorId=f1&trackId=suzuka&phase=race';
  await call('POST', '/setups', savedSetup({
    id: 'suz-1', trackId: 'suzuka', phase: 'race', bestLapSeconds: null,
    sector1Seconds: null, sector2Seconds: null, sector3Seconds: null
  }));
  let best = await bestSetup(q);
  assert.equal(best.body.setup.id, 'suz-1', 'most recent fallback still returned');
  assert.equal(best.body.setup.isRecommended, false);
  assert.equal(best.body.setup.bestLapSeconds, null);

  // 0 / negative laps are stored as no time, not as an unbeatable lap.
  await call('POST', '/setups', savedSetup({
    id: 'suz-2', trackId: 'suzuka', phase: 'race', setup: carSetup(20),
    bestLapSeconds: 0, savedAt: '2026-12-21T14:00:00Z'
  }));
  await call('POST', '/setups', savedSetup({
    id: 'suz-3', trackId: 'suzuka', phase: 'race', setup: carSetup(21),
    bestLapSeconds: 91.5, savedAt: '2026-12-21T15:00:00Z'
  }));
  best = await bestSetup(q);
  assert.equal(best.body.setup.id, 'suz-3');
  assert.equal(best.body.setup.isRecommended, true);
});

test('setups: delete removes and next best takes over', async () => {
  assert.equal((await call('POST', '/setups/delete', { id: 'setup-1c' })).status, 200);
  const best = await bestSetup(melbourneQ);
  assert.equal(best.body.setup.id, 'setup-2', 'slower setup becomes best after delete');
  assert.equal((await call('POST', '/setups/delete', { id: 'setup-1c' })).status, 404);
});

// Synthetic round-trip: export + replay + versioned API aliases (Fase 1).
test('export json, replay window and /api/v1 aliases', async () => {
  const player = Array.from({length: 41}, (_,i)=>[i*0.5, 200+i, 0.8, 0, 0.1, 6, 0,
    0,0,0, i*10, i*5, i/40, 1, 'Blando', 3, 40]);
  const rivals = [[0, [['f1-car:6',1,0,null,'Blando',3,0,0,0,0]]],
    [10, [['f1-car:6',1,0,null,'Blando',3,0,200,100,0.5]]],
    [20, [['f1-car:6',2,1.2,1.2,'Blando',3,0,400,200,1]]]];
  await call('POST','/ingest',{session:{id:'replay1',simulator:'f1',track:'Spa',
    sessionType:'Carrera',startedAt:'2026-12-22T10:00:00Z',durationSeconds:20},
    participants:[{id:'f1-car:6',name:'HADJAR',isPlayer:true}],
    chunks:[{kind:'player',seq:0,tStart:0,hz:20,samples:player},
            {kind:'rivals',seq:0,tStart:0,hz:2,samples:rivals}]});
  const exp = await call('GET','/api/v1/sessions/replay1/export.json');
  assert.equal(exp.status,200); assert.equal(exp.body.schema,'tres-session-export');
  assert.equal(exp.body.softwareVersion,'0.3.0');
  assert.equal(exp.body.traces.player[0].samples.length,41);
  assert.match(exp.body.traces.player[0].sha256,/^[0-9a-f]{64}$/);
  assert.equal(exp.body.integrity.corruptChunks,0);
  const rep = await call('GET','/api/v1/sessions/replay1/replay?from=5&to=10');
  assert.equal(rep.body.schema,'tres-session-replay');
  assert.equal(rep.body.playerSamples[0][0],5);
  assert.equal(rep.body.playerSamples.at(-1)[0],10);
  assert.equal(rep.body.rivalSamples.length,1);
  assert.equal((await call('GET','/sessions/nope/export.json')).status,404);
  const many = await Promise.all(Array.from({length:12},
    ()=>call('GET','/api/v1/sessions')));
  assert.ok(many.every(r=>r.status===200));
});

test('LMU derived final classification keeps class and is not official', async () => {
  const ingest = await call('POST', '/ingest', {
    session: { id: 'lmu-fuji', simulator: 'lmu', track: 'Fuji', sessionType: 'Carrera',
      startedAt: '2026-12-22T22:30:00Z', playerName: 'Ivan' },
    participants: [
      { id: 'lmu-entry:7', name: 'Ivan', vehicleClass: 'Hypercar', carModel: 'Porsche 963', isPlayer: true },
      { id: 'lmu-entry:8', name: 'Rival', vehicleClass: 'LMGT3', carModel: 'BMW M4' }
    ],
    laps: [
      { participantId: 'lmu-entry:7', lapNumber: 10, lapMs: 92000,
        sector1Ms: 31000, sector2Ms: 36000, sector3Ms: 25000, valid: true }
    ],
    finalClassification: [
      { position: 1, participantId: 'lmu-entry:8', name: 'Rival', vehicleClass: 'LMGT3',
        numLaps: 10, bestLapMs: 91000, gapSeconds: null },
      { position: 2, participantId: 'lmu-entry:7', name: 'Ivan', vehicleClass: 'Hypercar',
        isPlayer: true, numLaps: 10, bestLapMs: 92000, gapSeconds: 12.5 }
    ],
    finalOfficial: false,
    close: { complete: false, durationSeconds: 1200 }
  });
  assert.equal(ingest.status, 200);
  const detail = await call('GET', '/sessions/lmu-fuji');
  assert.equal(detail.body.session.official, false);
  assert.equal(detail.body.finalClassification.length, 2);
  assert.equal(detail.body.finalClassification[1].vehicleClass, 'Hypercar');
  assert.equal(detail.body.finalClassification[1].gapSeconds, 12.5);
  assert.equal(detail.body.laps[0].sector3Ms, 25000);
  assert.equal(detail.body.participants[0].vehicleClass, 'Hypercar');
});
