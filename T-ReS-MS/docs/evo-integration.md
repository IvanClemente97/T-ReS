# Integración experimental Assetto Corsa EVO

## Estado y alcance real

`TReS.Adapters.EVO` abre en solo lectura dos named memory maps de Windows:

- `Local\acevo_pmf_graphics`
- `Local\acevo_pmf_static`

El mapper consume el bloque Graphics para leer:

- `active_cars`: cantidad de slots activos, máximo 60.
- `car_coordinates[60][3]`: coordenadas XYZ de cada slot.
- `car_ids[60][2]`: GUID de coche por slot, cuando la versión del juego publica esta extensión.
- `player_car_id`: permite reconocer el slot del jugador si existe GUID coincidente.
- Del jugador: driver name/surname, car model, current position, total laps, last/best lap y gap ahead.
- Del bloque Static: track, configuración, event/session ID.

Si `car_ids` no está disponible o viene vacío, se utiliza un identificador de slot `evo-slot:n`, sin afirmar que sea un GUID de piloto.

## Qué puede mostrar

- Mapa de todos los coches activos con XYZ.
- Identidad GUID o slot para distinguir participantes.
- Datos del jugador: nombre, coche, posición, vueltas, última/mejor vuelta y gap al coche de delante.

## Qué NO expone la interfaz decodificada para cada rival

- Nombre de piloto y modelo de coche.
- Marca, equipo, color y categoría.
- Posición oficial de clasificación.
- Vueltas completadas, mejor/última vuelta y gaps individuales.

Estos campos permanecen null o se muestran como entradas EVO genéricas. No se derivan de la proximidad ni de ordenar coordenadas arbitrariamente.

## Riesgos y validación pendiente

- Los offsets se basan en el layout público/comunitario de Shared Memory y deben contrastarse con el build instalado.
- `car_ids[60][2]` es una extensión documentada por la referencia comunitaria; puede faltar en versiones anteriores.
- No se ha abierto ningún memory map en un PC real ni se ha probado con EVO.
- El rendimiento de lectura y la estabilidad de IDs al entrar/salir de boxes o reconectar requieren prueba real.
- El mapa puede usar XYZ directamente; la clasificación completa requiere otra fuente legítima que aporte los datos por coche.

## Referencias

- Kunos/Steam shared memory guide: https://steamcommunity.com/sharedfiles/filedetails/?id=3707421508
- Referencia de layout y offsets, incluyendo car_coordinates/car_ids: https://github.com/albertowd/live-telemetry-evo/blob/develop/docs/SHARED_MEMORY.md
- Herramienta comunitaria que demuestra el alcance limitado de datos de rivales: https://rookie-overlay.com/en/assetto-corsa-evo-overlay
