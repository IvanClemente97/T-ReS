# Modo ingeniero automático (con voz)

El modo ingeniero convierte la pestaña **TIMING** en el muro de boxes de tu
ingeniero. Se activa con el interruptor **INGENIERO** de la barra superior
(guardado en `settings.json`, desactivado por defecto) y **se adapta solo al
tipo de sesión, sin cambiar de pestaña ni tocar nada**: si pasas de
clasificación a carrera, el diseño cambia solo. Al desactivarlo vuelve la
vista TIMING normal (torre + mapa + tu coche). Funciona también con la
telemetría retenida (ESC / fin de sesión) para revisar datos.

## Diseño por sesión

- **Clasificación** (como la maqueta aprobada): torre con posición, número,
  piloto, mejor vuelta, gap a la pole y mejores S1/S2/S3 de cada piloto
  coloreados (morado = mejor de la sesión, verde = tu mejor, amarillo =
  resto), línea roja de corte en Q1/Q2 cuando el formato es el clásico de
  20 coches (Q1 corta en P15, Q2 en P10; con otro tamaño de parrilla no se
  inventa línea). Centro: tarjetas de tus sectores con posición en el
  sector y sector fuerte/débil, vuelta teórica frente a tu mejor y la pole,
  barras de delta por sector y la caja del ingeniero. Derecha: tu setup
  completo.
- **Carrera**: torre con gap líder e intervalo, centro con tu carrera
  (gaps delante/detrás con compuesto y edad rival, neumático, paradas,
  combustible en kg y vueltas estimadas, reparto de freno actual, ritmo de
  las últimas vueltas y ventana de parada marcada como estimación).
- **Práctica**: torre de mejores vueltas y sectores, tandas, ritmo,
  neumático/combustible y comparación de cambios de setup entre salidas.
- **Contrarreloj o sesión desconocida**: diseño neutro con torre y setup
  disponibles; cambia solo en cuanto la fuente declare el tipo.

El mapa con posiciones exactas sigue en la pestaña MAPA; el ingeniero no
toca el mapa a 60 Hz. El texto del ingeniero se refresca como máximo a 4 Hz.
El centro incluye el **mini-mapa** con el trazado aprendido coloreado por
sector (verde fuerte, ámbar débil), rivales como puntos y tú marcado TÚ en
tu progreso real de vuelta; sin trazado aprendido dice «aprendiendo
circuito» en vez de inventar una forma. Las barras de delta son divergentes
contra los sectores del coche de la pole: verde a la izquierda si ganas ese
sector, rojo a la derecha si lo pierdes. En la barra de pestañas se ve la
sesión, la bandera y la meteo que da F1 (clima y temperaturas de pista y
aire; la UDP de F1 **no da viento**, así que no se muestra inventado).

## La misma timetable en todas las pestañas

La torre es un único componente compartido (`TowerControl`): se ve **igual
en TIMING (normal e ingeniero), TELEMETRÍA y ESTRATEGIA**, con las mismas
filas y datos. Las columnas siguen a la sesión automáticamente (carrera:
Gap líder/Intervalo; clasificación y práctica: Mejor vuelta/Gap pole;
siempre S1/S2/S3 coloreados). En **ESTRATEGIA** se añaden a la derecha de
S3 las columnas Neumático, Edad, Paradas y Última, más un panel lateral
con el resumen de tu estrategia; en **TELEMETRÍA** la torre acompaña al
panel ampliado de tu coche. Con telemetría retenida la torre se queda en
revisión y el chip pasa a «RETENIDO». Donde un simulador no da sector o
gap se muestra «—», sin inventar.

## Setup del coche (F1)

En F1 se lee el paquete **Car Setups (PacketId 5)** en formatos
2023/2024/2025/2026 (1111/1133/1133/1233 bytes; el freno motor solo existe
desde 2024). Se muestra **solo tu setup**: alerones, diferencial, caída y
convergencia, suspensión, barras estabilizadoras, alturas, presión y
reparto de freno, freno motor, presiones por rueda en psi y combustible.
El setup de los rivales no se muestra como verdad (el juego lo oculta en
multijugador). El panel es **solo lectura**: la telemetría UDP no puede
cambiar el setup del juego.

Los mejores sectores de todos los pilotos salen del historial de sesión
(PacketId 11, vueltas completadas con sector válido). Sin historial, los
sectores salen «—», nunca estimados.

## Recomendaciones: el ingeniero recomienda, tú aplicas

Las recomendaciones son reglas deterministas sobre datos reales, cada una
con su motivo numérico, confianza, qué comparar y cuándo revertir. Se
muestra **una recomendación principal y 2-3 alternativas ordenadas** por
evidencia, en parámetros distintos: método de ingeniero real, **un cambio
cada vez**. El parámetro recomendado se marca en el panel de setup. Con
**Lo pruebo** registras la referencia actual (sectores, punta,
temperaturas) para que el ingeniero juzgue el ajuste cuando lo apliques en
boxes; con **Descartar** ocultas esa recomendación hasta que cambie la
situación; **REGISTRAR CAMBIO** marca la misma referencia a mano. El
historial de cambios de la sesión lleva veredicto cuando un sector, la
punta o una temperatura se mueven lo bastante para juzgar («mantén» /
«revierte»); si no, «sin veredicto aún». No hay botón «Aplicar ajuste»:
la telemetría UDP es solo lectura y el ajuste lo aplicas tú en boxes.

### Perfil del circuito y señales (sin hardcodear circuitos)

El ingeniero graba tu traza (velocidad, pedales, dirección, DRS, fuerzas G
de Motion, temperaturas de neumático/freno y desgaste de Car Damage,
PacketId 10) diezmada a unos 20 Hz con memoria acotada, también con el
ingeniero apagado, y de ahí infiere el **perfil del circuito**: rectas y
baja carga, stop&go (tracción y frenada), alta carga aerodinámica, fluido
rápido o equilibrado, con los números que lo justifican (punta, % a fondo,
% frenando, curvas lentas/medias/rápidas por vuelta desde los mínimos de
velocidad, G lateral medio). Sin una vuelta completa dice «perfil
aprendiendo» y las recomendaciones bajan de confianza. El mismo perfil
vale para cualquier circuito que conduzcas; no hay lista de circuitos.

Señales derivadas: punta con/sin DRS, tiempo a fondo y frenando,
acelerador parcial en curva lenta (tracción), frenadas fuertes, proxy de
bloqueo (freno a fondo a baja velocidad con la velocidad colapsando; es un
proxy, no mide velocidad de rueda), correcciones de dirección, impactos
verticales (proxy de pianos/baches), temperaturas por eje y desgaste por
eje. Donde la fuente no da el dato, la señal es nula y su regla no dispara.

### Catálogo de ajustes

Cada familia del setup tiene regla según señales + perfil + setup actual +
síntoma: alerón delantero y trasero (equilibrio/drag según perfil),
diferencial con gas (tracción) y sin gas (rotación al entrar), caída y
convergencia (temperaturas/estabilidad/drag), suspensión y barras
estabilizadoras (equilibrio, pianos, tracción), alturas (pianos/drag),
presión y reparto de freno y freno motor (bloqueos, temperaturas de
freno), presiones por eje (temperaturas/desgaste) y combustible en
clasificación. El sector débil se interpreta con el perfil: en rectas
manda quitar drag (alerón trasero), en stop&go la tracción (diferencial),
en alta carga el apoyo delantero. Antes la regla solo conocía «+1 alerón
delantero» porque no tenía ni perfil ni señales; eso está corregido.

Como la telemetría no siempre distingue subviraje de sobreviraje, hay
botones de síntoma (**Subvira / Sobrevira / Patina al salir / Bloqueo al
frenar**) que afinan la recomendación con tu palabra, como haría un
ingeniero de verdad. El síntoma se reinicia al cambiar de sesión.

Sin datos suficientes dice «sin recomendación: faltan vueltas de
referencia», sin consejos genéricos. Los proxies van etiquetados como
proxy y con confianza media/baja; ningún consejo se presenta como verdad
sin el número que lo sostiene.

En otros simuladores (LMU/ACC/AC1/EVO) el ingeniero muestra el diseño de la
sesión con los datos que dé la fuente: setup «—» si no lo envía y
recomendaciones solo si hay datos para sostenerlas.

## Voz del ingeniero

Interruptor **VOZ** separado en la barra superior, **desactivado por
defecto** para no sorprender (guardado en `settings.json` junto a
`engineerVoiceRate` -10..10 y `engineerVoiceVolume` 0..100). Usa el TTS
local de Windows (SAPI) **sin internet** y sin paquetes extra: busca una
voz en español instalada (es-ES primero); si no hay, usa la voz
predeterminada de Windows y lo avisa en el panel y en AJUSTES (instala una
voz es-ES en Configuración de Windows > Hora e idioma > Voz). Botón
**Probar voz** en el panel del ingeniero y en AJUSTES.

Habla solo eventos relevantes, con anti-spam: activación, cambio de
sesión/diseño, recomendación nueva (la misma no se repite en 60 s), mejor
vuelta al completar vuelta en clasificación/práctica y gaps críticos en
carrera (pausa de 45 s). Nunca habla con datos retenidos y cada frase nueva
sustituye a la pendiente, así la cola no se acumula.

## Capturas

Modo captura con datos de ejemplo marcados:
`TReS-MS.exe --screenshot gui.png --engineer quali|race|practice`
(también `--tab telemetria|estrategia` para revisar la torre compartida
en esas pestañas, combinable con `--engineer race|quali|practice`)
(sin `--engineer`, la captura normal). No arranca adaptadores, no abre
puertos, no persiste ajustes y la voz permanece apagada.

## Pestaña SETUP y biblioteca de setups por circuito

TIMING es solo tiempos, mapa e información de carrera/vuelta: las
recomendaciones de ajuste viven en la pestaña **SETUP** (setup actual con
deslizadores de solo lectura, recomendación principal y alternativas,
síntomas, último cambio con veredictos, actual → recomendado, sectores,
temperaturas/desgaste y voz). En TIMING el ingeniero solo avisa de que hay
una recomendación nueva en SETUP, sin el detalle.

La **biblioteca de setups** guarda automáticamente tu setup por juego +
circuito + layout + tipo de sesión en la misma base local del historial
(`history.db`, tabla `setups`), al completar una vuelta válida, con fecha,
mejor vuelta/sectores y condiciones. Al entrar a un circuito conocido el
ingeniero comenta una vez por sesión cuál es tu mejor setup guardado y en
qué difiere del actual (y lo dice por voz si está activada); tú lo aplicas
en boxes. Guardar un setup peor no pisa el recomendado: manda el favorito
fijado o la mejor vuelta comparable. Puedes fijar favorito, borrar el
guardado y pulsar «Lo pruebo» para que evalúe el resultado. Lo sintético
nunca se guarda. Si el simulador no da setup, se muestra «—» y no se
inventa nada.
