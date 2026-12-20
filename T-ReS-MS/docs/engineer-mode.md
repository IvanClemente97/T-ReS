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
con su motivo numérico y confianza. Ejemplos: sector débil con delta y
posición en el sector («prueba +1 de alerón delantero y compara; tú aplicas
el ajuste en boxes»), vuelta teórica mejor que tu mejor vuelta, fuera o en
riesgo del corte, gap a tiro de DRS, defensa, ventana de parada por edad de
neumático, combustible justo, degradación de ritmo, presiones fuera del
rango típico y efecto medido de tu último cambio de setup (se detecta
comparando el setup entre salidas y se contrasta con tus mejores sectores).
Sin datos suficientes dice «sin recomendación: faltan vueltas de
referencia», sin consejos genéricos. No conoce la geometría de las curvas:
el consejo de sector es condicional («prueba y compara»), no una verdad.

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
(sin `--engineer`, la captura normal). No arranca adaptadores, no abre
puertos, no persiste ajustes y la voz permanece apagada.
