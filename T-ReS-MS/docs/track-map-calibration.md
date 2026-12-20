# Catálogo de circuitos y calibración del mapa

## Ubicación

La aplicación busca definiciones JSON de circuitos en:

`%LOCALAPPDATA%\T-ReS-MS\tracks\*.json`

Se admiten subcarpetas. No se incluyen trazados reales en el repositorio: las geometrías deben proceder de datos propios, autorizados o de una fuente cuya licencia permita su uso.

Los archivos que no carguen (JSON inválido, campos que faltan, calibración inválida o definición duplicada de un mismo simulador/circuito/layout) no se descartan en silencio: la ventana principal muestra cuántas definiciones cargaron y el error de cada archivo rechazado en la línea de configuración. Si dos archivos definen lo mismo, se conserva el primero en orden alfabético de ruta.

## Esquema

Cada archivo contiene:

- `simulatorId`: `lmu`, `acc`, `f1`, `assetto_corsa_2014` o `assetto_corsa_evo`.
- `trackId`: identificador que publica el adaptador. AC1 puede publicar `track:layout`; el catálogo también prueba el identificador base.
- `displayName` y `layout`. Un mismo `trackId` puede tener varias definiciones con layouts distintos; se elige la del layout que publica el simulador. Una definición sin `layout` sirve para cualquier layout, pero nunca se devuelve una definición de otro layout cuando el layout de la sesión es conocido.
- `centerline`: al menos tres puntos distintos `{ "x": number, "y": number }` en coordenadas consistentes del mapa. Es un circuito cerrado: el último punto se conecta con el primero, así que no hace falta repetir el punto inicial al final (si se repite, se trata como el mismo circuito).
- `calibration` opcional: tres anclas no colineales que relacionan coordenadas del simulador con el mapa. Si la calibración declara un `layout`, debe coincidir con el de la definición.

Consulta `track-definition.template.json` como plantilla. Sus coordenadas son placeholders y no representan ningún circuito real.

## Proyección

- Si el simulador proporciona `TrackProgress` normalizado entre 0 y 1, se interpola sobre el centerline por longitud de arco (no por índice de punto), incluyendo el segmento de cierre hasta el primer punto. El progreso 0 y 1 son el mismo punto.
- Para XYZ o XZ local se requiere una calibración válida de tres puntos.
- Por defecto los ejes del mundo son X y Z; se pueden cambiar con `horizontalAxisA` y `horizontalAxisB`.
- `mapCoordinate` usa el mismo sistema que los puntos del centerline.
- Una calibración colineal, no finita o incompatible se rechaza.

Cuando hay una definición coincidente, WPF dibuja la línea del circuito (cerrada) y proyecta los coches. Los límites del mapa salen solo del centerline: un marcador mal calibrado fuera del circuito se recorta en el borde y no encoge el trazado. Sin definición, usa el scatter relativo XYZ/2D o la banda lineal TrackProgress, siempre etiquetados como tales. No se genera una silueta de pista artificial.

## Límites

- El catálogo no descarga ni convierte mapas de terceros.
- El usuario debe proporcionar centroline y, para XYZ, anclas medidas.
- No se ha calibrado ningún circuito ni se ha probado la proyección en un simulador real.
