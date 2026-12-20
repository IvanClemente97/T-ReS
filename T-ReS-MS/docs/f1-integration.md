# Integración F1 25 / 2026 Season Pack

## Estado

Implementación inicial en `T-ReS-MS/src/TReS.Adapters.F1`.

- `F1UdpPacketParser`: cabecera UDP de 29 bytes y estructuras 2025/2026.
- Soporta formatos 2025 (22 slots) y 2026 (24 slots), con anchuras distintas de DriverId/NetworkId/TeamId en Participants.
- `F1SnapshotMapper`: combina Session, Participants, LapData y Motion para obtener una parrilla completa con ambos deltas y posiciones XY.
- `F1UdpTelemetryAdapter`: receptor UDP sin handshake, puerto por defecto 20777 y ventana de frescura de 2 segundos para los datos dinámicos.
- Session y Participants se conservan como contexto de la Session UID activa y se actualizan cuando llegan nuevos paquetes; no caducan por separado, porque EA no garantiza que tengan la misma frecuencia que Lap Data.
- Los snapshots nuevos solo se publican cuando Lap Data está dentro de la ventana de frescura. Si deja de llegar telemetría dinámica, el snapshot deja de considerarse actual tras 2 segundos.
- Evento `FTLP`: identifica el coche/piloto que actualmente posee la vuelta rápida de sesión.
- Tests con fixtures binarios sintéticos para ambos formatos y el mapeo de vueltas, gaps, progreso, colores y fastest-lap.

## Configuración

En el juego, activar UDP telemetry y configurar el destino local:

- IP: `127.0.0.1`
- Puerto: `20777`
- Frecuencia: según preferencia; T-ReS conserva una ventana de frescura de 2 s para Lap Data.

No se ha cambiado ninguna configuración del PC ni del juego. El adaptador solo escucha el puerto; la configuración debe hacerse cuando se realice la fase local.

**Nota de producto:** el formato 2026 corresponde al paquete de temporada 2026 de F1 25. El adaptador detecta el formato por el encabezado; no presupone que exista un ejecutable independiente F1 26.

## Datos utilizados

| Campo común | Fuente | Regla |
|---|---|---|
| ParticipantId | índice de coche | `f1-car:{index}` |
| DriverId | DriverId + NetworkId | identificador compuesto del participante |
| DisplayName | Participants.name | UTF-8 fijo de 32 bytes |
| RaceNumber | Participants.raceNumber | número del coche |
| TeamColor | primera livery colour disponible | hexadecimal RGB |
| Manufacturer / TeamName | no normalizados en estos paquetes | se dejan null; no se infieren del TeamId |
| VehicleClass | Formula del paquete Session | etiqueta de fórmula |
| OverallPosition | LapData.carPosition | posición general |
| CompletedLaps | currentLapNum - 1 | contador de vueltas completadas |
| LastLap | lastLapTimeInMS | milisegundos |
| BestLap | evento FTLP | vuelta rápida actual de sesión para el coche indicado |
| Gap líder | deltaToRaceLeader | minutos + milisegundos convertidos a segundos (nativo) |
| Intervalo | deltaToCarInFront | delta con el coche de delante (nativo); el líder no tiene intervalo |
| Position | lapDistance / trackLength | TrackProgress 0..1 |
| WorldPosition | Motion (PacketId 0) m_worldPositionX/Y/Z | XYZ en metros de todos los coches; solo mientras el paquete Motion es fresco (≤2 s) |
| TrackId / circuito | Session.trackId | ID numérico de la sesión en curso; el nombre se resuelve con la tabla de la especificación UDP (ids desconocidos: «Circuito {id}») y la identidad completa es simulador+trackId+layout |

## Límites deliberados

- El paquete Motion da la posición mundial XYZ de toda la parrilla; con ella la UI dibuja los coches en el plano XZ y aprende el contorno del circuito de la trayectoria del jugador durante una vuelta completa, guardándolo por identidad de circuito (ver track-map-calibration.md). Nada está precargado para un circuito concreto: cada circuito se identifica desde el trackId de la sesión y aprende/recupera su propio trazado.
- CarTelemetry se sigue omitiendo.
- El evento FTLP informa del fastest lap de sesión actual; el mejor tiempo individual de todos los coches no se reconstruye todavía para cada participante.
- Manufacturer y TeamName se mantienen null hasta disponer de un catálogo fiable de TeamId por temporada.
- No se ha probado en F1 25 ni en 2026 Season Pack reales; solo fixtures y CI.
- La UI WPF todavía no consume snapshots y no se ha comprobado el rendimiento de mapa a 30 Hz.
- El ajuste de caché evita descartar snapshots solo porque Session o Participants no se retransmitan durante más de 2 segundos. No demuestra todavía que explique por completo los cortes de 5–10 segundos observados; hay que contrastarlo con una captura de frecuencias por Packet ID en una sesión real.

## Fuentes oficiales

- EA Sports F1 25 UDP specification: https://forums.ea.com/discussions/f1-25-technical-issues-en/2025-udp-specification/11874969
- EA Sports 2026 UDP specification / 2026 Season Pack: https://forums.ea.com/discussions/f1-26-technical-issues-en/2026-udp-specification/12986673
