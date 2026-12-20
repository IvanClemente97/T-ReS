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

Cuando hay una definición coincidente, WPF dibuja la línea del circuito (cerrada) y proyecta los coches. Los límites del mapa salen solo del centerline: un marcador mal calibrado fuera del circuito se recorta en el borde y no encoge el trazado.

## Trazado aprendido por circuito

No hay geometrías precargadas de ningún circuito. La aplicación identifica el circuito de la sesión en curso desde la telemetría (simulador + trackId/nombre + layout) y, si el catálogo no tiene definición para esa identidad exacta y el simulador da coordenadas XY, aprende el contorno de la trayectoria del coche de referencia (el jugador cuando está identificado):

- Mientras aprende, dibuja los coches en sus posiciones XY reales y el contorno parcial recorrido, con el porcentaje de vuelta cubierto. Hay que dar una vuelta completa (cruzar meta de nuevo con ≥97 % de la vuelta cubierta) para cerrar el trazado.
- Al cerrarse, se guarda en `tracks\learned-{simulador}-{circuito}[-layout].json` en el mismo formato del catálogo (centerline en coordenadas del mundo y calibración identidad), marcado con `"learned": true`. En la siguiente sesión en ese circuito se carga desde el principio.
- Un contorno aprendido solo se aplica a su identidad exacta: cambiar de circuito o de layout nunca reutiliza el trazado de otro, y si el simulador no identifica el circuito no se aprende ni se guarda nada.
- Una definición calibrada por el usuario para ese circuito manda: el aprendizaje solo corre cuando el catálogo no tiene coincidencia. Si un trazado aprendido sale mal (p. ej. aprendido entrando y saliendo de boxes), basta borrar su archivo `learned-*.json` y volver a dar la vuelta.
- Sin coordenadas XY ni definición, la banda lineal de progreso sigue como último recurso, etiquetada explícitamente como que no es el mapa del circuito.

## Límites

- El catálogo no descarga ni convierte mapas de terceros.
- El trazado aprendido es la trayectoria real recorrida, no el centro exacto de la pista ni sus bordes; su calidad depende de la vuelta de aprendizaje.
- Pendiente de validar en sesión real que el contorno se aprende y se recupera correctamente en el circuito que toque.
