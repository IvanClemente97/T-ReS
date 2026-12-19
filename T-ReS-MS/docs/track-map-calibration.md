# Catálogo de circuitos y calibración del mapa

## Ubicación

La aplicación busca definiciones JSON de circuitos en:

`%LOCALAPPDATA%\T-ReS-MS\tracks\*.json`

Se admiten subcarpetas. No se incluyen trazados reales en el repositorio: las geometrías deben proceder de datos propios, autorizados o de una fuente cuya licencia permita su uso.

## Esquema

Cada archivo contiene:

- `simulatorId`: `lmu`, `acc`, `f1`, `assetto_corsa_2014` o `assetto_corsa_evo`.
- `trackId`: identificador que publica el adaptador. AC1 puede publicar `track:layout`; el catálogo también prueba el identificador base.
- `displayName` y `layout`.
- `centerline`: al menos dos puntos `{ "x": number, "y": number }` en coordenadas consistentes del mapa.
- `calibration` opcional: tres anclas no colineales que relacionan coordenadas del simulador con el mapa.

Consulta `track-definition.template.json` como plantilla. Sus coordenadas son placeholders y no representan ningún circuito real.

## Proyección

- Si el simulador proporciona `TrackProgress` normalizado entre 0 y 1, se interpola sobre el centroline.
- Para XYZ o XZ local se requiere una calibración válida de tres puntos.
- Por defecto los ejes del mundo son X y Z; se pueden cambiar con `horizontalAxisA` y `horizontalAxisB`.
- `mapCoordinate` usa el mismo sistema que los puntos del centerline.
- Una calibración colineal, no finita o incompatible se rechaza.

Cuando hay una definición coincidente, WPF dibuja la línea del circuito y proyecta los coches. Sin definición, usa el scatter relativo XYZ/2D o la banda lineal TrackProgress, siempre etiquetados como tales. No se genera una silueta de pista artificial.

## Límites

- El catálogo no descarga ni convierte mapas de terceros.
- El usuario debe proporcionar centroline y, para XYZ, anclas medidas.
- No se ha calibrado ningún circuito ni se ha probado la proyección en un simulador real.
