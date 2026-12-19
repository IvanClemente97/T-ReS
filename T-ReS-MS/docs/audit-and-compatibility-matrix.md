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
- En la matriz actual solo AC original tiene adaptador funcional y validación en vivo (documentada en Linux/Proton). ACC, F1 25/2026 Season Pack y LMU no están implementados. EVO tampoco figura como adaptador.
- El dominio Python admite hasta 60 coches y conserva manufacturer/brand, vehicle_class, team_name, team_color, posiciones, vueltas, tiempos y coordenadas cuando la fuente los facilita.
- El puente AC original ya resuelve la diferencia entre Shared Memory local del jugador y API Python del juego para la parrilla.

### Auditoría de T-ReS MS en la rama actual

El PR #3 contiene 20 archivos nuevos (194 líneas añadidas en la comparación informada por GitHub): solución .NET 10, proyectos Domain/Telemetry/TrackData/Diagnostics/App, shell WPF, modelo inicial, contrato de adaptador, script Inno Setup y workflow Windows.

Estado comprobado:
- GitHub Actions run 6: restore, build Release, publish self-contained win-x64, Inno Setup y subida del artefacto finalizaron correctamente.
- Build Release: 0 errores y 0 advertencias (según la ejecución CI).
- PR #3 sigue abierto en borrador, sin fusionar.
- No hay adaptadores de simulador implementados en C#; la ventana es todavía un shell estático.
- No hay pruebas unitarias C# en esta primera base.
- No se ha comprobado instalación ni arranque en el PC del usuario porque el dispositivo remoto PC_IVAN está offline.

### Hallazgos y acciones requeridas antes de cerrar la auditoría

1. Inspección y build local en `C:\Users\Ivan\Documents\GitHub\T-ReS` cuando PC_IVAN vuelva a estar online.
2. Ejecutar los tests Python existentes para establecer baseline; revisar los tests C# cuando se añadan.
3. Verificar instalación, desinstalación, actualización y arranque del instalador en Windows 10/11 x64.
4. Definir estrategia de persistencia de configuración/logs y ubicación de datos de usuario (no escribir datos mutables en Program Files).
5. Añadir tests unitarios al modelo/normalización C# antes de introducir adaptadores.
6. Confirmar política de versiones, firma de instalador y retención/publicación de releases.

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
| Assetto Corsa EVO | Shared Memory `Local\\acevo_pmf_physics/graphics/static`: datos del jugador. La interfaz pública actual no ofrece nombres, vueltas, gaps ni telemetría completa de todos los rivales. | Windows named shared memory; física alta frecuencia, gráficos por frame y bloque estático por sesión. | Bloqueo funcional para requisito de parrilla completa: la interfaz pública no entrega la información necesaria. Investigar API oficial del Dedicated Server/logs y pedir/esperar soporte de Kunos. No prometer leaderboard ni mapa completo con datos inferidos. |

## 3. Decisiones de arquitectura derivadas de la matriz

1. Un adaptador independiente por juego y por formato de protocolo: `AC`, `ACC`, `F1-2025`, `F1-2026`, `LMU`, `ACEVO`.
2. Recepción de UDP/Shared Memory fuera del hilo UI; snapshots inmutables y canales acotados para no bloquear el render.
3. El objetivo visual de 30 Hz es una tasa de render, no una afirmación de que todas las fuentes entreguen 30 muestras/s. Interpolar solo entre muestras válidas, conservar timestamp/frescura original y marcar datos caducados.
4. Separar `Manufacturer`, `TeamName`, `VehicleClass` y `TeamColor`. No deducir fabricante desde equipo ni usar color supuesto.
5. Posición espacial y progreso de vuelta son conceptos diferentes. El modelo debe indicar el tipo de coordenada y el adaptador no debe presentar progreso proyectado como XYZ real.
6. Cada campo debe incluir disponibilidad/fuente y unidades; los campos no expuestos se mantienen como no disponibles.
7. EVO no cumple por ahora el requisito de parrilla completa. Solo se puede cerrar esa brecha con API oficial/servidor o plugin legítimo que exponga datos suficientes; no con offsets internos especulativos.

## 4. Orden de implementación recomendado

1. Completar auditoría local y baseline de tests en Windows.
2. Consolidar contrato de dominio C# (IDs estables, clase/categoría, unidades, origen temporal, frescura, disponibilidad por campo, tipo de coordenadas).
3. Spike de transporte y parser con fixtures reales anonimizadas: ACC UDP, F1 2025/2026 UDP y LMU UDP/Shared Memory.
4. Implementar primero LMU y ACC (mejor cobertura de parrilla y coordenadas); después F1 2025/2026 con mapas por progreso; después AC original puente Windows.
5. EVO en estado experimental/limitado hasta que la fuente de datos permita parrilla completa.
6. Añadir pruebas de parser, pérdida/reordenación/fragmentación de paquetes, stale data, cambios de sesión, driver swaps, multicategoría y consistencia de clasificación.
7. Portar UI y mapa tras estabilizar el contrato y validar el pipeline de snapshots.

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
