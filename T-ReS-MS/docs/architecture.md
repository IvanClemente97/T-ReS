# Arquitectura de T-ReS MS

Verificado contra el código de `main` 0.2.0 (merge `a744940`) en la Fase 0
interna «0.2.1». La versión oficial del software generado sigue siendo
**0.2.0**. Esta fase se suma a la interfaz nueva aprobada (muro de boxes
azul, timetable unificada, modo ingeniero automático con voz, mapa exacto
a 60 Hz, telemetría retenida con «Cerrar carrera»); no la sustituye.

## Diagrama general

```mermaid
flowchart LR
    subgraph Sims[Simuladores]
        F1[F1 UDP 20777]
        LMU[LMU-Socket UDP 5000]
        ACC[ACC Broadcasting 9000]
        AC1[AC1 puente JSON]
        EVO[EVO memoria compartida]
        SYN[Modo sintético integrado]
    end
    subgraph Adapters[Adaptadores ITelemetryAdapter]
        A1[TReS.Adapters.F1]
        A2[TReS.Adapters.LMU]
        A3[TReS.Adapters.ACC]
        A4[TReS.Adapters.AC1]
        A5[TReS.Adapters.EVO]
        A6[SyntheticTelemetryAdapter]
    end
    F1 --> A1; LMU --> A2; ACC --> A3; AC1 --> A4; EVO --> A5; SYN --> A6
    A1 & A2 & A3 & A4 & A5 & A6 --> COORD[TelemetryCoordinator<br/>poll 16 ms, validación y frescura]
    COORD --> STORE[LatestSnapshotStore<br/>último válido por simulador]
    STORE --> RET[RetainedSessionTracker<br/>ESC/pausa/fin y Cerrar carrera]
    RET --> UI[WPF MainWindow<br/>mapa 60 Hz, torre 10 Hz]
    UI --> ENG[EngineerAdvisor + voz TTS local]
    UI --> TRACK[TReS.TrackData<br/>trazado aprendido y overlay]
    TRACK --> DISK[(%LOCALAPPDATA%\T-ReS-MS<br/>settings.json + tracks\)]
```

## Proyectos (`T-ReS-MS/src`)

| Proyecto | Responsabilidad |
|---|---|
| `TReS.Domain` | Modelos y contratos (`SessionSnapshot`, `CarTelemetry`, `CarSetup`, fases, gaps tipados) y `TelemetrySnapshotValidator`. Sin dependencias. |
| `TReS.Telemetry` | `ITelemetryAdapter`, `TelemetryCoordinator`, `LatestSnapshotStore`, `RetainedSessionTracker`, modo ingeniero (`EngineerAdvisor`, señales, eventos de voz) y modo sintético integrado (`SyntheticMode.cs`). |
| `TReS.Adapters.*` | Un adaptador por simulador: transporte + parser + mapper a dominio. F1 formatos UDP 2023-2026; LMU JSON de LMU-Socket; ACC Broadcasting v2; AC1 archivo JSON del puente; EVO memoria compartida + log opcional. |
| `TReS.TrackData` | Catálogo de circuitos, trazado aprendido denso, proyección por arco, overlay de imagen calibrada (Procrustes). |
| `TReS.Diagnostics` | Diagnóstico por adaptador/paquete para la franja inferior y la pestaña Sesión. |
| `TReS.App` | WPF: `MainWindow` (TIMING/MAPA/TELEMETRÍA/ESTRATEGIA/SESIÓN/AJUSTES), `TowerControl` único compartido, mapa a 60 Hz con `CompositionTarget.Rendering`, ingeniero automático por sesión, voz SAPI local, modo captura `--screenshot`. |

## Flujo de datos

1. Cada adaptador expone `ReadLatestAsync`; el coordinador hace poll cada
   16 ms fuera del hilo de UI.
2. `LatestSnapshotStore` valida integridad y frescura (máx. 2 s): un
   snapshot inválido u obsoleto nunca sustituye al último válido.
3. `RetainedSessionTracker` congela el último snapshot al pausar (ESC),
   terminar o cerrar el juego; «Cerrar carrera» lo borra y una sesión
   nueva (UID en F1; sim+circuito+layout+tipo en el resto) resetea sola.
4. La UI renderiza el mapa a 60 Hz solo si el snapshot cambió; torre y
   panel del coche a 10 Hz; ingeniero a ≤4 Hz; voz solo por eventos.
5. El trazado se aprende de la trayectoria XY real por circuito+layout y
   se persiste en `tracks\`; con XY real los coches se dibujan en su XY
   exacto, nunca proyectados. Sin XY, banda de progreso etiquetada.

## Modo sintético integrado (EPIC-5, Fase 0)

`SyntheticTelemetryAdapter` es un adaptador virtual registrado en el
coordinador pero inactivo hasta arrancarlo en **Ajustes → Pruebas
sintéticas**. Genera snapshots de dominio deterministas (semilla) con
`SimulatorId = "SYNTHETIC"` e `IsSynthetic = true`, banner
«MODO SINTÉTICO · DATOS FALSOS» en la barra superior y prioridad en
pantalla mientras corre. No aprende trazados ni debe grabarse en el
historial como sesión real. Escenarios: carrera, clasificación, práctica,
desconexión, datos corruptos y datos obsoletos. Detalle en
[synthetic-mode.md](synthetic-mode.md). Los alimentadores por puerto de
CI (`tests/.../Synthetic`) siguen probando los parsers reales; no se
duplican.

## Historial (PR #5, incluido en esta rama)

La grabación de sesiones con sidecar Node.js + SQLite y la pestaña
HISTORIAL (eventos completos, clasificación final oficial y juegos de
neumáticos de F1) vienen del PR #5 y forman parte de esta rama: interfaz
nueva + histórico + Fase 0 todo junto, versión oficial 0.2.0. El
grabador ignora snapshots con `IsSynthetic = true`: el modo sintético
nunca se graba como sesión real. Detalle en [history.md](history.md).

## Plugins (EPIC-8, futuro)

Hoy los adaptadores se registran en código (`MainWindow.CreateAdapters`).
El sistema de plugins formalizará ese registro con contrato versionado,
descubrimiento en carpeta y aislamiento de fallos; hasta entonces, un
simulador nuevo es un proyecto `TReS.Adapters.<Sim>` + registro + tests
sintéticos desde su especificación oficial.

## Verificación de esta guía (E6.6)

- [x] Proyectos y responsabilidades contrastados con `T-ReS-MS/src`.
- [x] Poll 16 ms / frescura 2 s contrastados con `TelemetryCoordinator` y `MainWindow`.
- [x] Mapa 60 Hz (no 30 del backlog original) contrastado con `CompositionTarget.Rendering`.
- [x] Retenida, ingeniero/voz y torre única contrastados con su código.
- [x] Historial del PR #5 incluido en esta rama; sintético excluido de la grabación.
- [x] Versión oficial 0.2.0; «0.2.1» solo interno.
