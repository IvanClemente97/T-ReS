# Pruebas sintéticas de continuidad y malfunction

**Objetivo:** comprobar que T-ReS MS recibe y lista telemetría de forma
constante, sin cortes, para cada simulador, y que los datos fallidos no lo
tumban ni dejan snapshots obsoletos servidos como actuales. Es la prueba
pedida tras la sesión real de F1 25 en Zandvoort (issue #4), donde se
observaron interrupciones de 5–10 s.

Las pruebas viven en
`tests/TReS.Domain.Tests/Synthetic/` y corren dentro del `dotnet test` que
ya ejecuta el job `build-installer` en el runner Windows de GitHub Actions.
No requieren los juegos ni tocar el workflow.

## Cómo se alimenta cada simulador

Cada alimentador impersona al simulador en su transporte real, con 4 coches
cuyo progreso/coordenadas avanzan de forma coherente, y todos corren a la
vez contra los adaptadores reales y el `TelemetryCoordinator` (polling de
20 ms, edad máxima 2 s), que es lo que ve la UI.

| Simulador | Transporte | Cadencia |
|---|---|---|
| F1 25 | UDP (puerto libre en loopback; en producción 20777) | LapData 20 Hz; Session y Participants cada 5 s, como en el juego, para cubrir la regresión del issue #4 |
| LMU | UDP JSON estilo LMU-Socket (puerto libre; en producción 5000) | Sesión + parrilla completa 10 Hz |
| ACC | Servidor falso Broadcasting API v2 UDP: responde al registro, sirve EntryList/TrackData y emite realtime | RealtimeUpdate 2 Hz; RealtimeCarUpdate de los 4 coches 10 Hz |
| AC1 | Archivo JSON del puente Python, reescrito atómicamente | 5 Hz con `published_at_unix_s` nuevo en cada escritura |
| EVO | Memoria compartida con nombre (`Local\acevo_pmf_graphics` / `Local\acevo_pmf_static`, 8192/2048 bytes) creada por la prueba y abierta en solo lectura por el adaptador | Mutación de coordenadas 10 Hz |

## Prueba de continuidad (15 s)

Durante 15 segundos se observan los snapshots que el coordinador sirve y se
mide, por simulador: número de snapshots distintos (por `SourceTimestamp`),
hueco máximo entre snapshots distintos, coches listados y avance de la
posición/progreso. Se exige un mínimo de snapshots muy por debajo de la
cadencia del alimentador (F1 ≥ 100, LMU/ACC/EVO ≥ 60, AC1 ≥ 30), hueco
máximo < 1 s, 4 coches listados, progreso avanzando, cero snapshots
inválidos y cero paquetes/muestras rechazados. Las métricas se escriben en
el resumen del run de GitHub Actions (`GITHUB_STEP_SUMMARY`).

## Prueba de malfunction

Con todos los alimentadores en marcha se suceden cuatro fases sin reiniciar
nada:

1. **Datos sanos** hasta que cada simulador lista 4 coches.
2. **Datos fallidos (2 s)** en cada transporte a la vez: datagramas
   aleatorios y truncados; F1 con parrilla desbordada (`NumberOfActiveCars`
   99), más de 4 colores, UID de sesión ajeno, distancia NaN y posiciones
   duplicadas; LMU con JSON de raíz no-objeto (`[]`), JSON truncado, tipos
   erróneos, parrilla sobre-completa y literal `NaN`; ACC con tipo
   desconocido, evento no implementado, paquete truncado, `splitCount` 17,
   registro rechazado, posición NaN y coche desconocido; AC1 con archivo
   corrupto, obsoleto, protocolo erróneo y literal `NaN`; EVO con
   `activeCars` 61, GUID duplicados y coordenadas NaN.
3. **Silencio (3,5 s):** ningún snapshot obsoleto debe seguir sirviéndose
   como actual tras superar la edad máxima.
4. **Recuperación:** datos sanos otra vez; cada simulador debe volver a
   listar 4 coches sin reiniciar adaptadores ni coordinador, con los
   rechazos contados en los diagnósticos y sin estado `Faulted`. El primer
   LapData F1 de la recuperación lleva `PacketVersion` 9 a propósito.

## Fallos encontrados por estas pruebas y corregidos

- **F1:** `TryGetPacketId` leía el offset 5 (`PacketVersion`) en vez del 6
  (`PacketId`), así que cualquier paquete válido con `PacketVersion` fuera
  de 1–4 se ignoraba en silencio.
- **F1 y ACC:** los parsers lanzaban `InvalidDataException` (parrilla
  desbordada, más de 4 colores, `splitCount` > 16) sin capturarla; escapaba
  al bucle de recepción y lo terminaba para siempre.
- **LMU:** un datagrama JSON válido con raíz no-objeto (`[]`) lanzaba
  `InvalidOperationException` en `TryGetPacketType` y también mataba el
  bucle de recepción.

## Límites honestos

- No sustituye una sesión real: no prueba el juego, el plugin LMU-Socket,
  el puente Python de AC1 ni el layout real de EVO en el equipo de Ivan,
  solo que los adaptadores y el coordinador sostienen el ritmo y se
  recuperan de datos fallidos.
- No ejercita la UI WPF; observa el coordinador, que es su fuente de datos.
- EVO no puede detectar silencio por sí mismo: el layout leído no trae
  timestamp del juego y el adaptador fabrica la hora de lectura, así que
  datos congelados parecen frescos. La fase de silencio de EVO se simula
  con `activeCars = 0` (sin sesión), no con bytes congelados.
- Los umbrales son anti-flaky para un runner compartido; un hueco < 1 s en
  CI no garantiza la misma fluidez en el PC de Ivan con el simulador
  cargando la CPU.


## Deltas y mapa

El alimentador F1 también envía el paquete Motion (XYZ de todos los coches)
a 20 Hz y la prueba de continuidad afirma que la clasificación lista el gap
al líder y el intervalo con el coche de delante (nativos en LapData) y las
posiciones XY. La fase malfunction incluye Motion truncado y Motion con
coordenadas NaN: la recepción no debe caerse ni publicar posiciones
inválidas. El aprendizaje del contorno por identidad de circuito se prueba
aparte con dos circuitos sintéticos distintos que aprenden, se persisten y
se recuperan sin cruzarse.
