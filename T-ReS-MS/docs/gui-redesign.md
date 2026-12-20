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
