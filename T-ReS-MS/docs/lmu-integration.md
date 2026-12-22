# Integración de Le Mans Ultimate (LMU)

## Estado

Implementación inicial en C# bajo `T-ReS-MS/src/TReS.Adapters.LMU`.

- `LmuJsonPacketParser`: interpreta `ScoringInfoV01` y `ScoringVehicles`.
- `LmuScoringChunkAssembler`: agrupa fragmentos por `mScoringSeq` y vehículos únicos por `mID`.
- `LmuSnapshotMapper`: convierte una parrilla completa al dominio compartido.
- `LmuUdpTelemetryAdapter`: escucha UDP, por defecto en el puerto 5000, y publica snapshots recientes.
- Tests: fixtures JSON, fragmentación/reensamblado, mapeo de identidad/posición y recepción UDP local.

## Requisito externo

La integración utiliza el plugin comunitario **LMU-Socket 0.2.2** como fuente UDP. El plugin no se incluye en el instalador ni se redistribuye desde este repositorio. Antes de cualquier distribución conjunta se debe revisar su licencia, versión y checksum desde su repositorio oficial.

Configuración documentada del plugin:

- Destino por defecto: `127.0.0.1:5000`.
- `scoring=1`: necesario para recibir sesión y parrilla.
- `telemetry=0`: suficiente para la primera versión de clasificación y mapa cuando ScoringVehicles incluye posición.
- `telemetry=2`: opción para obtener telemetría detallada de todos los coches en una fase posterior.
- `broadcast=0`: preferido para escucha local. Si otro programa ya consume el destino unicast, el plugin puede no entregar los datagramas a T-ReS; cerrar el otro consumidor o valorar broadcast solo en una red local de confianza.

No hay handshake ni canal de vuelta: el plugin emite datagramas JSON independientes. El adaptador ignora los mensajes de telemetría detallada y de sistema que no necesita para la primera tabla/mapa.

## Cobertura y normalización

| Campo común | Fuente LMU | Regla |
|---|---|---|
| ParticipantId | `mID` | `lmu-entry:{mID}`, identidad estable del coche/entrada |
| DriverId | `mDriverName` | Identificador normalizado por nombre; no existe un ID estable de piloto en el paquete de scoring descrito |
| DisplayName | `mDriverName` | Nombre mostrado |
| CarModel | `mVehicleName` | Modelo/nombre del vehículo |
| Manufacturer | No disponible como campo independiente | Se deja null; no se infiere de `mVehicleName` |
| TeamName | No disponible en el scoring expuesto | Se deja null |
| VehicleClass | `mVehicleClass` | Clase del vehículo |
| OverallPosition | `mPlace` | Posición general |
| ClassPosition | No expuesta en el scoring usado | Se deja null |
| CompletedLaps | `mTotalLaps` | Vueltas completadas |
| BestLap / LastLap | `mBestLapTime` / `mLastLapTime` | Segundos convertidos a TimeSpan si son positivos |
| Gap | `mTimeBehindLeader` / `mLapsBehindLeader` | Gap temporal en segundos; si falta, gap en vueltas |
| Position | `mPos.x/y/z` | Posición mundial si están presentes los tres ejes |
| Position fallback | `mLapDist / ScoringInfo.mLapDist` | Progreso normalizado 0..1; se marca como TrackProgress, no como XYZ |

La marca del fabricante no se deduce del texto del modelo. El adaptador conserva la ausencia de fabricante/equipo/clasificación de clase para no inventar información.

## Integridad de parrilla

- `ScoringVehicles` puede llegar fragmentado en varios datagramas.
- El ensamblador combina los fragmentos de una misma secuencia y deduplica por `mID`.
- Solo marca la parrilla completa cuando el número de IDs únicos alcanza `mNumVehicles` de `ScoringInfoV01`.
- Si faltan fragmentos, mantiene la última muestra válida hasta que caduque; no publica una parrilla parcial como si fuese completa.
- Si cambia la secuencia de scoring o se detecta cambio de circuito/sesión, se reinicia el ensamblador.

## Limitaciones pendientes

- No se ha probado contra una sesión real de LMU; solo fixtures sintéticos derivados del protocolo documentado 0.2.2 y UDP loopback en CI. No declarar corregido hasta la sesión real de Ivan.
- El código no instala ni configura el plugin externo ni escribe en la carpeta del juego.
  AJUSTES → «Comprobar LMU» diagnostica en solo lectura: DLL presente, `Enabled`/`scoring`/
  `telemetry`/`debug` en `CustomPluginVariables.JSON`, y si llegan datagramas/scoring en UDP 5000
  (distingue plugin ausente, scoring=0 y parrilla incompleta). «Copiar configuración recomendada»
  deja en el portapapeles la entrada exacta para pegar y reiniciar LMU.
- Parser tolerante a variantes del plugin: tipo en minúsculas, números como texto o decimal,
  campos opcionales ausentes, `mPos` como array y un vehículo malformado no tumba el chunk.
  Se leen `mIsPlayer` (antes el jugador nunca se marcaba), `mTimeBehindNext`, `mNumPitstops`,
  `mInPits`, sector y sectores best/last cuando vienen; fase desde `mSession`
  (0/1 práctica, 2 clasificación, 3 warmup, 4 carrera; resto Unknown) y tiempo restante
  `mEndET-mCurrentET`.
- La fase de sesión numérica de LMU todavía se conserva como desconocida en el dominio hasta validar el mapeo de enumeraciones.
- No se dispone de manufacturer, team name ni class position en los campos de scoring utilizados.
- El adaptador consume `TelemInfoV01` (marcha, acelerador, freno, dirección,
  combustible y velocidad por `mLocalVel`) y lo fusiona por `mID` con el
  scoring: la traza de análisis por vuelta de LMU-Socket tiene canales reales.
- Sectores ISI: `mSector` 0 = sector 3, 1 = sector 1, 2 = sector 2;
  `mLastSector2`/`mBestSector2` son acumulativos (S1+S2), así que S2 y S3 de
  la última vuelta son diferencias de la misma vuelta. No existe un mejor S3
  real en el scoring ISI (los campos best vienen de vueltas distintas) y no
  se inventa: la torre muestra S1/S2/S3 de la última vuelta completada.
- La torre agrupa por clase real (`mVehicleClass`: Hypercar, LMGT3…) con chip
  de clase y posición en clase cuando hay multiclass.
- Los timestamps del snapshot representan hora local de recepción, no reloj UTC de captura del simulador.

## Fuentes

- LMU-Socket 0.2.2, autor del plugin y documentación de protocolo: https://community.lemansultimate.com/index.php?threads/lmu-socket-0-2-%E2%80%93-lmu-telemetry-and-scoring-as-json-over-udp.8229/
- Página 2: explicación del campo `mTimeBehindLeader`, `mLapsBehindLeader`, `mVehicleClass`, `mVehicleName` y configuración de telemetría de todos los coches: https://community.lemansultimate.com/index.php?threads/lmu-socket-0-2-%E2%80%93-lmu-telemetry-and-scoring-as-json-over-udp.8229/page-2
