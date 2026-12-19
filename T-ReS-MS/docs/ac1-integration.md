# Integración Assetto Corsa (2014) mediante puente JSON

## Estado

El proyecto Python ya contiene un plugin in-game en `T-ReS/integrations/assetto_corsa/TReS.py`. Ese plugin publica atómicamente `telemetry.json` en la misma carpeta del script. `TReS.Adapters.AC1` consume ese contrato sin abrir directamente Shared Memory.

- Lectura asíncrona con FileShare.ReadWrite/Delete para tolerar `os.replace`.
- Protocolo 1, simulador `assetto_corsa_2014`, timestamp Unix y límite de 60 coches.
- Frescura máxima predeterminada de 1 segundo.
- Identidad estable de coche por car_id; IsPlayer, driver name, display name, brand, class, team, team color, posiciones, vueltas, best lap y world X/Z.
- Si faltan coordenadas mundiales, utiliza track_position como TrackProgress.
- Valida snapshots y rechaza duplicados, datos caducados y payloads inválidos.

## Configuración

El adaptador recibe la ruta completa del archivo JSON al construirse. El puente Python escribe:

`<carpeta del plugin T-ReS>\telemetry.json`

La carpeta concreta depende de dónde se instale el plugin dentro de Assetto Corsa. No se ha instalado ni configurado en el PC.

## Campos y límites

- Manufacturer: `brand` del puente.
- CarModel: `display_name` (fallback `car_name`).
- TeamName / VehicleClass / TeamColor: metadatos publicados por el puente.
- OverallPosition: official_position (fallback realtime_position).
- CompletedLaps: lap_count.
- BestLap: best_lap_time_ms.
- Position: world_x/world_z como TrackLocal2D; fallback track_position.
- IsPlayer: is_player.
- LastLap, ClassPosition, RaceNumber y Gap no están en el contrato JSON actual y permanecen null.

## Pruebas

Tests con fixtures JSON sintéticos: parrilla de varios coches, metadatos, coordenadas, fallback de progreso, frescura y rechazo de IDs duplicados. No se ha probado con Assetto Corsa ejecutándose.
