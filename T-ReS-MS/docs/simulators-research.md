# Simuladores: investigación, matriz y guías (interno 0.2.1, software 0.2.0)

Estado: implementado en código con tests sintéticos derivados de las
especificaciones/layouts documentados. **Nada de esto sustituye la validación
física de Ivan en sesión real**; el CI compila y los sintéticos decodifican,
pero la sesión real decide. iRacing queda en **standby documentado** porque
Ivan no puede probarlo por ahora; no bloquea al resto.

Reglas comunes: solo lectura, mismo PC para memoria compartida, mismos
permisos (administrador o no) entre juego y T-ReS MS, dato ausente = «—»
nunca inventado, página congelada (menú/pausa) no se sirve como en vivo,
mapa con coordenadas reales cuando existen y progreso etiquetado cuando no.

## Matriz comparativa

| Simulador | Vía principal en T-ReS | Plugin/config | Parrilla | Tu coche | Mapa | Limitaciones honestas |
|---|---|---|---|---|---|---|
| LMU | Memoria nativa `LMU_Data` | Enable Plugins ON | Sí: nombres, clase, posición, vueltas, sectores, gaps, boxes | Sí: pedales, marcha, combustible L, energía virtual %, TC/ABS en layout, presiones/temps/desgaste | XYZ real | Setup completo no en memoria (REST/garaje); LMU-Socket UDP 5000 queda fallback heredado |
| ACC | Broadcasting UDP 9000 + memoria `acpmf_*` | `broadcasting.json` | Sí por Broadcasting | Sí por memoria: pedales, combustible, presiones, gaps jugador | XYZ Broadcasting + memoria | Sin Broadcasting solo tu coche; Broadcasting no da pedales/combustible |
| F1 23–26 | UDP 20777 formatos 2023–2026 | UDP activado en juego | Sí | Sí + setup propio PacketId 5 | XYZ Motion real | UDP solo lectura; un destino unicast (broadcast si otra app escucha) |
| AC1 | Memoria `acpmf_*` + CSP Lua UDP 20778 | CSP opcional para rivales | Solo con CSP o puente JSON | Sí por memoria | XYZ real | Sin CSP/puente solo tu coche; UDP 9996 es subconjunto pobre, no vía principal |
| EVO | Memoria `acevo_pmf_*` | Shared Memory On si existe | Coordenadas/IDs; nombres rivales no | Sí por física | XYZ si viene poblado | Early Access: layout cambiante, puerta de versión; posiciones rivales no inventadas |
| rFactor 2 | Plugin Shared Memory Map | DLL en `Bin64\Plugins` | Sí | Sí | XYZ real | Sin plugin no hay memoria; setup completo no en buffers |
| AMS2 | Memoria `$pcars2$` | Use Shared Memory = Project CARS 2 | Sí: nombres, posición, vueltas, sectores, XYZ | Sí | XYZ real | UDP 5606 es alternativa broadcast; memoria es la vía mismo-PC |
| AC CSP | App Lua T-ReS-CSP → UDP 20778 | Content Manager + CSP | Sí vía Lua | Memoria AC1 manda | XYZ Lua | Mod no oficial; servidores pueden exigir versión |
| iRacing | **Standby** | — | — | — | Progreso, no XYZ | Sin probar por Ivan; no implementar como requisito |

## LMU — Le Mans Ultimate

Fuente: memoria nativa desde 1.2, cabecera oficial instalada en
`Support\SharedMemoryInterface`; bloque `LMU_Data`. REST local
`127.0.0.1:6397` solo enriquecimiento futuro, nunca internet.

Instalación:

1. Cierra LMU y T-ReS MS.
2. Abre LMU → Settings → Gameplay → **Enable Plugins ON**.
3. Reinicia LMU, abre T-ReS MS y entra en sesión.
4. La franja LMU debe decir fuente nativa `LMU_Data`. Si no, revisa AJUSTES →
   «Comprobar LMU» y el diagnóstico del adaptador.
5. Fallback heredado LMU-Socket: ver `docs/lmu-plugin-setup.md` (DLL en
   `Plugins\`, `CustomPluginVariables.JSON` con scoring 1, telemetry 2,
   puerto 5000). No mezclar diagnósticos: nativo manda si hay sesión válida.

Datos: scoring (circuito, sesión, fase, tiempos, temperaturas, lluvia) y
telemetría por coche emparejada por `mID`. Sectores acumulativos convertidos
a S1/S2/S3 por diferencia. Combustible en litros (no kg) y energía virtual
% separados. Validación Ivan: sesión real, torre/mapa/combustible/energía,
ESC/reanudar sin datos congelados como vivos.

## ACC — Assetto Corsa Competizione

Fuentes: Broadcasting API oficial Kunos (UDP) y memoria compartida
`Local\acpmf_physics|graphics|static` (pack 4, ruedas FL/FR/RL/RR,
cadenas UTF-16, marcha memoria 0=R/1=N/2=1ª).

Instalación Broadcasting:

1. Cierra ACC.
2. Edita `%USERPROFILE%\Documents\Assetto Corsa Competizione\Config\broadcasting.json`:
   `updListenerPort` (errata literal) 9000, `connectionPassword` la misma que
   en ajustes de T-ReS, `commandPassword` vacío = solo lectura.
3. Arranca ACC, entra en sesión y abre T-ReS MS.
4. Sin Broadcasting, T-ReS muestra solo tu coche por memoria y lo dice en
   diagnóstico; no inventa rivales.

Fusión: Broadcasting manda en nombres/posiciones/tiempos; memoria enriquece
solo al jugador. Validación Ivan: nombres/posiciones, combustible/pedales,
mapa, reconexión al abrir ACC con T-ReS ya abierto.

## F1 — F1 23/24/25/26

UDP saliente del juego, puerto 20777 por defecto, destino `127.0.0.1` en el
mismo PC, broadcast desactivado; 60 Hz para mapa fluido, 30 Hz compromiso.
Formatos por `m_packetFormat` 2023–2026 sin mezclar estructuras; Motion
2026 de 1325 B ya corregido y validado por Ivan en sesión real. Diagnóstico
por PacketId en el panel de adaptadores. Huecos conocidos documentados en
`docs/f1-integration.md` (Motion Ex, Car Telemetry 2 2026, Lobby) no bloquean
la lectura principal. Validación Ivan: ya validado F1; revalidar tras cada
bloque que toque el adaptador.

## AC1 — Assetto Corsa (2014)

Memoria `acpmf_*` sin plugin para tu coche; gráfico corto (solo tus
coordenadas). Rivales solo con CSP Lua o puente JSON heredado.

Instalación: entra en sesión con T-ReS abierto; sin nada más debe verse tu
coche. Para parrilla completa instala CSP (abajo) o configura
`ac1SnapshotPath` del puente JSON. UDP 9996 queda investigado como respaldo
pobre (sin combustible/presiones/rivales continuos), no vía principal.

## EVO — Assetto Corsa EVO

Páginas `Local\acevo_pmf_physics|graphics|static`, solo con sesión cargada.
Actualiza a ≥0.6, activa Settings → General → Shared Memory si existe en tu
versión, entra en sesión. T-ReS lee física del jugador, aplica puerta de
versión `sm_version` y descarta página congelada. Coordenadas rivales solo se
dibujan si vienen pobladas; nombres/clases/posiciones rivales no se inventan.
Validación Ivan: comprobar si coordenadas rivales vienen pobladas en su
build y qué campos llegan a cero.

## rFactor 2

Sin UDP nativo ni memoria de serie: plugin comunitario
`rFactor2SharedMemoryMapPlugin64.dll` publica buffers
`$rFactor2SMMP_Scoring$`/`$rFactor2SMMP_Telemetry$` (versión inicio/fin para
descartar lecturas rasgadas).

Instalación:

1. Cierra rF2.
2. Copia la DLL 64-bit a `rFactor 2\Bin64\Plugins` (no a la raíz `Plugins`).
3. Arranca y sal una vez para generar `UserData\player\CustomPluginVariables.JSON`.
4. Habilita el plugin en Settings → Plugins/Gameplay y reinicia. La clave
   histórica puede ser `" Enabled"` con espacio inicial: no la «corrijas»
   sin comprobar el archivo.
5. Entra en pista con T-ReS abierto, mismos permisos.
6. Si no aparece: carpeta equivocada, DLL no 64-bit, runtimes VC, log en
   `UserData\Log`.

REST/WebUI 5397 queda como enriquecimiento opcional futuro. Validación Ivan:
sesión IA/online, torre/mapa sin saltos, combustible/sectores.

## Automobilista 2

Memoria `$pcars2$` formato Project CARS 2 (versión soportada 14; otra
versión se rechaza con diagnóstico, no se interpreta a ciegas). Cabecera de
ejemplo en `Support\SharedMemory\AMS2_SharedMemoryExampleApp\SharedMemory.h`.

Instalación:

1. AMS2 → Options → System → **Use Shared Memory = Project CARS 2**.
2. Save y reinicia AMS2.
3. Entra en sesión con T-ReS abierto.
4. Alternativa UDP: UDP Protocol Version Project CARS 2, UDP Frequency 1,
   puerto broadcast 5606; es respaldo/otro PC, con pérdida y privacidad LAN.
   La vía implementada y recomendada en el mismo PC es memoria.

Datos: participantes con nombre/XYZ/posición/vueltas/sectores y física del
coche visto/jugador. Validación Ivan: nombres/posiciones/sectores,
temperaturas/presiones, menú/pausa sin congelados como vivos.

## Assetto Corsa CSP

CSP no es un juego: parche comunitario con apps Lua que leen todos los
coches. La app incluida en `tools/csp-lua/TReS-CSP` solo lee y emite JSON
`tres-csp` v1 por UDP localhost 20778 a ~15 Hz; nunca toca el coche.

Instalación:

1. AC1 1.16.3/1.16.4 64-bit y Content Manager apuntando a la carpeta con
   `acs.exe`.
2. Content Manager → Settings → Custom Shaders Patch → Install (Recommended).
3. Copia `tools/csp-lua/TReS-CSP` a `assettocorsa\apps\lua\TReS-CSP`
   (o arrastra el zip a Content Manager si lo empaquetas).
4. Lanza AC desde Content Manager, entra en sesión con T-ReS abierto.
5. Si el puerto cambia, ajusta `cspPort` en `settings.json` y el 20778 de
   `TReS-CSP.lua` a la vez.
6. Depuración: Lua Debug / `ac.log()`; si `socket` no está disponible en tu
   build de CSP, la app no emite y AC1 queda en memoria (solo tu coche) con
   diagnóstico visible.

Validación Ivan: parrilla completa en mapa/torre, nombres, posiciones y que
sin CSP el diagnóstico dice «solo memoria nativa».

## iRacing — standby

Sin UDP nativo; memoria compartida ~60 Hz + YAML de sesión, telemetría
completa solo del jugador y rivales por arrays `CarIdx*` sin XYZ en vivo
(solo progreso `CarIdxLapDistPct`, mapa proyectado etiquetado). Ivan no
puede probarlo por ahora: queda documentado, sin adaptador y sin bloquear
la fase 3. Cuando lo retome, adaptador dinámico por nombre de variable,
nunca offsets fijos.

## Diagnóstico por adaptador

Cada adaptador expone fuente y motivo de espera en la franja/detalle:
LMU nativo vs heredado, ACC Broadcasting vs solo memoria, AC1 CSP/JSON/solo
memoria, EVO congelado/versión, rF2 plugin ausente, AMS2 ajuste/versión.
«Esperando» con pasos es el estado normal sin juego; «error» solo para
configuración rota (puerto ocupado, layout desconocido, rechazo explícito).

## Fuentes principales

- LMU 1.2/1.3 y guía oficial; cabecera `Support\SharedMemoryInterface`;
  LMU-Socket comunitario (heredado).
- Kunos: foro oficial memoria ACC, Broadcasting SDK, UDP AC1.
- EA/Codemasters: especificación UDP F1 por formato.
- 505/Kunos EVO 0.5/0.6 y documentación de estructuras compartidas.
- Studio 397 Internals Plugin; plugin rF2 Shared Memory Map.
- Reiza: cabecera AMS2 `Support\SharedMemory`; definiciones UDP PC2.
- CSP Lua docs (`ac.getCar`, `ac.getSim`, apps Lua).
