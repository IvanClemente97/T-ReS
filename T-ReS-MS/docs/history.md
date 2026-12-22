# Historial de sesiones (HISTORIAL)

## Regla de versión

Cada software que se genere de T-ReS MS es la **versión 0.2.0** (orden de
Ivan, 2026-12-21): app, instalador y artefactos. No se sube de versión en
builds. La versión está fijada en `Directory.Build.props`, en el instalador
(`installer/TReS-MS.iss`, `MyAppVersion`) y en el workflow de CI
(`/DMyAppVersion=0.2.0`).

## Qué se graba

Al detectar una sesión nueva, T-ReS MS empieza a grabarla sola, sin tocar
nada, y la cierra al terminar, al empezar otra o al pulsar «Cerrar
carrera». Si la app o el juego se cierran de golpe, la sesión queda
marcada **incompleta** pero analizable.

Por sesión se guarda:

- Cabecera: simulador, circuito, layout, tipo de sesión, fecha, duración
  y formato UDP.
- Participantes y clasificación final oficial cuando el juego la envía
  (F1 PacketId 8); si no llega, la pestaña muestra la última conocida
  marcada como no oficial.
- Vueltas de todos los pilotos: tiempo, sectores, validez y compuesto.
- Eventos con su hora de sesión (salida, safety car, penalizaciones,
  abandonos, vuelta rápida…; F1 PacketId 3 completo).
- Tu setup y cada cambio detectado, con el veredicto del ingeniero
  cuando hay sectores para juzgarlo, más recomendaciones y síntomas.
- Tu traza diezmada a 20 Hz en bloques comprimidos (velocidad, pedales,
  dirección, marcha, DRS, fuerzas G, posición XY, progreso, compuesto,
  edad y combustible) y posiciones/gaps de rivales a 2 Hz, para el
  futuro replay.

Una carrera de 90 minutos ocupa aproximadamente 6-12 MB. La pestaña
HISTORIAL muestra las sesiones guardadas con resultado, mejor vuelta y
tamaño; clasificación final, tu ritmo por vuelta con paradas y
compuestos, eventos, tu carrera en cifras, setup y cambios, y
comparación con la sesión anterior del mismo circuito y con tu mejor
vuelta histórica, incluidos tus mejores sectores del circuito. Los botones «CSV» y «JSON» exportan la sesión seleccionada (vueltas en
CSV; sesión completa con trazas en JSON, esquema `tres-session-export`
v1). El botón «▶ Replay» reproduce la traza grabada dentro de la
pestaña (play/pausa, búsqueda y velocidad 0,5×-8×) sin tocar la
telemetría en vivo ni grabar nada.

## Dónde vive: Node.js + SQLite, solo local

La base de datos es `%LOCALAPPDATA%\T-ReS-MS\history.db` (SQLite, modo
WAL), junto a tu configuración y circuitos: sobrevive a actualizaciones
que pisan la versión anterior y a la desinstalación. Para borrar todo el
historial, borra ese archivo con la app cerrada; para borrar una sesión,
usa el botón «Borrar» de la pestaña.

El dueño único de la base de datos es un proceso local de **Node.js**
(`history/tres-history.mjs`, con `node:sqlite`, sin dependencias) que la
app arranca y cierra con ella. El runtime de Node va empaquetado en el
instalador (`history/node.exe`, versión fijada en el proyecto), así que
no hay que instalar Node. Solo escucha en `127.0.0.1` con puerto efímero
y un token aleatorio por arranque; nada sale de tu PC.

Si el sidecar no puede arrancar, la telemetría en vivo sigue funcionando
y la pestaña HISTORIAL avisa «historial no disponible» con el motivo.

## Retención

En AJUSTES → HISTORIAL DE SESIONES: guardar las últimas N sesiones o M
MB (por defecto 20 sesiones o 2048 MB). Las sesiones marcadas con ★
favorita nunca se borran automáticamente.

## Límites honestos

- F1 es el simulador completo en esta fase (eventos, clasificación final
  oficial y juegos de neumáticos). El resto de simuladores graba lo que
  su fuente da; donde no hay dato se muestra «—», sin inventar.
- El veredicto de un cambio de setup compara tu mejor sector antes y
  después; es una señal, no una prueba: tráfico y evolución de pista
  también mueven los sectores.
- El replay reproduce la traza diezmada grabada (jugador 20 Hz, rivales
  2 Hz): es la sesión tal como se grabó, no una reconstrucción del juego
  ni se inyecta en el pipeline en vivo.
