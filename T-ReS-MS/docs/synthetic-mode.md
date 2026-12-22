# Modo sintético integrado (EPIC-5)

Pruebas sin simulador real, dentro de la propia aplicación. Se suma a la
interfaz aprobada: controles en **Ajustes → Pruebas sintéticas** y banner
«MODO SINTÉTICO · DATOS FALSOS» en la barra superior. TIMING, MAPA,
TELEMETRÍA, ESTRATEGIA y SESIÓN no cambian de diseño; muestran la sesión
falsa para poder probar torre, mapa, ingeniero, voz y telemetría retenida.

## Cómo se usa

1. Ajustes → elige escenario y simulador de referencia → **Iniciar sintético**.
2. La sesión falsa manda en pantalla mientras corre (banner visible), para
   no confundirla con una sesión real detrás.
3. **Detener** vuelve al silencio; la telemetría retenida se puede revisar
   y «Cerrar carrera» la borra como una sesión normal.

## Escenarios

| Escenario | Qué ejercita |
|---|---|
| Carrera | Torre con gaps/intervalo, mapa XY, ingeniero de carrera, retenida. |
| Clasificación | Timetable de sectores, corte, vuelta teórica, ingeniero de clasificación. |
| Práctica | Tandas, setup y comparación de cambios. |
| Desconexión | Emite y a mitad deja de emitir: retenida y estado desconectado. |
| Datos corruptos | Alterna snapshots inválidos (NaN): el coordinador los rechaza y conserva el último válido. |
| Datos obsoletos | Timestamp viejo: la frescura lo descarta y nunca se sirve como actual. |

El generador es determinista por semilla (`SyntheticOptions`): misma
semilla y mismo instante producen el mismo snapshot. Parámetros:
simulador de referencia, escenario, duración, nº de coches y semilla.

## Garantías de aislamiento

- `SimulatorId = "SYNTHETIC"` e `IsSynthetic = true` en cada snapshot.
- No se aprende ni se guarda trazado desde XY sintético.
- No se graba en el historial como sesión real: el grabador ignora los
  snapshots con `IsSynthetic = true`.
- No abre puertos: no compite con el juego ni con los alimentadores de CI.

## Relación con los sintéticos de CI

Los alimentadores de `tests/TReS.Domain.Tests/Synthetic` mandan paquetes
falsos por el puerto/manera de cada simulador y prueban parsers y
malfunction contra la especificación. El modo integrado prueba la
aplicación entera (coordinador → retenida → UI) sin juego. Son capas
distintas y no se duplican.

## Añadir un escenario

1. Añade el valor a `SyntheticScenario` y su fase en `PhaseFor`.
2. Si es de fallo, implementa el comportamiento en
   `SyntheticTelemetryAdapter.ReadLatestAsync`.
3. Añade la opción en el ComboBox de Ajustes y un test en
   `SyntheticModeTests` que lo ejercite a través del coordinador.

> Rama Fase 0: incluye histórico (PR #5) + docs + modo sintético. Software 0.3.0.
