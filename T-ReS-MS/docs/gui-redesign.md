# Rediseño GUI estilo muro de boxes

Maqueta aprobada por Ivan el 2026-12-20 y aplicada tal cual en lo que los
datos reales permiten: barra superior fina con LIVE/ESPERANDO, simulador ·
circuito · sesión · participantes, vuelta y reloj de sesión y 60 Hz;
pestañas TIMING / MAPA / TELEMETRÍA / ESTRATEGIA / SESIÓN / AJUSTES, todas
funcionales (ninguna muerta); torre de tiempos a la izquierda con barra de
color de equipo y fila del jugador resaltada (TÚ); mapa central grande a
60 Hz con coches numerados, capas Imagen original/Trazado, leyenda y botón
Reaprender circuito; panel TU COCHE a la derecha; franja inferior fina de
adaptadores LMU/ACC/F1/AC1/EVO con semáforos y diagnóstico desplegable.

## Datos reales nuevos (F1)

Nada inventado: lo que la fuente no da se muestra «—».

- Car Telemetry (PacketId 6): velocidad, acelerador, freno, marcha, DRS y
  presiones de neumático (psi en el cable, bar en la UI, orden FL/FR/RL/RR).
- Car Status (PacketId 7): compuesto visual (Blando/Medio/Duro/Intermedio/
  Lluvia) y edad del neumático en vueltas.
- LapData: sector actual y tiempos S1/S2 de la vuelta en curso; S3 de la
  última vuelta completada (Session History, PacketId 11).
- Session: vueltas totales, tiempo restante y transcurrido de sesión.
- Participants: nombre de equipo por teamId (desconocido = «—»).
- Gráfico de ritmo: historial real de vueltas del jugador en la sesión.
- Formatos 2023-2026 con tamaños oficiales por paquete (ver
  `f1-integration.md`).

En otros simuladores se rellena lo que su fuente ya daba y el resto queda
«—».

## Desviaciones respecto a la maqueta

- El resumen superior dice «F1» y no «F1 25»: no se afirma la edición si el
  formato UDP es de otro año.
- Barras de telemetría y panel TU COCHE refrescan a 10 Hz; el mapa sigue a
  60 Hz sincronizado a pantalla.
- ACC sin juego abierto se muestra «esperando» (antes Error por el ICMP
  port unreachable de Windows) y conecta solo al abrir ACC.

## Captura GUI en CI (paso pendiente de pegar en el workflow)

La app incluye modo captura sin adaptadores ni puertos:

```text
TReS-MS.exe --screenshot gui.png [--tab timing|mapa|telemetria|estrategia|sesion|ajustes]
```

Genera un PNG con datos de ejemplo claramente marcados («DATOS DE
EJEMPLO · CAPTURA»). Sin `--screenshot` no existe ningún dato sintético.

La GitHub App de Muse no tiene permiso `workflows`, así que este paso debe
pegarlo Ivan en `.github/workflows/t-res-ms-windows-installer.yml`, en el
job `build-installer`, tras «Publish self-contained Windows x64»:

```yaml
      - name: Capture GUI screenshot
        shell: pwsh
        run: |
          & "T-ReS-MS/publish/win-x64/TReS-MS.exe" --screenshot gui-timing.png
          if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
      - name: Upload GUI screenshot
        uses: actions/upload-artifact@v4
        with:
          name: T-ReS-MS-GUI-Screenshot
          path: gui-timing.png
          if-no-files-found: error
          retention-days: 30
```

Ajusta el nombre del ejecutable si el publish lo genera distinto.

## Paleta azul noche (ajuste tras comparación con la maqueta)

La primera versión instalada se veía casi negra plana frente a la maqueta
aprobada. La paleta queda definida como recursos en `MainWindow.xaml`:
fondo azul noche `#050D18`, paneles en degradado azul `#12263F → #0B1A2E`
con borde `#24567D`, cabeceras de panel y columnas `#142C49`, tarjetas
internas `#0F243D`, filas alternas `#0E2238`, fila del jugador `#0E3A56`
con borde cian, mapa `#071426` con rejilla blueprint y trazado cian
luminoso `#2DD4FF`. En estado esperando solo el mapa muestra el detalle
de puertos escuchados; torre y panel del coche muestran un mensaje breve.

## Sesión retenida, cerrar carrera y reset automático

Al pulsar ESC, pausar, terminar la carrera o cerrar el juego, la
telemetría deja de llegar pero la aplicación **no borra nada**: congela el
último snapshot completo (torre, mapa con los coches en su última posición
exacta, panel TU COCHE, sectores, ritmo, neumáticos y estrategia) y lo
marca en la barra superior como «PAUSADO · DATOS RETENIDOS HACE Xs» (o
«SESIÓN FINALIZADA · REVISIÓN» si la fuente declara la sesión finalizada),
con el punto en ámbar. Todo sigue navegable por pestañas para revisar. Si
la telemetría de la misma sesión vuelve, se reanuda en vivo sin reset.

El botón **«Cerrar carrera»** de la barra superior borra la sesión
retenida o en vivo (con confirmación) y vuelve a estado esperando. Si esa
misma sesión sigue enviando datos, queda suprimida hasta que la telemetría
pare o empiece otra sesión, para que no reaparezca al instante.

Al empezar una **sesión nueva** la telemetría anterior se resetea sola
(historial de ritmo, sectores y etiquetas nunca se mezclan entre
sesiones). Regla de identidad por simulador:

- **F1**: `sessionUID` del paquete UDP. Reanudar tras ESC y los
  flashbacks/reinicios dentro de la misma sesión conservan el UID, así que
  no resetean; una carrera nueva trae UID nuevo y resetea.
- **LMU, ACC, AC1 y EVO**: su fuente no da un UID de sesión, así que la
  identidad es simulador + circuito + layout + tipo de sesión. Cambiar de
  clasificación a carrera o de circuito resetea; pausar y reanudar la
  misma sesión no. Límite conocido: repetir la misma sesión en el mismo
  circuito sin que la telemetría llegue a parar puede no detectarse como
  nueva; en ese caso el botón «Cerrar carrera» fuerza el borrado.

La lógica vive en `RetainedSessionTracker` (TReS.Telemetry) con tests en
`RetainedSessionTrackerTests`: silencio que retiene, reanudación sin
reset, sesión nueva que resetea, cerrar carrera que limpia y suprime, y
regla sin UID.

## Rediseño barra lateral (maqueta aprobada 2026-12-22)

Ivan aprobó la maqueta con barra lateral y ordenó aplicarla tal cual.
La navegación pasa a la izquierda (logo T-Rex, T-ReS MS, TIMING, MAPA,
TELEMETRÍA, ESTRATEGIA, HISTORIAL, SETUP, SPOTTER, SESIÓN y AJUSTES),
con cabecera LIVE/simulador/circuito/sesión/vuelta/reloj, torre
multiclass, el mismo mapa en vivo, TU COCHE en tarjetas y adaptadores
en tarjetas abajo. Paleta del logo: negro azulado, cian, rojo racing,
blanco y verde LIVE. En ventana estrecha (<1280 px) la barra se
colapsa a iconos para no recortar los paneles. Sin datos inventados de
la maqueta: sin piloto/licencia, sin alertas falsas y sin logos de
simuladores; lo que no da la telemetría se muestra como «—».
Comparación visual: `--screenshot gui.png [--tab timing|mapa|telemetria|estrategia|historial|setup|spotter|sesion|ajustes] [--size 1366x768]`
(datos de ejemplo marcados) y captura real de Ivan en su ventana.
