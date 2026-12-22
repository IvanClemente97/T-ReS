# LMU paso a paso (Windows): plugin LMU-Socket y alternativas

T-ReS MS (software 0.2.0) lee LMU por UDP 5000 desde el plugin comunitario
**LMU-Socket 0.2.2**. LMU no envía UDP por sí mismo. T-ReS no instala ni
modifica el juego: AJUSTES → «Comprobar LMU» solo lee y diagnostica.

## Instalación y configuración

1. **Cierra Le Mans Ultimate** del todo (T-ReS puede quedar abierto).
2. Descarga **LMU-Socket 0.2.2** desde su sitio oficial:
   `gitlab.com/pitpipe/lmu-socket` (enlace desde el hilo oficial de la
   comunidad, ver Fuentes). No uses mirrors de DLL.
3. Localiza tu carpeta del juego, normalmente
   `SteamLibrary\steamapps\common\Le Mans Ultimate\`
   (en Steam: clic derecho en LMU → Administrar → Explorar archivos locales).
4. Copia `LeMansUltimateTelemetryPlugin.dll` a
   `Le Mans Ultimate\Plugins\` (crea la carpeta si no existe).
5. Abre con el Bloc de notas
   `Le Mans Ultimate\UserData\player\CustomPluginVariables.JSON`.
   Si no existe, créalo. Deja la entrada del plugin así, dentro de las
   llaves principales y sin borrar entradas de otros plugins:

   ```json
   {
     "LeMansUltimateTelemetryPlugin.dll": {
       "Enabled": 1,
       "scoring": 1,
       "telemetry": 2,
       "debug": 0
     }
   }
   ```

   - `Enabled: 1` carga el plugin.
   - `scoring: 1` es **indispensable**: sesión, parrilla, posiciones y gaps.
   - `telemetry: 2` da telemetría detallada de todos los coches
     (`1` solo jugador, `0` ninguna; clasificación/mapa funcionan con 0).
   - `debug: 1` solo para diagnosticar: escribe cada paquete en
     `UserData\Log\LeMansUltimatePluginLog.txt`. Vuelve a `0` después.
6. En el juego: **Settings → Gameplay → Enable Plugins = ON**.
7. **Reinicia LMU** (los plugins solo cargan al arrancar). Orden con
   T-ReS: da igual abrir T-ReS antes o después; escucha UDP 5000 siempre.
   Lo que no vale es cambiar la configuración con LMU abierto sin reiniciar.
8. Entra a una sesión (práctica vale) y mira T-ReS: franja LMU en vivo y
   torre con pilotos. Si no, AJUSTES → «Comprobar LMU» dice qué falta.

## Firewall / puerto 5000

Todo es local (`127.0.0.1:5000`): no abras puertos en el router. Si
Windows pregunta por T-ReS en el firewall, permite red **privada**. Si
otro programa ya escucha UDP 5000, T-ReS lo dirá en el diagnóstico;
cierra ese programa (solo un consumidor unicast recibe los datagramas).

## Troubleshooting

| Síntoma en «Comprobar LMU» | Causa probable | Arreglo |
|---|---|---|
| Sin datagramas en UDP 5000 | DLL ausente, `Enabled: 0`, Enable Plugins OFF o LMU sin reiniciar | Pasos 4-7 |
| Llega telemetría, no scoring | `scoring: 0` | `scoring: 1` y reinicia LMU |
| Paquetes no reconocidos | Versión vieja del plugin | Actualiza a 0.2.2, `debug: 1` y revisa el log |
| Puerto 5000 no disponible | Otro programa en UDP 5000 | Ciérralo y reabre T-ReS |
| Scoring OK pero sin torre | Sesión aún sin coches / parrilla incompleta | Entra en pista; espera unos segundos |

Log de diagnóstico del plugin: `UserData\Log\LeMansUltimatePluginLog.txt`
(con `debug: 1`). Si sigue sin ir, pasa a Muse la salida de
«Comprobar LMU» y las primeras líneas de ese log.

## Alternativa sin DLL: memoria compartida oficial `LMU_Data` + REST

Desde LMU 1.2 el juego publica una interfaz oficial de memoria
compartida llamada **`LMU_Data`** (cabecera en
`Support/SharedMemoryInterface` del propio juego) y una API REST local
en `127.0.0.1:6397`. Con **Enable Plugins = ON** y reinicio, herramientas
actuales leen telemetría y scoring de `LMU_Data` **sin DLL de terceros**
y usan la REST como complemento (standings/estrategia). Es la vía
preferible a medio plazo: oficial, sin plugin comunitario y con más
datos (combustible, energía virtual, neumáticos).

Estado en T-ReS: **todavía no implementada**. El layout binario exacto
debe tomarse de la cabecera oficial instalada en el PC de Ivan y
validarse contra su sesión real antes de leer offsets; adivinarlos
produciría números falsos. Hasta entonces, LMU-Socket es la vía que
funciona con el adaptador actual. La REST sola no basta como fuente
principal (menor frecuencia y sin coordenadas completas para el mapa).
El antiguo plugin `rFactor2SharedMemoryMapPlugin64.dll` es otra DLL de
terceros: no aporta ventaja frente a LMU-Socket para T-ReS.

## Fuentes

- Hilo oficial LMU-Socket 0.2.2 (scoring en chunks, `telemetry: 2`,
  `debug: 1` y log): https://community.lemansultimate.com/index.php?threads/lmu-socket-0-2-%E2%80%93-lmu-telemetry-and-scoring-as-json-over-udp.8229/page-2
- Instalación DLL + `CustomPluginVariables.JSON`:
  https://www.overtake.gg/downloads/pit-pipe-linux-audio-race-engineer.80300/
- `LMU_Data` oficial + REST 6397, Enable Plugins y reinicio:
  https://lmu-engineer.com/manual
- Interfaz oficial desde LMU 1.2, cabecera en `Support/SharedMemoryInterface`:
  https://github.com/ralfboltshauser/apex-lmu
- Memoria compartida propia primero, plugin rF2 legacy y REST de respaldo:
  https://racesimtools.com/lmu-director/documentation/shared-memory
