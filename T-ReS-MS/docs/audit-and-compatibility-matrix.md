# T-ReS MS — auditoría y matriz técnica de compatibilidad

Fecha de revisión: 19/12/2026
Repositorio: `IvanClemente97/T-ReS`
Rama de trabajo: `feature/t-res-ms-windows-installer`

## 1. Auditoría del repositorio existente

### Estructura y responsabilidades

El repositorio es un monorepo con tres áreas que deben conservar su independencia:

- `T-ReS/`: dashboard Python/PySide6. Contiene dominio normalizado, registro de adaptadores, adaptador de Assetto Corsa original, puente Python dentro del juego, widgets de carrera/vuelta y pruebas.
- `LedsFanatecLinux/`: servicio y GUI Python/Linux para hardware Fanatec. Depende de interfaces/drivers Linux y systemd; no debe incorporarse como dependencia de la aplicación Windows.
- `T-ReS-MS/`: nueva aplicación Windows C#/.NET 10 y WPF, creada en la rama de trabajo. Su instalador se genera mediante Inno Setup y GitHub Actions.

La rama histórica `feature/windows-portable-exe` añade un empaquetado PyInstaller ZIP para el dashboard Python. Es una entrega distinta, no sustituye al instalador nativo T-ReS MS y no se debe fusionar automáticamente con el port C#.

### Código reutilizable como referencia funcional

- `T-ReS/src/t_res/domain/models.py`: validación de snapshots, disponibilidad explícita, unidades/rangos, timestamps, metadatos de piloto/coche, clasificación y criterio conservador para vuelta rápida.
- `T-ReS/src/t_res/adapters/assetto_corsa/source.py`: lectura robusta del snapshot JSON y Shared Memory del jugador en AC original.
- `T-ReS/integrations/assetto_corsa/TReS.py`: puente ejecutado dentro del juego; obtiene información de la parrilla mediante la API Python de Assetto Corsa y publica snapshot atómico.
- `T-ReS/src/t_res/dashboard/widgets.py` y `window.py`: referencia para el mapa, leaderboard, paneles de carrera y vuelta.
- `T-ReS/docs/adapter-architecture.md` y `support-matrix.md`: principios de adaptadores y compatibilidad declarada.

No portar literalmente la interfaz Python a C#: reutilizar el comportamiento y las reglas de dominio, separándolos del framework UI.

### Cobertura de pruebas y limitaciones observadas

- T-ReS Python tiene cuatro módulos de pruebas en el árbol principal: arquitectura de adaptadores, protocolo, widgets y colores de sectores del puente.
- LedsFanatecLinux tiene seis módulos de pruebas, pero su backend de hardware es Linux-only y queda fuera del runtime Windows de T-ReS MS.
- La rama C# contiene adaptadores iniciales para LMU, ACC, F1 25/2026, AC1 (puente JSON existente) y EVO (shared memory parcial). Todos pasan pruebas sintéticas en CI; ninguno se ha validado todavía en una sesión real de simulador.
- El dominio Python admite hasta 60 coches y conserva manufacturer/brand, vehicle_class, team_name, team_color, posiciones, vueltas, tiempos y coordenadas cuando la fuente los facilita.
- El puente AC original ya resuelve la diferencia entre Shared Memory local del jugador y API Python del juego para la parrilla.

### Auditoría de T-ReS MS en la rama actual

El PR #3 contiene 66 archivos modificados en la comparación actual con main (70 commits por delante, 0 por detrás): solución .NET 10, dominio, telemetría, cinco adaptadores, dashboard WPF, tests, documentación, configuración, instalador y workflows.

Estado comprobado:
- GitHub Actions run 6: restore, build Release, publish self-contained win-x64, Inno Setup y subida del artefacto finalizaron correctamente.
- En runs 12 y 13 (commit 38bb4a4) el job build-installer volvió a completar correctamente; legacy-regression falló al importar PySide6 porque el runner Ubuntu no tenía libEGL.so.1. Los tests de T-ReS que no dependían de Qt sí arrancaron; dos módulos Qt no pudieron importarse y las etapas posteriores (compileall y LedsFanatecLinux) quedaron omitidas.
- Corrección aplicada en commit 8992ab7: instalar libegl1 y libgl1 en el runner Ubuntu antes de los tests.
- Runs 14/15 (commit 8992ab7) y 16/17 (commit 52334aa) completaron correctamente tanto legacy-regression como build-installer. En cada pareja se superaron los 33 tests de T-ReS Python y los 28 de LedsFanatecLinux, compileall de ambos proyectos, .NET 10 restore/build Release/publish self-contained win-x64, Inno Setup y subida del artefacto. Los artefactos de las ejecuciones PR están disponibles en Actions (runs 15 y 17).
- Build Release: 0 errores y 0 advertencias en el run 12/13 (según la ejecución CI).
- PR #3 sigue abierto en borrador, sin fusionar.
- Se ha añadido `TReS.Adapters.LMU`: parser de datagramas JSON LMU-Socket, ensamblador de fragmentos ScoringVehicles, mapper de dominio y receptor UDP. El adaptador solo publica una parrilla cuando ha reunido todos los IDs esperados.
- La suite C# contiene 66 pruebas: dominio, frescura/almacenamiento, mapa, LMU, ACC, F1, AC1, EVO y coordinación de adaptadores. Runs 100/101 (HEAD `483611e`) completaron 66/66 tests, build Release, publish self-contained, Inno Setup y artefacto; regresión Python T-ReS y LedsFanatecLinux correcta. 0 errores y 0 advertencias.
- La WPF ya inicia los adaptadores, consume snapshots mediante `TelemetryCoordinator`, muestra clasificación y estados de conexión y renderiza posiciones a un objetivo de 30 Hz. El mapa actual es un scatter relativo para XYZ/2D o una banda lineal para TrackProgress; todavía no carga geometría/calibraciones de circuito.
- No se ha comprobado instalación ni arranque en el PC del usuario porque el dispositivo remoto PC_IVAN está offline.

### Hallazgos y acciones requeridas antes de cerrar la auditoría

1. Inspección y build local en `C:\Users\Ivan\Documents\GitHub\T-ReS` cuando PC_IVAN vuelva a estar online.
2. Ejecutar los tests Python existentes para establecer baseline; revisar los tests C# cuando se añadan.
3. Verificar instalación, desinstalación, actualización y arranque del instalador en Windows 10/11 x64.
4. Definir estrategia de persistencia de configuración/logs y ubicación de datos de usuario (no escribir datos mutables en Program Files).
5. Ampliar tests unitarios de normalización y adaptadores; ya existe una base inicial de 36 pruebas C#.
6. Confirmar política de versiones, firma de instalador y retención/publicación de releases.
7. Validar LMU-Socket en una sesión real; el parser y el receptor solo se han comprobado con fixtures y UDP loopback de CI.

**Estado del paso 1:** auditoría documental y de estructura remota completada; auditoría local, ejecución de tests y prueba de instalación pendientes por PC_IVAN offline. No se considera cerrada al 100 %.

## 2. Matriz técnica preliminar por simulador

La clasificación separa datos del coche del jugador, datos de parrilla, identidad, tiempos y posición espacial. Que un juego publique telemetría del jugador no significa que exponga el campo completo.

| Simulador / interfaz | Datos disponibles y cobertura | Transporte / frecuencia conocida | Requisitos y limitaciones |
|---|---|---|---|
| Assetto Corsa original (2014) | Shared Memory: telemetría del jugador. API Python dentro del juego: coches conectados, posiciones, clasificación, tiempos y metadatos locales de coche/skin. | Shared Memory y puente JSON local. La frecuencia real del puente debe medirse en sesión. | Mantener el puente existente como referencia; crear un puente compatible con Windows y contrato versionado. Marca, clase y equipo dependen de los metadatos instalados. |
| Assetto Corsa Competizione (ACC) | Shared Memory: principalmente coche local. UDP Broadcasting API: sesión, Entry List/driver info, actualizaciones de todos los coches, posición oficial/categoría, spline, vueltas, deltas y tiempos. | UDP Broadcast API; protocolo versionado. La tasa efectiva debe medirse y configurarse. | Activar API en `broadcasting.json`, configurar puerto y credenciales; implementar registro/handshake, cachear Entry List y reconciliar índices de coche/conductor. No confundir shared memory ACC con el broadcast de parrilla. |
| F1 25 (formato 2025) | UDP: participantes, vueltas/posiciones, clasificación, tiempos y telemetría. Motion espacial detallado es principalmente del coche del jugador; LapData aporta progreso/distancia por coche, no una nube XYZ completa de toda la parrilla. | UDP; formato binario little-endian, cabecera de 29 bytes. Frecuencia configurable en el juego. | Parser específico 2025; validar tamaños exactos y packetId. El mapa de rivales, si se implementa, será una proyección por progreso de vuelta sobre geometría del circuito, no posición mundial medida de cada coche. |
| F1 25 — 2026 Season Pack (formato UDP 2026, denominado habitualmente F1 26 por herramientas) | Amplía la parrilla de 22 a 24 y cambia estructuras/tamaños; incluye paquete CarTelemetry2. Mantiene limitaciones de posición mundial de la parrilla. | UDP; cabecera de 29 bytes; formato seleccionado en ajustes del juego. | Parser 2026 separado del parser 2025. No asumir que es un ejecutable F1 26 independiente: la fuente oficial consultada lo denomina F1 25: 2026 Season Pack. Confirmar qué producto/juego concreto está instalado antes de etiquetarlo en UI. |
| Le Mans Ultimate (LMU) | Plugin LMU-Socket 0.2.2: telemetría del jugador o de todos los coches (telemetry=2); scoring con parrilla completa por fragmentos, nombres, coche, clase, posición, vueltas, mejores/últimas vueltas, gaps y coordenadas XYZ. | UDP JSON; telemetría publicada aproximadamente 100 veces/s y scoring aproximadamente 5 veces/s según el plugin comunitario. Los fragmentos de scoring deben ensamblarse por secuencia/chunk. | Requiere instalar/activar plugin y configurar recepción. Revisar licencia, versión, integridad y distribución del DLL antes de empaquetarlo. El nombre del vehículo no equivale necesariamente a un campo manufacturer; usar catálogo de coches validado o dejar fabricante no disponible. |
| Assetto Corsa EVO | Shared Memory `Local\\acevo_pmf_graphics` + `Local\\acevo_pmf_static`: coordenadas XYZ de hasta 60 coches activos; `car_ids` puede asociar GUID a cada slot. Los campos de nombre/modelo, posición, vueltas y gaps son principalmente del jugador. | Windows named shared memory; gráficos por frame y bloque estático por sesión. | Adaptador experimental mapea todas las coordenadas y GUID/slot. No se inventan nombres, categorías, clasificación oficial ni vueltas/gaps de rivales; validar offsets y presencia de `car_ids` en el build instalado. |

## 3. Decisiones de arquitectura derivadas de la matriz

1. Un adaptador independiente por juego y por formato de protocolo: `AC`, `ACC`, `F1-2025`, `F1-2026`, `LMU`, `ACEVO`.
2. Recepción de UDP/Shared Memory fuera del hilo UI; snapshots inmutables y canales acotados para no bloquear el render.
3. El objetivo visual de 30 Hz es una tasa de render, no una afirmación de que todas las fuentes entreguen 30 muestras/s. Interpolar solo entre muestras válidas, conservar timestamp/frescura original y marcar datos caducados.
4. Separar `Manufacturer`, `TeamName`, `VehicleClass` y `TeamColor`. No deducir fabricante desde equipo ni usar color supuesto.
5. Posición espacial y progreso de vuelta son conceptos diferentes. El modelo debe indicar el tipo de coordenada y el adaptador no debe presentar progreso proyectado como XYZ real.
6. Cada campo debe incluir disponibilidad/fuente y unidades; los campos no expuestos se mantienen como no disponibles.
7. EVO permite mapa de posiciones de todos los coches desde Graphics shared memory, pero la clasificación/identidad humana y categorías de rivales siguen incompletas. Se necesita API/plugin adicional o datos oficiales por coche para cerrar esa brecha.

## 4. Orden de implementación recomendado

1. Completar auditoría local y baseline de tests en Windows.
2. Consolidar contrato de dominio C# (IDs estables, clase/categoría, unidades, origen temporal, frescura, disponibilidad por campo, tipo de coordenadas).
3. Spike de transporte y parser con fixtures reales anonimizadas: ACC UDP, F1 2025/2026 UDP y LMU UDP/Shared Memory.
4. Implementar primero LMU y ACC (mejor cobertura de parrilla y coordenadas); después F1 2025/2026 con mapas por progreso; después AC original puente Windows.
5. EVO en estado experimental/limitado hasta que la fuente de datos permita parrilla completa.
6. Añadir pruebas de parser, pérdida/reordenación/fragmentación de paquetes, stale data, cambios de sesión, driver swaps, multicategoría y consistencia de clasificación.
7. Portar UI y mapa tras estabilizar el contrato y validar el pipeline de snapshots.


## 5. Auditoría estática ampliada de la base C#/.NET

Revisión de la solución y sus ampliaciones en la rama actual (solo GitHub y runners alojados; sin acceso al PC):

- La solución contiene Domain, Telemetry, TrackData, Diagnostics, App, Domain.Tests y adaptadores LMU, ACC, F1, AC1 y EVO.
- El dominio conserva marca, modelo, equipo y clase como campos separados. Añade identidad estable de participante, fase/sesión, posición tipada y gap con semántica/unidad explícitas.
- `TelemetrySnapshotValidator` valida frescura, IDs/posiciones duplicados, vueltas y tiempos, coordenadas y gaps.
- `LatestSnapshotStore` conserva la última muestra válida por simulador, rechaza muestras inválidas o fuera de orden y deja de servir muestras caducadas.
- `TelemetryCoordinator` inicia y consulta cada adaptador fuera del hilo UI, publica snapshots validados cada 33 ms y expone estados/detalles de conexión, recuento de polls, snapshots aceptados/invalidos y duración media de lectura.
- `TelemetryDiagnosticsCollector` agrega paquetes recibidos/rechazados para UDP, lecturas/muestras para AC1/EVO, último timestamp, errores y métricas de polling.
- `MainWindow` consulta el coordinador mediante `DispatcherTimer` a 33 ms, muestra DataGrid de clasificación, métricas/estados de adaptadores y marcadores relativos; la tabla evita rebinding si las filas no cambian y el mapa no representa geometría de pista inexistente.
- `TrackMapProjection` interpola progreso sobre una centerline y proyecta coordenadas mundiales mediante calibración afín de tres puntos, con selección de los dos ejes horizontales del simulador.
- `TReS.Adapters.LMU` parsea ScoringInfoV01/ScoringVehicles, reúne chunks de una misma secuencia, mapea la parrilla completa y escucha UDP.
- `AdapterDiagnostics` sigue siendo un modelo de datos; aún no existe un recolector/logging de diagnóstico conectado.
- `MainWindow.xaml` ya contiene dashboard WPF enlazado por ItemsSource a snapshots: leaderboard, panel de adaptadores y render de mapa/progreso. Aún no hay MVVM separado, carga de track definitions ni calibración visual por circuito.
- AC1 depende del puente Python instalado y de la ruta `ac1SnapshotPath`. EVO ofrece coordenadas XYZ de todos los coches; el log de servidor dedicado opcional puede aportar nombres/modelos y vueltas, con orden provisional en práctica/clasificación. Las categorías/colores y posiciones oficiales de rivales en carrera siguen sin estar disponibles.

### Brechas pendientes antes de cerrar arquitectura e integración

1. Integrar procedencia por campo y timestamps de captura/recepción en los valores que publiquen los adaptadores; `FieldProvenance` y `TelemetryField<T>` ya están definidos, pero todavía no se aplican de forma general.
2. Mantener semántica explícita para gaps, vueltas, posiciones y coordenadas; los campos legacy `GapToLeader` y `WorldX/Y/Z` siguen existiendo por compatibilidad y no deben ser la fuente preferida de adaptadores nuevos.
3. Completar catálogos/calibraciones de circuitos por simulador y comprobar que las unidades/ejes corresponden a cada fuente.
4. Ampliar validaciones para reinicios de sesión, entradas que desaparecen, relevos, parrillas parciales y reconexiones.
5. Ampliar fixtures para cambios de sesión/driver swap y ejecutar pruebas de integración reales de LMU, ACC, F1, AC1 y EVO cuando el PC esté disponible.
6. Añadir exportación/retención de diagnósticos y una pantalla de edición de configuración; ya hay recolector conectado y validación/saneado de settings al inicio.
7. Definir firma, versionado y publicación estable del instalador.

**Conclusión:** hay adaptadores iniciales para los seis objetivos (LMU, ACC, F1 25/2026, AC1 y EVO), un coordinador común y un dashboard WPF conectado. CI valida 66 tests, regresiones Python y la generación del instalador. No se ha probado ninguna sesión real ni el arranque en Windows local; el mapa aún no usa geometría calibrada y EVO sigue incompleto en clasificación/categorías.

## 6. Contrato, mapa y primera integración de LMU

- `TelemetryPosition` distingue `World3D`, `TrackLocal2D` y `TrackProgress`.
- `GapMeasurement` declara semántica y unidad.
- `ParticipantId` separa la identidad del coche/entrada de `DriverId`.
- `TelemetrySnapshotValidator` y `LatestSnapshotStore` impiden publicar muestras inválidas, antiguas o fuera de orden.
- `TrackMapProjection` interpola progreso y aplica una transformación afín calibrada con tres puntos; los ejes horizontales se pueden seleccionar como X/Y/Z según cada simulador.
- `LmuScoringChunkAssembler` reúne datagramas por `mScoringSeq` y publica únicamente cuando están presentes todos los IDs esperados.
- `LmuUdpTelemetryAdapter` escucha el puerto UDP configurable (por defecto 5000) y mapea clasificación/posición al dominio común.
- `AccBroadcastingPacketParser` interpreta mensajes binarios de protocolo v2; `AccUdpTelemetryAdapter` registra el cliente, solicita Entry List/Track Data y espera metadatos completos y muestras recientes de toda la parrilla antes de publicar.
- `AccSnapshotMapper` normaliza posiciones oficiales y de categoría, vueltas, tiempos, equipo, modelo y categoría. No inventa manufacturer ni gaps no expuestos por el protocolo.
- `TReS.Adapters.F1` admite cabeceras/paquetes F1 25 (formato 2025) y F1 25: 2026 Season Pack (formato 2026), 22/24 coches, Participants, LapData, posición por progreso, delta a líder y evento FTLP para identificar al piloto con la vuelta rápida.
- El workflow ejecuta `dotnet test` antes del build Release. En runs 70/71, la suite C# se ejecutó correctamente con 53 pruebas (incluyendo ambos formatos F1), y el build Release también terminó correctamente; el empaquetado está en curso al registrar esta revisión.
- CI detectó y permitió corregir errores reales durante el desarrollo: la selección de ejes en la proyección, el tipo de memoria del parser JSON y la referencia del proyecto Telemetry desde el adaptador LMU. Los runs finales del commit de integración pasaron.

**Limitación:** no se ha instalado el plugin externo ni probado una sesión real de LMU. La integración depende de LMU-Socket 0.2.2, que no se redistribuye con el instalador. Consulta [lmu-integration.md](lmu-integration.md) para configuración, campos y límites.

## Fuentes técnicas consultadas

- EA — F1 25 / 2026 Season Pack UDP specification: https://forums.ea.com/blog/f1-games-game-info-hub-en/ea-sports%E2%84%A2-f1%C2%AE25-2026-season-pack-udp-specification/12187347
- F1 25 legacy UDP discussion: https://forums.ea.com/discussions/f1-25-general-discussion-en/discussion-f1%C2%AE25-udp-specification/12187351
- LMU-Socket 0.2.2 (plugin comunitario, documentación del autor): https://community.lemansultimate.com/index.php?threads/lmu-socket-0-2-%E2%80%93-lmu-telemetry-and-scoring-as-json-over-udp.8229/
- LMU telemetry recording oficial (DuckDB recording, no confundir con API realtime): https://guide.lemansultimate.com/hc/en-gb/articles/14524956311695-Telemetry-Recording
- ACC Broadcasting API decoder (implementación de referencia): https://github.com/angel-git/acc-broadcasting
- ACC shared memory / UDP broadcast context: https://github.com/TinyPedal/TinyPedal
- AC EVO shared memory reference comunitaria: https://github.com/albertowd/live-telemetry-evo/blob/develop/docs/SHARED_MEMORY.md
- AC EVO limits on opponents/standings: https://rookie-overlay.com/en/assetto-corsa-evo-overlay
- AC EVO official shared memory Rust reference: https://github.com/dSyncro/acevo-shared-memory
- rFactor2/LMU shared memory plugin reference: https://github.com/TheIronWolfModding/rF2SharedMemoryMapPlugin

Las fuentes comunitarias se usan como referencias de implementación, no como garantía contractual del fabricante del juego. La compatibilidad final requiere pruebas con las versiones concretas instaladas.


## 7. Integración inicial LMU

Consulta [lmu-integration.md](lmu-integration.md) para el protocolo, configuración externa, campos normalizados, ensamblado de parrilla y limitaciones. El parser, el adaptador UDP y sus pruebas están implementados, pero la sesión real de LMU queda pendiente de PC.


## 8. Integración inicial ACC

Consulta [acc-integration.md](acc-integration.md) para el protocolo Broadcasting API v2, la configuración de `broadcasting.json`, la reconciliación de Entry List/RealtimeCarUpdate, los campos normalizados y las limitaciones. El parser y mapper pasan fixtures de CI; no se ha conectado a una sesión real de ACC.


## 9. Integración inicial F1 25 / 2026 Season Pack

Consulta [f1-integration.md](f1-integration.md) para el formato UDP 2025/2026, el uso de Participants/LapData/FTLP, la proyección por progreso y las limitaciones. El adaptador escucha UDP en el puerto 20777 y no necesita handshake. No se ha probado una sesión real.


## 10. Integración inicial AC1 (puente JSON)

Consulta [ac1-integration.md](ac1-integration.md). El adaptador C# lee el `telemetry.json` que genera el puente Python existente en la carpeta del plugin, respeta la escritura atómica y valida protocolo, timestamp y parrilla. Mapea brand, vehicle_class, team_name, team_color, posiciones oficiales/realtime, best lap y coordenadas X/Z. No se ha instalado el plugin ni validado en juego.

## 11. Integración experimental Assetto Corsa EVO

Consulta [evo-integration.md](evo-integration.md). El adaptador lee `Local\\acevo_pmf_graphics` y `Local\\acevo_pmf_static`, usa `active_cars`, `car_coordinates[60][3]` y el campo comunitariamente documentado `car_ids[60][2]` para dibujar todos los coches activos y reconocer el jugador por GUID. Opcionalmente puede leer el log de un servidor dedicado para enriquecer nombres/modelos, vueltas y best/last lap; en práctica/clasificación deriva un orden provisional por mejor vuelta. En carrera no inventa posiciones ni gaps a partir de cruces de línea. La categoría y el color siguen sin estar disponibles por rival. Los offsets y la extensión `car_ids` requieren confirmación en el build instalado.


## 12. Coordinación y dashboard WPF

- `TelemetryCoordinator` inicia todos los adaptadores configurados y los consulta cada 33 ms en tareas separadas. Publica únicamente snapshots validados en `LatestSnapshotStore` y expone estado/detalle por simulador.
- `MainWindow` consume snapshots a través de un `DispatcherTimer` de 33 ms. La tabla muestra solo posiciones que aporta la fuente; no ordena artificialmente entradas sin posición.
- El mapa dibuja XYZ/TrackLocal2D en coordenadas relativas o TrackProgress en una banda lineal. La geometría real del circuito y la calibración siguen pendientes; no se inventa una silueta de pista.
- Configuración de puertos, rutas y simulador preferido: [application-configuration.md](application-configuration.md), con ejemplo en `settings.example.json`. El fichero real se lee desde `%LOCALAPPDATA%\\T-ReS-MS\\settings.json`; puertos, intervalos, rutas y simulador preferido se validan y se normalizan al iniciar.
- CI runs 126/127 (commit `58b8dd3`): 66/66 tests C#, build Release, publish, Inno Setup y artefacto completados; regresión Python también superada. En run 135 (commit `b383494`) los 66 tests también pasan; el empaquetado estaba en curso al actualizar. El render a 30 Hz es el objetivo de diseño, no una medición de rendimiento real.
