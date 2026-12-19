# Integración de Assetto Corsa Competizione (ACC)

## Estado

Implementación inicial en `T-ReS-MS/src/TReS.Adapters.ACC`.

- `AccBroadcastingPacketParser`: parser binario del protocolo Broadcasting API v2.
- `AccBroadcastingPacketWriter`: registro de cliente y solicitudes de Entry List/Track Data.
- `AccSnapshotMapper`: normalización de Entry List + RealtimeCarUpdate a snapshots comunes.
- `AccUdpTelemetryAdapter`: cliente UDP, registro, recepción de paquetes, reconciliación de coches/pilotos y publicación solo cuando la parrilla completa tiene metadatos y muestras recientes.
- Tests: registro, Entry List Car, RealtimeCarUpdate, parser de paquetes, mapeo de identidad/clase/posición y frescura.

## Configuración requerida en ACC

La API de broadcasting debe estar habilitada en el fichero:

`Documents/Assetto Corsa Competizione/Config/broadcasting.json`

Configuración típica (ajustar la contraseña y puerto a la instalación):

```json
{
  "updListenerPort": 9000,
  "connectionPassword": "",
  "commandPassword": ""
}
```

El adaptador usa por defecto:

- Host: `127.0.0.1`
- Puerto: `9000`
- Nombre de cliente: `T-ReS Multi-Sim`
- Intervalo de actualización solicitado: 100 ms
- Contraseñas: vacías por defecto; deben coincidir con la configuración del juego.

No se ha cambiado el fichero de configuración del PC. Estos valores son documentación para la futura puesta en marcha.

## Flujo de protocolo

1. El cliente envía `REGISTER_COMMAND_APPLICATION` (protocolo v2) con nombre, contraseña, intervalo y command password.
2. ACC devuelve `REGISTRATION_RESULT` con `ConnectionId`.
3. El cliente solicita `ENTRY_LIST` y `TRACK_DATA`.
4. ACC entrega detalles de coche/pilotos mediante `ENTRY_LIST_CAR`, metadatos de sesión mediante `REALTIME_UPDATE` y datos por coche mediante `REALTIME_CAR_UPDATE`.
5. El adaptador reconcilia `CarIndex` y `DriverIndex`; DriverIndex puede cambiar en relevos.
6. Solo publica cuando todos los coches de la Entry List tienen metadatos detallados y una muestra reciente dentro de la ventana de frescura configurada (2 s por defecto).

## Campos normalizados

| Campo común | Fuente ACC | Regla |
|---|---|---|
| ParticipantId | `CarIndex` | `acc-car:{CarIndex}`, identidad estable del coche |
| DriverId | `DriverIndex` | Cambia cuando hay driver swap |
| DisplayName | Driver nickname o nombre/apellidos; fallback a DisplayName de Entry List | Nombre visible |
| CarModel | `TeamCarName` | Nombre de modelo recibido en Entry List |
| Manufacturer | No hay un campo de fabricante normalizado en los mensajes usados | Se deja null; no se infiere del modelo |
| TeamName | `TeamName` | Equipo de Entry List |
| VehicleClass | `CupCategory` | Overall/Pro, ProAm, Am, Silver o National |
| OverallPosition | `Position` | Posición oficial |
| ClassPosition | `CupPosition` | Posición de categoría |
| CompletedLaps | `Laps` | Vueltas completadas |
| BestLap / LastLap | `BestSessionLap` / `LastLap` | Milisegundos convertidos a TimeSpan si válidos |
| Position | `WorldPosX` / `WorldPosY` | Posición 2D tipada como TrackLocal2D; spline se usa como TrackProgress si faltan coordenadas |
| Gap | No hay gap directo a líder en RealtimeCarUpdate | Se deja null; Delta es delta a mejor vuelta, no gap a líder |

## Limitaciones pendientes

- No se ha probado contra una sesión real de ACC. El CI usa paquetes sintéticos para parser/mapper.
- No se infiere Manufacturer, TeamColor ni gap a líder.
- CupCategory representa las categorías que expone ACC; no se debe confundir con una clasificación GT/Hypercar de otros simuladores.
- La UI WPF aún no consume snapshots; el adaptador no está registrado en una composición de aplicación visible.
- El mapa debe usar calibración por circuito y los ejes X/Y de ACC; no asumir que sus coordenadas son intercambiables con otros simuladores.
- La reconexión automática, timeout de registro y cambios de Entry List en carrera requieren validación con ACC real.

## Fuentes de protocolo

- Implementación de referencia del protocolo v2 (solo referencia técnica; no se copia código): https://github.com/angel-git/acc-broadcasting/blob/master/BroadcastingNetworkProtocol.cs
- Configuración de broadcasting y datos de parrilla de ACC: https://github.com/TinyPedal/TinyPedal
- ACC Race Control (uso de Broadcasting API): https://github.com/LennysLounge/ACC-Race-Control
