# Integración F1 25 / 2026 Season Pack

## Estado

Implementación inicial en `T-ReS-MS/src/TReS.Adapters.F1`.

- `F1UdpPacketParser`: cabecera UDP de 29 bytes y estructuras de los cuatro formatos que F1 25 puede emitir: 2023 y 2024 (legacy, seleccionables en el menú del juego), 2025 nativo y 2026 Season Pack. El layout se decide solo por `m_packetFormat`: `m_gameYear` es el año del juego (25 incluso con formato legacy) y `m_packetVersion` vale 1 en estos paquetes en todos los formatos.
- Tamaños según la especificación oficial de EA: Motion 1349 B (22 coches × 60 B) en 2023-2025 y **1325 B (24 × 54 B) en 2026**, porque las fuerzas G pasaron a int16 cuantizado. Leer Motion 2026 con el stride antiguo de 60 B rechazaba todos los paquetes Motion: clasificación viva pero mapa en banda lineal, que es el fallo observado en sesión real y corregido aquí. LapData: 1131 B en 2023 (50 B/coche, deltas uint16 sin parte de minutos), 1285 B en 2024/2025 y 1399 B en 2026 (57 B/coche). Participants: 1306/1350/1284/1470 B en 2023/2024/2025/2026.
- Se lee también Session History (PacketId 11) para la mejor vuelta de cada coche, los sectores de la última vuelta completada y el historial de vueltas del jugador.
- Car Telemetry (PacketId 6) y Car Status (PacketId 7) para el panel «tu coche» y la torre: 1352/1239 B en 2023-2025 (60/55 B por coche) y **1448/1445 B en 2026** (59/59 B por coche, 24 coches): en 2026 `m_engineTemperature` pasa de uint16 a uint8 (las presiones se desplazan 1 B) y Car Status gana el float `m_ersHarvestedLimitPerLap` tras los campos de neumático, que quedan en los mismos offsets (compuesto visual 25, edad 26 dentro de cada coche).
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
- UDP Format: **2025** en F1 25 base, **2026** con el Season Pack (2024/2023 legacy también funcionan).
- UDP Send Rate: 20 Hz basta; 60 Hz da un mapa más suave.
- Broadcast Mode: Off si T-ReS MS corre en el mismo PC.

No se ha cambiado ninguna configuración del PC ni del juego. El adaptador solo escucha el puerto; la configuración debe hacerse cuando se realice la fase local.

**Nota de producto:** el formato 2026 corresponde al paquete de temporada 2026 de F1 25. El adaptador detecta el formato por el encabezado; no presupone que exista un ejecutable independiente F1 26.

## Datos utilizados

| Campo común | Fuente | Regla |
|---|---|---|
| ParticipantId | índice de coche | `f1-car:{index}` |
| DriverId | DriverId + NetworkId | identificador compuesto del participante |
| DisplayName | Participants.name | UTF-8 fijo de 32 bytes |
| RaceNumber | Participants.raceNumber | número del coche |
| TeamColor | primera livery colour disponible | hexadecimal RGB; en formatos sin livery colours (2023/2024) se usa un color representativo del equipo según TeamId (Audi/Cadillac/Konnersport/APXGP sin color: null) |
| TeamName | Participants.teamId | tabla de Team IDs del apéndice de la spec (0-9 parrilla F1, 185-194 coches '24, 476-486 coches '26 incl. Audi/Cadillac; 6/9 son AlphaTauri/Alfa Romeo en el apéndice 2023 y RB/Sauber desde 2024); ids genéricos/custom/F2 quedan null |
| Manufacturer | no normalizado en estos paquetes | null |
| VehicleClass | Formula del paquete Session | etiqueta de fórmula |
| OverallPosition | LapData.carPosition | posición general |
| CompletedLaps | currentLapNum - 1 | contador de vueltas completadas |
| LastLap | lastLapTimeInMS | milisegundos |
| BestLap | Session History (PacketId 11) | mejor vuelta de cada coche; el evento FTLP queda como respaldo |
| Gap líder | deltaToRaceLeader | minutos + milisegundos convertidos a segundos (nativo en carrera) |
| Intervalo | deltaToCarInFront | delta con el coche de delante (nativo en carrera); el líder no tiene intervalo |
| Gaps en práctica/clasificación | Session History | el juego manda los deltas LapData como centinela 65535/255 fuera de carrera; entonces gap e intervalo se derivan de la mejor vuelta de cada coche frente al líder y al coche de delante, solo si ambas mejores vueltas existen |
| Position | lapDistance / trackLength | TrackProgress 0..1 |
| WorldPosition | Motion (PacketId 0) m_worldPositionX/Y/Z | XYZ en metros de todos los coches; solo mientras el paquete Motion es fresco (≤2 s) |
| Sector actual / S1 / S2 | LapData.m_sector + sector1/2 (parte minutos + ms) | sector actual 1-3; S1/S2 son los de la vuelta en curso, null hasta completarlos |
| S3 | Session History, última vuelta completada | LapData nunca trae un S3 terminado; solo si no hay historial y el coche está en sector 1 (donde S1/S2 no nulos solo pueden ser de la vuelta anterior) se deriva última vuelta − S1 − S2 |
| Velocidad / acelerador / freno / marcha / DRS | Car Telemetry (6), todos los coches | km/h, 0..1, marcha −1=R/0=N/1-8, DRS abierto; NaN en pedales → null; solo mientras el paquete es fresco (≤2 s), y su llegada republica el snapshot sin esperar a Session/Participants |
| Compuesto / edad | Car Status (7) m_visualTyreCompound / m_tyresAgeLaps | 16 Blando, 17 Medio, 18 Duro, 7 Intermedio, 8 Lluvia (F2: 19 Superblando, 20/21/22, 15 Lluvia; clásico 9 Seco, 10 Lluvia); valor desconocido → null |
| Presiones | Car Telemetry m_tyresPressure[4] en psi | reales en los cuatro formatos; en el cable el orden es RL/RR/FL/FR (FAQ de la spec) y el dominio las expone en bar (×0,0689476) en orden FL/FR/RL/RR; conjunto a cero/NaN/fuera de rango → null |
| Vueltas totales / reloj de sesión | Session m_totalLaps, m_sessionTimeLeft, m_sessionDuration | TotalLaps null si 0; restante null si no hay duración ni tiempo; transcurrido = duración − restante solo si ambos son válidos |
| Historial de vueltas del jugador | Session History del coche del jugador | vueltas completadas (tiempo > 0) entre las primeras m_numLaps, en orden cronológico; el historial del juego manda y reemplaza la lista (sin duplicados), con detección por LapData entre ciclos; se reinicia al cambiar Session UID/formato o índice de jugador |
| TrackId / circuito | Session.trackId | ID numérico de la sesión en curso; el nombre se resuelve con la tabla de la especificación UDP (ids desconocidos: «Circuito {id}») y la identidad completa es simulador+trackId+layout |

## Límites deliberados

- El paquete Motion da la posición mundial XYZ de toda la parrilla; con ella la UI dibuja los coches en el plano XZ y aprende el contorno del circuito de la trayectoria del jugador durante una vuelta completa, guardándolo por identidad de circuito (ver track-map-calibration.md). Nada está precargado para un circuito concreto: cada circuito se identifica desde el trackId de la sesión y aprende/recupera su propio trazado.
- El panel de adaptadores muestra diagnóstico F1 por PacketId (Motion/Session/LapData/Participants/CarTelemetry/CarStatus/History: recibidos, rechazados, tamaño y antigüedad), formato detectado, tipo de sesión, circuito, deltas con valor frente a centinela y último motivo de rechazo. Una captura de ese panel dice exactamente qué está enviando el juego.
- Manufacturer se mantiene null; TeamName sale de la tabla oficial de Team IDs y queda null para ids no F1 (genérico, custom, F2) en vez de inventar un equipo.
- Probado en sesión real con clasificación viva; el fallo de Motion 2026 y los deltas centinela se corrigieron después y quedan pendientes de revalidación en pista. Motion solo se envía mientras el jugador está en control: en garaje, espectando o en pausa puede no llegar, y entonces el mapa cae a progreso de vuelta etiquetado como tal.
- La UI WPF todavía no consume snapshots y no se ha comprobado el rendimiento de mapa a 30 Hz.
- El ajuste de caché evita descartar snapshots solo porque Session o Participants no se retransmitan durante más de 2 segundos. No demuestra todavía que explique por completo los cortes de 5–10 segundos observados; hay que contrastarlo con una captura de frecuencias por Packet ID en una sesión real.

## Fuentes oficiales

- EA Sports F1 25 UDP specification: https://forums.ea.com/discussions/f1-25-technical-issues-en/2025-udp-specification/11874969
- EA Sports 2026 UDP specification / 2026 Season Pack: https://forums.ea.com/discussions/f1-26-technical-issues-en/2026-udp-specification/12986673

## Exactitud del mapa

- Con Motion fresco, cada coche se dibuja en su XY real del juego (plano XZ), nunca proyectado por progreso. La proyección por progreso es solo el último recurso cuando la fuente no da coordenadas, y la UI la etiqueta «POSICIONES PROYECTADAS (APROX.)».
- El juego no envía el contorno del circuito. El contorno mostrado es la trayectoria real aprendida conduciendo una vuelta completa (muestreo denso cada 1,5 m, sin suavizado ni simplificación, escala uniforme sin deformar proporciones), etiquetado «TRAZADO APRENDIDO». Es la línea que condujo el coche de referencia, no los bordes oficiales de la pista.
- Geometrías abiertas evaluadas y no incluidas: `bacinger/f1-circuits` (GeoJSON, MIT según su repo, pero datos no oficiales trazados desde Google Maps y layouts que pueden no coincidir con el del juego) y OpenStreetMap (ODbL, centerline real con precisión típica de 2-10 m). Ambas están en latitud/longitud: sin una calibración por circuito contra las coordenadas del juego, los coches solo podrían colocarse por progreso, es decir, aproximados. Por eso no se incluye catálogo de terceros: el trazado aprendido en coordenadas del propio juego es más exacto para este uso.
