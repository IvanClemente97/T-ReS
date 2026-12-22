# Replay, exportación JSON y API local (interno «0.2.1», software 0.2.0)

Suma a la interfaz aprobada y al HISTORIAL existente; no sustituye nada.

## Replay de sesiones grabadas

En HISTORIAL, «▶ Replay» carga la traza de la sesión seleccionada y la
reproduce en la propia pestaña: play/pausa, deslizador de búsqueda y
velocidad 0,5×/1×/2×/4×/8×. Muestra tiempo, velocidad, marcha, gas,
freno, sector, progreso de vuelta y coches presentes en la traza de
rivales. Es solo lectura de lo grabado (jugador 20 Hz, rivales 2 Hz):
nunca se inyecta en el pipeline en vivo, no se regraba y no aprende
trazados. Sesiones sin traza lo dicen y no inventan datos.

## Exportación JSON

«⬇ JSON» guarda la sesión completa: cabecera, participantes, vueltas,
eventos, setup y cambios, notas del ingeniero, clasificación final,
metadatos y trazas descomprimidas con leyenda de campos
(`playerFields`/`rivalFields`), hash SHA-256 por bloque e integridad
(bloques corruptos contados y omitidos, nunca servidos como buenos).
Esquema `tres-session-export` v1, `softwareVersion: 0.2.0`. El CSV de
vueltas sigue existiendo.

## API local v1

El sidecar Node.js sigue escuchando solo en `127.0.0.1`, puerto efímero
y token aleatorio por arranque (`x-tres-token`); sin token, 401. Rutas
versionadas (las antiguas sin prefijo siguen funcionando):

- `GET /api/v1/health`
- `GET /api/v1/sessions`
- `GET /api/v1/sessions/:id` (detalle)
- `GET /api/v1/sessions/:id/export.json`
- `GET /api/v1/sessions/:id/replay?from=<s>&to=<s>` (ventana opcional)
- `GET /api/v1/sessions/:id/chunks?kind=player|rivals`

Esquema de replay `tres-session-replay` v1 con `playerSamples`,
`rivalSamples`, duración e integridad. Nada sale del PC; no hay
WebSocket en esta fase (el sondeo local con token cubre el contrato y
evita abrir otro canal sin necesidad demostrada).

## Pruebas

Tests sintéticos etiquetados del sidecar (`history.test.mjs`): round-trip
ingesta → export JSON (hash e integridad) → replay con ventana, alias
`/api/v1`, 404 honesto y 12 lecturas concurrentes. No sustituyen la
validación de Ivan con una sesión real grabada en su PC.
