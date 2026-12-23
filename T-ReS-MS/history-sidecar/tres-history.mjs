// T-ReS MS history sidecar (version 0.3.0 — regla del proyecto: todo el
// software generado es 0.3.0). Local Node.js process, sole owner of the
// SQLite history database. Listens only on 127.0.0.1 with an ephemeral port
// and a per-start random token; prints "READY <port>" on stdout for the app.
//
// Usage: node tres-history.mjs --db <path> --token <token>
import { createServer } from 'node:http';
import { DatabaseSync } from 'node:sqlite';
import { gzipSync, gunzipSync } from 'node:zlib';
import { mkdirSync } from 'node:fs';
import { dirname } from 'node:path';
import { createHash, randomUUID } from 'node:crypto';

const args = process.argv.slice(2);
const argOf = (name) => {
  const i = args.indexOf(name);
  return i >= 0 ? args[i + 1] : null;
};
const dbPath = argOf('--db');
const token = argOf('--token') || '';
if (!dbPath) {
  console.error('missing --db');
  process.exit(2);
}
mkdirSync(dirname(dbPath), { recursive: true });

const db = new DatabaseSync(dbPath);
db.exec(`
  PRAGMA journal_mode = WAL;
  PRAGMA synchronous = NORMAL;
  CREATE TABLE IF NOT EXISTS schema_version (version INTEGER NOT NULL);
  CREATE TABLE IF NOT EXISTS sessions (
    id TEXT PRIMARY KEY,
    simulator TEXT NOT NULL,
    track TEXT, layout TEXT, session_type TEXT, detail TEXT,
    packet_format INTEGER,
    started_at TEXT NOT NULL,
    ended_at TEXT,
    duration_seconds REAL,
    complete INTEGER NOT NULL DEFAULT 0,
    official INTEGER NOT NULL DEFAULT 0,
    favorite INTEGER NOT NULL DEFAULT 0,
    player_position INTEGER,
    player_best_lap_ms INTEGER,
    player_name TEXT,
    player_number INTEGER,
    total_laps INTEGER,
    size_bytes INTEGER NOT NULL DEFAULT 0
  );
  CREATE TABLE IF NOT EXISTS participants (
    session_id TEXT NOT NULL, participant_id TEXT NOT NULL,
    name TEXT, race_number INTEGER, team TEXT, team_color TEXT,
    is_player INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (session_id, participant_id)
  );
  CREATE TABLE IF NOT EXISTS laps (
    session_id TEXT NOT NULL, participant_id TEXT NOT NULL, lap_number INTEGER NOT NULL,
    lap_ms INTEGER, sector1_ms INTEGER, sector2_ms INTEGER, sector3_ms INTEGER,
    valid INTEGER, compound TEXT,
    PRIMARY KEY (session_id, participant_id, lap_number)
  );
  CREATE TABLE IF NOT EXISTS events (
    session_id TEXT NOT NULL, seq INTEGER NOT NULL,
    code TEXT, label TEXT, detail TEXT, session_time REAL,
    vehicle_index INTEGER, lap_number INTEGER,
    PRIMARY KEY (session_id, seq)
  );
  CREATE TABLE IF NOT EXISTS setup_changes (
    session_id TEXT NOT NULL, seq INTEGER NOT NULL,
    at TEXT, field TEXT, before_value TEXT, after_value TEXT, verdict TEXT,
    PRIMARY KEY (session_id, seq)
  );
  CREATE TABLE IF NOT EXISTS engineer_notes (
    session_id TEXT NOT NULL, seq INTEGER NOT NULL,
    at TEXT, kind TEXT, text TEXT,
    PRIMARY KEY (session_id, seq)
  );
  CREATE TABLE IF NOT EXISTS final_classification (
    session_id TEXT NOT NULL, position INTEGER NOT NULL,
    vehicle_index INTEGER, participant_id TEXT, name TEXT, race_number INTEGER,
    team TEXT, team_color TEXT, is_player INTEGER NOT NULL DEFAULT 0,
    num_laps INTEGER, grid_position INTEGER, points INTEGER, pit_stops INTEGER,
    result_status INTEGER, result_label TEXT, best_lap_ms INTEGER,
    total_race_time REAL, penalties_time INTEGER, num_penalties INTEGER,
    tyre_stints TEXT,
    PRIMARY KEY (session_id, position)
  );
  CREATE TABLE IF NOT EXISTS trace_chunks (
    session_id TEXT NOT NULL, kind TEXT NOT NULL, seq INTEGER NOT NULL,
    t_start REAL, hz REAL, samples INTEGER, payload BLOB,
    PRIMARY KEY (session_id, kind, seq)
  );
  CREATE TABLE IF NOT EXISTS session_meta (
    session_id TEXT NOT NULL, key TEXT NOT NULL, value TEXT,
    PRIMARY KEY (session_id, key)
  );
  CREATE TABLE IF NOT EXISTS setups (
    id TEXT PRIMARY KEY,
    simulator_id TEXT NOT NULL,
    track_id TEXT NOT NULL,
    layout TEXT,
    phase TEXT NOT NULL,
    car_label TEXT,
    saved_at TEXT NOT NULL,
    setup_json TEXT NOT NULL,
    setup_hash TEXT NOT NULL,
    best_lap_seconds REAL,
    sector1_seconds REAL,
    sector2_seconds REAL,
    sector3_seconds REAL,
    conditions TEXT,
    is_favorite INTEGER NOT NULL DEFAULT 0
  );
  CREATE INDEX IF NOT EXISTS idx_sessions_started ON sessions(started_at DESC);
  CREATE INDEX IF NOT EXISTS idx_sessions_track ON sessions(simulator, track, session_type);
  CREATE INDEX IF NOT EXISTS idx_setups_group
    ON setups(simulator_id, track_id, layout, phase);
  CREATE UNIQUE INDEX IF NOT EXISTS idx_setups_dedupe
    ON setups(simulator_id, track_id, COALESCE(layout, ''), phase, setup_hash);
`);
// Additive columns for multiclass history (LMU classes, derived final gap).
for (const ddl of [
  'ALTER TABLE participants ADD COLUMN vehicle_class TEXT',
  'ALTER TABLE participants ADD COLUMN car_model TEXT',
  'ALTER TABLE final_classification ADD COLUMN vehicle_class TEXT',
  'ALTER TABLE final_classification ADD COLUMN car_model TEXT',
  'ALTER TABLE final_classification ADD COLUMN gap_seconds REAL',
  'ALTER TABLE final_classification ADD COLUMN laps_behind INTEGER',
]) { try { db.exec(ddl); } catch { /* column already exists */ } }
const versionRow = db.prepare('SELECT version FROM schema_version').get();
if (!versionRow) db.prepare('INSERT INTO schema_version (version) VALUES (1)').run();

const nowIso = () => new Date().toISOString();
const json = (res, status, body) => {
  const text = JSON.stringify(body);
  res.writeHead(status, { 'content-type': 'application/json; charset=utf-8' });
  res.end(text);
};

function sessionSize(id) {
  const row = db.prepare(`
    SELECT COALESCE((SELECT SUM(LENGTH(payload)) FROM trace_chunks WHERE session_id = ?), 0)
         + COALESCE((SELECT COUNT(*) * 120 FROM laps WHERE session_id = ?), 0)
         + COALESCE((SELECT COUNT(*) * 160 FROM events WHERE session_id = ?), 0)
         + 4096 AS bytes`).get(id, id, id);
  return row.bytes;
}

function refreshSize(id) {
  db.prepare('UPDATE sessions SET size_bytes = ? WHERE id = ?').run(sessionSize(id), id);
}

function ingest(body) {
  const s = body.session;
  if (!s || !s.id) throw new Error('session.id required');
  db.exec('BEGIN');
  try {
    db.prepare(`
      INSERT INTO sessions (id, simulator, track, layout, session_type, detail, packet_format,
        started_at, player_name, player_number, total_laps)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
      ON CONFLICT(id) DO UPDATE SET
        track = COALESCE(excluded.track, sessions.track),
        layout = COALESCE(excluded.layout, sessions.layout),
        session_type = COALESCE(excluded.session_type, sessions.session_type),
        detail = COALESCE(excluded.detail, sessions.detail),
        packet_format = COALESCE(excluded.packet_format, sessions.packet_format),
        player_name = COALESCE(excluded.player_name, sessions.player_name),
        player_number = COALESCE(excluded.player_number, sessions.player_number),
        total_laps = COALESCE(excluded.total_laps, sessions.total_laps)`)
      .run(s.id, s.simulator || 'unknown', s.track ?? null, s.layout ?? null,
        s.sessionType ?? null, s.detail ?? null, s.packetFormat ?? null,
        s.startedAt || nowIso(), s.playerName ?? null, s.playerNumber ?? null,
        s.totalLaps ?? null);

    const upsertParticipant = db.prepare(`
      INSERT INTO participants (session_id, participant_id, name, race_number, team, team_color, is_player, vehicle_class, car_model)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)
      ON CONFLICT(session_id, participant_id) DO UPDATE SET
        name = excluded.name, race_number = excluded.race_number,
        team = excluded.team, team_color = excluded.team_color, is_player = excluded.is_player,
        vehicle_class = COALESCE(excluded.vehicle_class, participants.vehicle_class),
        car_model = COALESCE(excluded.car_model, participants.car_model)`);
    for (const p of body.participants || [])
      upsertParticipant.run(s.id, p.id, p.name ?? null, p.raceNumber ?? null,
        p.team ?? null, p.teamColor ?? null, p.isPlayer ? 1 : 0,
        p.vehicleClass ?? null, p.carModel ?? null);

    const upsertLap = db.prepare(`
      INSERT INTO laps (session_id, participant_id, lap_number, lap_ms, sector1_ms, sector2_ms, sector3_ms, valid, compound)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)
      ON CONFLICT(session_id, participant_id, lap_number) DO UPDATE SET
        lap_ms = excluded.lap_ms, sector1_ms = excluded.sector1_ms,
        sector2_ms = excluded.sector2_ms, sector3_ms = excluded.sector3_ms,
        valid = excluded.valid, compound = COALESCE(excluded.compound, laps.compound)`);
    for (const lap of body.laps || [])
      upsertLap.run(s.id, lap.participantId, lap.lapNumber, lap.lapMs ?? null,
        lap.sector1Ms ?? null, lap.sector2Ms ?? null, lap.sector3Ms ?? null,
        lap.valid == null ? null : (lap.valid ? 1 : 0), lap.compound ?? null);

    const insertEvent = db.prepare(`
      INSERT OR IGNORE INTO events (session_id, seq, code, label, detail, session_time, vehicle_index, lap_number)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?)`);
    for (const e of body.events || [])
      insertEvent.run(s.id, e.seq, e.code ?? null, e.label ?? null, e.detail ?? null,
        e.sessionTime ?? null, e.vehicleIndex ?? null, e.lapNumber ?? null);

    const insertChange = db.prepare(`
      INSERT OR REPLACE INTO setup_changes (session_id, seq, at, field, before_value, after_value, verdict)
      VALUES (?, ?, ?, ?, ?, ?, ?)`);
    for (const c of body.setupChanges || [])
      insertChange.run(s.id, c.seq, c.at ?? null, c.field ?? null,
        c.before ?? null, c.after ?? null, c.verdict ?? null);

    const insertNote = db.prepare(`
      INSERT OR IGNORE INTO engineer_notes (session_id, seq, at, kind, text)
      VALUES (?, ?, ?, ?, ?)`);
    for (const n of body.notes || [])
      insertNote.run(s.id, n.seq, n.at ?? null, n.kind ?? null, n.text ?? null);

    if (Array.isArray(body.finalClassification) && body.finalClassification.length > 0) {
      db.prepare('DELETE FROM final_classification WHERE session_id = ?').run(s.id);
      const insertFinal = db.prepare(`
        INSERT INTO final_classification (session_id, position, vehicle_index, participant_id,
          name, race_number, team, team_color, is_player, num_laps, grid_position, points,
          pit_stops, result_status, result_label, best_lap_ms, total_race_time,
          penalties_time, num_penalties, tyre_stints, vehicle_class, car_model,
          gap_seconds, laps_behind)
        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`);
      for (const f of body.finalClassification)
        insertFinal.run(s.id, f.position, f.vehicleIndex ?? null, f.participantId ?? null,
          f.name ?? null, f.raceNumber ?? null, f.team ?? null, f.teamColor ?? null,
          f.isPlayer ? 1 : 0, f.numLaps ?? null, f.gridPosition ?? null, f.points ?? null,
          f.pitStops ?? null, f.resultStatus ?? null, f.resultLabel ?? null,
          f.bestLapMs ?? null, f.totalRaceTime ?? null, f.penaltiesTime ?? null,
          f.numPenalties ?? null, f.tyreStints ? JSON.stringify(f.tyreStints) : null,
          f.vehicleClass ?? null, f.carModel ?? null, f.gapSeconds ?? null, f.lapsBehind ?? null);
      // Derived last-known classification (LMU…) is stored but never
      // presented as the official final classification.
      if (body.finalOfficial !== false)
        db.prepare('UPDATE sessions SET official = 1 WHERE id = ?').run(s.id);
    }

    const insertChunk = db.prepare(`
      INSERT OR REPLACE INTO trace_chunks (session_id, kind, seq, t_start, hz, samples, payload)
      VALUES (?, ?, ?, ?, ?, ?, ?)`);
    for (const chunk of body.chunks || []) {
      const payload = gzipSync(Buffer.from(JSON.stringify(chunk.samples || []), 'utf8'));
      insertChunk.run(s.id, chunk.kind, chunk.seq, chunk.tStart ?? null,
        chunk.hz ?? null, (chunk.samples || []).length, payload);
    }

    for (const [key, value] of Object.entries(body.meta || {}))
      db.prepare(`INSERT OR REPLACE INTO session_meta (session_id, key, value) VALUES (?, ?, ?)`)
        .run(s.id, key, typeof value === 'string' ? value : JSON.stringify(value));

    if (body.summary) {
      const u = body.summary;
      db.prepare(`UPDATE sessions SET
          player_position = COALESCE(?, player_position),
          player_best_lap_ms = COALESCE(?, player_best_lap_ms),
          duration_seconds = COALESCE(?, duration_seconds)
        WHERE id = ?`)
        .run(u.playerPosition ?? null, u.playerBestLapMs ?? null, u.durationSeconds ?? null, s.id);
    }

    if (body.close) {
      db.prepare(`UPDATE sessions SET ended_at = ?, complete = ?,
          duration_seconds = COALESCE(?, duration_seconds) WHERE id = ?`)
        .run(body.close.endedAt || nowIso(), body.close.complete ? 1 : 0,
          body.close.durationSeconds ?? null, s.id);
    }
    refreshSize(s.id);
    db.exec('COMMIT');
  } catch (err) {
    db.exec('ROLLBACK');
    throw err;
  }
  return { ok: true, id: s.id, sizeBytes: sessionSize(s.id) };
}

function listSessions() {
  return db.prepare(`
    SELECT id, simulator, track, layout, session_type AS sessionType, detail,
      packet_format AS packetFormat, started_at AS startedAt, ended_at AS endedAt,
      duration_seconds AS durationSeconds, complete, official, favorite,
      player_position AS playerPosition, player_best_lap_ms AS playerBestLapMs,
      player_name AS playerName, player_number AS playerNumber,
      total_laps AS totalLaps, size_bytes AS sizeBytes
    FROM sessions ORDER BY started_at DESC LIMIT 200`).all()
    .map((r) => ({ ...r, complete: !!r.complete, official: !!r.official, favorite: !!r.favorite }));
}

function sessionDetail(id) {
  const session = listSessions().find((s) => s.id === id);
  if (!session) return null;
  const participants = db.prepare(`
    SELECT participant_id AS id, name, race_number AS raceNumber, team,
      team_color AS teamColor, is_player AS isPlayer,
      vehicle_class AS vehicleClass, car_model AS carModel
    FROM participants WHERE session_id = ?`).all(id)
    .map((r) => ({ ...r, isPlayer: !!r.isPlayer }));
  const laps = db.prepare(`
    SELECT participant_id AS participantId, lap_number AS lapNumber, lap_ms AS lapMs,
      sector1_ms AS sector1Ms, sector2_ms AS sector2Ms, sector3_ms AS sector3Ms,
      valid, compound FROM laps WHERE session_id = ? ORDER BY participant_id, lap_number`).all(id)
    .map((r) => ({ ...r, valid: r.valid == null ? null : !!r.valid }));
  const events = db.prepare(`
    SELECT seq, code, label, detail, session_time AS sessionTime,
      vehicle_index AS vehicleIndex, lap_number AS lapNumber
    FROM events WHERE session_id = ? ORDER BY seq`).all(id);
  const setupChanges = db.prepare(`
    SELECT seq, at, field, before_value AS before, after_value AS after, verdict
    FROM setup_changes WHERE session_id = ? ORDER BY seq`).all(id);
  const notes = db.prepare(`
    SELECT seq, at, kind, text FROM engineer_notes WHERE session_id = ? ORDER BY seq`).all(id);
  const finalClassification = db.prepare(`
    SELECT position, vehicle_index AS vehicleIndex, participant_id AS participantId,
      name, race_number AS raceNumber, team, team_color AS teamColor, is_player AS isPlayer,
      num_laps AS numLaps, grid_position AS gridPosition, points, pit_stops AS pitStops,
      result_status AS resultStatus, result_label AS resultLabel, best_lap_ms AS bestLapMs,
      total_race_time AS totalRaceTime, penalties_time AS penaltiesTime,
      num_penalties AS numPenalties, tyre_stints AS tyreStints,
      vehicle_class AS vehicleClass, car_model AS carModel,
      gap_seconds AS gapSeconds, laps_behind AS lapsBehind
    FROM final_classification WHERE session_id = ? ORDER BY position`).all(id)
    .map((r) => ({ ...r, isPlayer: !!r.isPlayer, tyreStints: r.tyreStints ? JSON.parse(r.tyreStints) : null }));
  const meta = {};
  for (const row of db.prepare('SELECT key, value FROM session_meta WHERE session_id = ?').all(id)) {
    try { meta[row.key] = JSON.parse(row.value); } catch { meta[row.key] = row.value; }
  }
  const chunkStats = db.prepare(`
    SELECT kind, COUNT(*) AS chunks, COALESCE(SUM(samples), 0) AS samples,
      COALESCE(SUM(LENGTH(payload)), 0) AS bytes
    FROM trace_chunks WHERE session_id = ? GROUP BY kind`).all(id);
  return { session, participants, laps, events, setupChanges, notes, finalClassification, meta, chunkStats };
}

const PLAYER_FIELDS = ['t','speedKmh','throttle','brake','steering','gear','drs',
  'gLateral','gLongitudinal','gVertical','worldX','worldZ','lapProgress','sector',
  'compound','tyreAgeLaps','fuelKg','lapNumber'];
const RIVAL_FIELDS = ['participantId','position','leaderGap','intervalGap','compound',
  'tyreAgeLaps','pitStops','worldX','worldZ','lapProgress'];
function readChunks(id, kind) {
  const rows = db.prepare(`
    SELECT seq, t_start AS tStart, hz, samples, payload FROM trace_chunks
    WHERE session_id = ? AND kind = ? ORDER BY seq`).all(id, kind);
  const chunks = []; let corrupt = 0;
  for (const r of rows) {
    try {
      const samples = JSON.parse(gunzipSync(r.payload).toString('utf8'));
      if (!Array.isArray(samples)) throw new Error('samples not array');
      chunks.push({ seq: r.seq, tStart: r.tStart, hz: r.hz, samples,
        sha256: createHash('sha256').update(r.payload).digest('hex') });
    } catch { corrupt += 1; }
  }
  return { chunks, corrupt };
}
function sessionExport(id) {
  const detail = sessionDetail(id); if (!detail) return null;
  const player = readChunks(id, 'player'); const rivals = readChunks(id, 'rivals');
  return { schema: 'tres-session-export', schemaVersion: 1, softwareVersion: '0.3.0',
    exportedAt: nowIso(), ...detail,
    traces: { playerFields: PLAYER_FIELDS, rivalFields: RIVAL_FIELDS,
      player: player.chunks, rivals: rivals.chunks },
    integrity: { corruptChunks: player.corrupt + rivals.corrupt,
      playerChunks: player.chunks.length, rivalChunks: rivals.chunks.length } };
}
function sessionReplay(id, from, to) {
  const detail = sessionDetail(id); if (!detail) return null;
  const lo = Number.isFinite(from) ? Math.max(0, from) : 0;
  const hi = Number.isFinite(to) && to > lo ? to : Infinity;
  const player = readChunks(id, 'player'); const rivals = readChunks(id, 'rivals');
  const pSamples = player.chunks.flatMap(c => c.samples)
    .filter(a => Array.isArray(a) && a[0] >= lo && a[0] <= hi)
    .sort((a,b) => a[0]-b[0]);
  const rSamples = rivals.chunks.flatMap(c => c.samples)
    .filter(a => Array.isArray(a) && a[0] >= lo && a[0] <= hi)
    .sort((a,b) => a[0]-b[0]);
  const duration = Math.max(detail.session.durationSeconds || 0,
    pSamples.length ? pSamples[pSamples.length-1][0] : 0,
    rSamples.length ? rSamples[rSamples.length-1][0] : 0);
  return { schema: 'tres-session-replay', schemaVersion: 1, softwareVersion: '0.3.0',
    session: detail.session, participants: detail.participants, events: detail.events,
    playerFields: PLAYER_FIELDS, rivalFields: RIVAL_FIELDS,
    playerSamples: pSamples, rivalSamples: rSamples, durationSeconds: duration,
    from: lo, to: hi === Infinity ? duration : hi,
    integrity: { corruptChunks: player.corrupt + rivals.corrupt } };
}
function circuitStats(simulator, track, sessionType, excludeId) {
  const best = db.prepare(`
    SELECT MIN(l.sector1_ms) AS s1, MIN(l.sector2_ms) AS s2, MIN(l.sector3_ms) AS s3,
      MIN(l.lap_ms) AS bestLapMs
    FROM laps l JOIN sessions s ON s.id = l.session_id
    JOIN participants p ON p.session_id = l.session_id AND p.participant_id = l.participant_id
    WHERE s.simulator = ? AND s.track = ? AND p.is_player = 1
      AND (l.valid IS NULL OR l.valid = 1)`).get(simulator, track);
  const previous = db.prepare(`
    SELECT id, started_at AS startedAt, player_position AS playerPosition,
      player_best_lap_ms AS playerBestLapMs
    FROM sessions WHERE simulator = ? AND track = ? AND session_type = ? AND id != ?
    ORDER BY started_at DESC LIMIT 1`).get(simulator, track, sessionType, excludeId || '');
  return { bestSectors: best, previous: previous || null };
}

function applyRetention(maxSessions, maxBytes) {
  const rows = db.prepare(`
    SELECT id, favorite, size_bytes AS sizeBytes FROM sessions ORDER BY started_at DESC`).all();
  let total = rows.reduce((sum, r) => sum + r.sizeBytes, 0);
  let kept = 0;
  const deleted = [];
  for (const row of rows) {
    kept += 1;
    const overCount = maxSessions > 0 && kept > maxSessions;
    const overBytes = maxBytes > 0 && total > maxBytes;
    if ((overCount || overBytes) && !row.favorite) {
      deleteSession(row.id);
      total -= row.sizeBytes;
      deleted.push(row.id);
    }
  }
  return { deleted, totalBytes: total };
}

function deleteSession(id) {
  for (const table of ['participants', 'laps', 'events', 'setup_changes', 'engineer_notes',
    'final_classification', 'trace_chunks', 'session_meta'])
    db.prepare(`DELETE FROM ${table} WHERE session_id = ?`).run(id);
  db.prepare('DELETE FROM sessions WHERE id = ?').run(id);
}

// ---- Setup library -------------------------------------------------------
// One history per simulator + track + layout + phase. The recommended setup
// is computed at read time, never stored: the favorite of the group if there
// is one, otherwise the fastest valid comparable lap. Saving a slower setup
// therefore never overwrites the recommendation. Re-saving the same setup
// values in the same group dedupes into the existing row and only improves
// its best lap (sectors follow the lap they belong to).

const cleanText = (value) => {
  const text = typeof value === 'string' ? value.trim() : '';
  return text === '' ? null : text;
};

// A lap/sector time is only comparable when it is a positive finite number;
// anything else (null, 0, negative, NaN) is stored as "no time", never as a
// filler value that could win the recommendation.
const validSeconds = (value) =>
  typeof value === 'number' && Number.isFinite(value) && value > 0 ? value : null;

// Stable stringify (sorted keys, -0 normalized) so the same setup values hash
// identically regardless of JSON key order from the client.
function canonicalJson(value) {
  if (value === null || typeof value !== 'object')
    return JSON.stringify(typeof value === 'number' && value === 0 ? 0 : value);
  if (Array.isArray(value))
    return `[${value.map(canonicalJson).join(',')}]`;
  const keys = Object.keys(value).sort();
  return `{${keys.map((k) => `${JSON.stringify(k)}:${canonicalJson(value[k])}`).join(',')}}`;
}

const setupHash = (setup) =>
  createHash('sha256').update(canonicalJson(setup), 'utf8').digest('hex');

function setupRowToJson(row, isRecommended) {
  return {
    id: row.id,
    simulatorId: row.simulator_id,
    trackId: row.track_id,
    layout: row.layout,
    phase: row.phase,
    carLabel: row.car_label,
    savedAt: row.saved_at,
    setup: JSON.parse(row.setup_json),
    bestLapSeconds: row.best_lap_seconds,
    sector1Seconds: row.sector1_seconds,
    sector2Seconds: row.sector2_seconds,
    sector3Seconds: row.sector3_seconds,
    conditions: row.conditions,
    isFavorite: !!row.is_favorite,
    isRecommended: !!isRecommended
  };
}

const SETUP_COLUMNS = `id, simulator_id, track_id, layout, phase, car_label,
  saved_at, setup_json, setup_hash, best_lap_seconds, sector1_seconds,
  sector2_seconds, sector3_seconds, conditions, is_favorite`;

// Group match is exact: a null layout only matches null-layout rows, never a
// named layout of the same track (and vice versa).
function findSetupByHash(simulatorId, trackId, layout, phase, hash) {
  return db.prepare(`SELECT ${SETUP_COLUMNS} FROM setups
    WHERE simulator_id = ? AND track_id = ? AND layout IS ? AND phase = ?
      AND setup_hash = ?`).get(simulatorId, trackId, layout, phase, hash);
}

// At most one favorite per group: marking one clears the others, so the
// favorite the driver chose is unambiguously the recommendation.
function clearGroupFavorites(simulatorId, trackId, layout, phase, exceptId) {
  db.prepare(`UPDATE setups SET is_favorite = 0
    WHERE simulator_id = ? AND track_id = ? AND layout IS ? AND phase = ?
      AND id != ?`).run(simulatorId, trackId, layout, phase, exceptId);
}

function bestSetup(simulatorId, trackId, layout, phase) {
  const row = db.prepare(`SELECT ${SETUP_COLUMNS} FROM setups
    WHERE simulator_id = ? AND track_id = ? AND layout IS ? AND phase = ?
    ORDER BY is_favorite DESC,
      CASE WHEN best_lap_seconds IS NOT NULL AND best_lap_seconds > 0 THEN 0 ELSE 1 END,
      best_lap_seconds ASC, saved_at DESC
    LIMIT 1`).get(simulatorId, trackId, layout, phase);
  if (!row) return null;
  // Favorite, or fastest valid lap, is recommended. With neither, the most
  // recent save is still returned as a fallback but flagged not recommended:
  // there is no comparable lap to call it the best.
  const isRecommended = !!row.is_favorite || validSeconds(row.best_lap_seconds) !== null;
  return setupRowToJson(row, isRecommended);
}

function saveSetup(body) {
  const simulatorId = cleanText(body.simulatorId);
  const trackId = cleanText(body.trackId);
  const phase = cleanText(body.phase);
  if (!simulatorId || !trackId || !phase)
    throw Object.assign(new Error('simulatorId, trackId and phase required'), { status: 400 });
  if (!body.setup || typeof body.setup !== 'object' || Array.isArray(body.setup))
    throw Object.assign(new Error('setup object required'), { status: 400 });

  const incoming = {
    id: cleanText(body.id) || randomUUID(),
    simulatorId, trackId, phase,
    layout: cleanText(body.layout),
    carLabel: cleanText(body.carLabel),
    savedAt: cleanText(body.savedAt) || nowIso(),
    setupJson: canonicalJson(body.setup),
    hash: setupHash(body.setup),
    bestLapSeconds: validSeconds(body.bestLapSeconds),
    sector1Seconds: validSeconds(body.sector1Seconds),
    sector2Seconds: validSeconds(body.sector2Seconds),
    sector3Seconds: validSeconds(body.sector3Seconds),
    conditions: cleanText(body.conditions),
    isFavorite: body.isFavorite ? 1 : 0
  };

  db.exec('BEGIN');
  try {
    const byHash = findSetupByHash(simulatorId, trackId, incoming.layout, phase, incoming.hash);
    const byId = db.prepare(`SELECT ${SETUP_COLUMNS} FROM setups WHERE id = ?`).get(incoming.id);
    let deduped = false;

    if (byHash) {
      // Same setup values already in this group: merge into that row. The
      // best lap only ever improves; sectors/conditions follow the lap that
      // set the best. The row takes the incoming id so the caller can
      // favorite/delete by the id it just saved with.
      deduped = true;
      const improves = incoming.bestLapSeconds !== null &&
        (byHash.best_lap_seconds === null || incoming.bestLapSeconds < byHash.best_lap_seconds);
      const keepLap = improves || byHash.best_lap_seconds === null;
      if (byId && byId.id !== byHash.id)
        db.prepare('DELETE FROM setups WHERE id = ?').run(byId.id);
      db.prepare(`UPDATE setups SET
          id = ?, car_label = COALESCE(?, car_label),
          saved_at = MAX(saved_at, ?), setup_json = ?,
          best_lap_seconds = ?, sector1_seconds = ?, sector2_seconds = ?,
          sector3_seconds = ?, conditions = ?,
          is_favorite = MAX(is_favorite, ?)
        WHERE id = ?`).run(
        incoming.id, incoming.carLabel, incoming.savedAt, incoming.setupJson,
        keepLap ? incoming.bestLapSeconds : byHash.best_lap_seconds,
        keepLap ? incoming.sector1Seconds : byHash.sector1_seconds,
        keepLap ? incoming.sector2Seconds : byHash.sector2_seconds,
        keepLap ? incoming.sector3Seconds : byHash.sector3_seconds,
        keepLap ? (incoming.conditions ?? byHash.conditions) : byHash.conditions,
        incoming.isFavorite, byHash.id);
    } else if (byId) {
      // Same id, changed values/group: update the row in place.
      db.prepare(`UPDATE setups SET
          simulator_id = ?, track_id = ?, layout = ?, phase = ?, car_label = ?,
          saved_at = ?, setup_json = ?, setup_hash = ?, best_lap_seconds = ?,
          sector1_seconds = ?, sector2_seconds = ?, sector3_seconds = ?,
          conditions = ?, is_favorite = MAX(is_favorite, ?)
        WHERE id = ?`).run(
        simulatorId, trackId, incoming.layout, phase, incoming.carLabel,
        incoming.savedAt, incoming.setupJson, incoming.hash, incoming.bestLapSeconds,
        incoming.sector1Seconds, incoming.sector2Seconds, incoming.sector3Seconds,
        incoming.conditions, incoming.isFavorite, incoming.id);
    } else {
      db.prepare(`INSERT INTO setups (id, simulator_id, track_id, layout, phase,
          car_label, saved_at, setup_json, setup_hash, best_lap_seconds,
          sector1_seconds, sector2_seconds, sector3_seconds, conditions, is_favorite)
        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`).run(
        incoming.id, simulatorId, trackId, incoming.layout, phase, incoming.carLabel,
        incoming.savedAt, incoming.setupJson, incoming.hash, incoming.bestLapSeconds,
        incoming.sector1Seconds, incoming.sector2Seconds, incoming.sector3Seconds,
        incoming.conditions, incoming.isFavorite);
    }

    const saved = db.prepare(`SELECT ${SETUP_COLUMNS} FROM setups WHERE id = ?`).get(incoming.id);
    if (saved.is_favorite)
      clearGroupFavorites(simulatorId, trackId, incoming.layout, phase, incoming.id);
    db.exec('COMMIT');
    const best = bestSetup(simulatorId, trackId, incoming.layout, phase);
    return {
      ok: true, id: incoming.id, deduped,
      isRecommended: !!best && best.id === incoming.id && best.isRecommended,
      setup: setupRowToJson(saved, !!best && best.id === incoming.id && best.isRecommended)
    };
  } catch (err) {
    db.exec('ROLLBACK');
    throw err;
  }
}

function setSetupFavorite(id, favorite) {
  const row = db.prepare(`SELECT ${SETUP_COLUMNS} FROM setups WHERE id = ?`).get(id);
  if (!row) return false;
  db.exec('BEGIN');
  try {
    db.prepare('UPDATE setups SET is_favorite = ? WHERE id = ?').run(favorite ? 1 : 0, id);
    if (favorite)
      clearGroupFavorites(row.simulator_id, row.track_id, row.layout, row.phase, id);
    db.exec('COMMIT');
  } catch (err) {
    db.exec('ROLLBACK');
    throw err;
  }
  return true;
}

function deleteSetup(id) {
  return db.prepare('DELETE FROM setups WHERE id = ?').run(id).changes > 0;
}

const server = createServer((req, res) => {
  if (token && req.headers['x-tres-token'] !== token)
    return json(res, 401, { error: 'unauthorized' });
  const url = new URL(req.url, 'http://127.0.0.1');
  if (url.pathname.startsWith('/api/v1/')) url.pathname = url.pathname.slice(7);
  const readBody = () => new Promise((resolve, reject) => {
    const parts = [];
    let size = 0;
    req.on('data', (chunk) => {
      size += chunk.length;
      if (size > 32 * 1024 * 1024) reject(new Error('body too large'));
      else parts.push(chunk);
    });
    req.on('end', () => {
      try { resolve(parts.length ? JSON.parse(Buffer.concat(parts).toString('utf8')) : {}); }
      catch (err) { reject(err); }
    });
    req.on('error', reject);
  });

  (async () => {
    try {
      if (req.method === 'GET' && url.pathname === '/health')
        return json(res, 200, { ok: true, version: '0.3.0', db: dbPath });
      if (req.method === 'POST' && url.pathname === '/ingest')
        return json(res, 200, ingest(await readBody()));
      if (req.method === 'GET' && url.pathname === '/sessions')
        return json(res, 200, { sessions: listSessions() });
      const detailMatch = url.pathname.match(/^\/sessions\/([^/]+)$/);
      if (req.method === 'GET' && detailMatch) {
        const detail = sessionDetail(decodeURIComponent(detailMatch[1]));
        return detail ? json(res, 200, detail) : json(res, 404, { error: 'not found' });
      }
      const exportMatch = url.pathname.match(/^\/sessions\/([^/]+)\/export\.json$/);
      if (req.method === 'GET' && exportMatch) {
        const data = sessionExport(decodeURIComponent(exportMatch[1]));
        return data ? json(res, 200, data) : json(res, 404, { error: 'not found' });
      }
      const replayMatch = url.pathname.match(/^\/sessions\/([^/]+)\/replay$/);
      if (req.method === 'GET' && replayMatch) {
        const data = sessionReplay(decodeURIComponent(replayMatch[1]),
          Number(url.searchParams.get('from')), Number(url.searchParams.get('to')));
        return data ? json(res, 200, data) : json(res, 404, { error: 'not found' });
      }
      const chunkMatch = url.pathname.match(/^\/sessions\/([^/]+)\/chunks$/);
      if (req.method === 'GET' && chunkMatch) {
        const kind = url.searchParams.get('kind') || 'player';
        const rows = db.prepare(`
          SELECT seq, t_start AS tStart, hz, samples, payload FROM trace_chunks
          WHERE session_id = ? AND kind = ? ORDER BY seq`)
          .all(decodeURIComponent(chunkMatch[1]), kind);
        return json(res, 200, {
          chunks: rows.map((r) => ({
            seq: r.seq, tStart: r.tStart, hz: r.hz,
            samples: JSON.parse(gunzipSync(r.payload).toString('utf8'))
          }))
        });
      }
      if (req.method === 'POST' && url.pathname === '/favorite') {
        const body = await readBody();
        db.prepare('UPDATE sessions SET favorite = ? WHERE id = ?')
          .run(body.favorite ? 1 : 0, body.id);
        return json(res, 200, { ok: true });
      }
      if (req.method === 'POST' && url.pathname === '/delete') {
        const body = await readBody();
        deleteSession(body.id);
        return json(res, 200, { ok: true });
      }
      if (req.method === 'POST' && url.pathname === '/retention') {
        const body = await readBody();
        return json(res, 200, applyRetention(body.maxSessions || 0, body.maxBytes || 0));
      }
      if (req.method === 'GET' && url.pathname === '/circuit-stats')
        return json(res, 200, circuitStats(
          url.searchParams.get('simulator') || '', url.searchParams.get('track') || '',
          url.searchParams.get('sessionType') || '', url.searchParams.get('exclude') || ''));
      if (req.method === 'POST' && url.pathname === '/setups')
        return json(res, 200, saveSetup(await readBody()));
      if (req.method === 'GET' && url.pathname === '/setups/best') {
        const simulatorId = cleanText(url.searchParams.get('simulatorId'));
        const trackId = cleanText(url.searchParams.get('trackId'));
        const phase = cleanText(url.searchParams.get('phase'));
        if (!simulatorId || !trackId || !phase)
          return json(res, 400, { error: 'simulatorId, trackId and phase required' });
        // 200 with setup:null for an empty group: "no setup yet" is a normal
        // answer, not a sidecar failure.
        return json(res, 200, {
          setup: bestSetup(simulatorId, trackId,
            cleanText(url.searchParams.get('layout')), phase)
        });
      }
      if (req.method === 'POST' && url.pathname === '/setups/favorite') {
        const body = await readBody();
        return setSetupFavorite(body.id, !!body.favorite)
          ? json(res, 200, { ok: true })
          : json(res, 404, { error: 'setup not found' });
      }
      if (req.method === 'POST' && url.pathname === '/setups/delete') {
        const body = await readBody();
        return deleteSetup(body.id)
          ? json(res, 200, { ok: true })
          : json(res, 404, { error: 'setup not found' });
      }
      if (req.method === 'POST' && url.pathname === '/shutdown') {
        json(res, 200, { ok: true });
        setTimeout(() => process.exit(0), 50);
        return;
      }
      return json(res, 404, { error: 'unknown route' });
    } catch (err) {
      return json(res, err && err.status ? err.status : 500,
        { error: String(err && err.message || err) });
    }
  })();
});

server.listen(0, '127.0.0.1', () => {
  console.log(`READY ${server.address().port}`);
});
process.on('SIGTERM', () => process.exit(0));
process.on('SIGINT', () => process.exit(0));
