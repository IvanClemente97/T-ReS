# Validación local en Windows

**Fecha:** 20/12/2026  
**Entorno:** Windows 11 x64 (build 26300), .NET SDK 10.0.405 y Inno Setup 6.7.3. Las herramientas se instalaron en el perfil del usuario para poder validar sin cambiar el PATH global.

## Resultados

| Prueba | Resultado |
|---|---|
| `dotnet test T-ReS-MS.sln -c Release` | 72/72 pruebas superadas |
| `dotnet build T-ReS-MS.sln -c Release --no-restore` | Correcto; 0 errores y 0 advertencias |
| Publicación self-contained `win-x64` | Correcta |
| Arranque de `TReS-MS.exe` publicado | Permaneció activo durante la comprobación de humo |
| Adaptadores UDP al iniciar la aplicación | Listeners F1 `0.0.0.0:20777` y LMU `0.0.0.0:5000` comprobados |
| Compilación Inno Setup | Correcta con Inno Setup 6.7.3; sin advertencias tras migrar a `x64compatible` |
| Instalación silenciosa de prueba | Correcta; ejecutable y desinstalador presentes |
| Arranque de la copia instalada | Permaneció activo durante la comprobación de humo |
| Desinstalación silenciosa de prueba | Exit code 0; directorio temporal eliminado |
| T-ReS Python existente | 33/33 pruebas superadas |

## Artefactos locales de validación

- Ejecutable self-contained: 65.004.679 bytes.
- SHA-256 del ejecutable: `360C2D48B68408A20B784CFD2F6F5A5C60CDB99F8077512F9C2E006943827CAE`.
- Instalador: `T-ReS-MS-Setup-0.1.0-win-x64.exe`, 59.962.336 bytes.
- SHA-256 del instalador: `084DC39AA6E2AE43E3B5A6888894ABA8E099CCA010F8AC274C962C2C96E06867`.

La instalación de prueba se realizó en un directorio temporal y se desinstaló al terminar. No se dejó T-ReS MS instalado en el equipo.

## F1 25: preparación para prueba en vivo

F1 25 está instalado en Steam. Su configuración actual ya contiene:

- UDP habilitado.
- Destino `127.0.0.1`, puerto `20777`.
- Frecuencia `60 Hz`.
- Formato `2026`.
- `broadcast=false`, apropiado para el destino local configurado.

Durante esta validación no había una sesión de F1 25 abierta. Por tanto, se comprobó el listener local, pero **todavía no se ha verificado recepción de paquetes reales, generación de snapshots ni clasificación en una sesión del juego**. La prueba en vivo queda pendiente de iniciar una sesión de práctica/Gran Premio con la aplicación abierta.

## Límites y regresión heredada

- La suite de LedsFanatecLinux no se ejecutó nativamente en Windows porque depende de `fcntl`, API exclusiva de Unix. El job `legacy-regression` de GitHub Actions se ejecutó en Ubuntu y pasó en el run 159.
- ACC, LMU, AC1 y EVO no se probaron en sesiones reales en esta validación.
- Los resultados de parser/adaptadores en tests no sustituyen la comprobación con paquetes reales de cada simulador.

## Observación de mantenimiento

La compilación local detectó una advertencia de Inno Setup por el identificador de arquitectura antiguo `x64`. Se corrigió a `x64compatible` y se excluyeron los símbolos `.pdb` del instalador. La recompilación posterior terminó sin advertencias y la instalación/desinstalación temporal pasó.

## Pruebas sintéticas de continuidad y malfunction

Se añadieron pruebas de integración que alimentan cada simulador por su
transporte real (UDP F1/LMU/ACC, archivo JSON de AC1 y memoria compartida
de EVO) durante 15 s en el CI de Windows, midiendo snapshots distintos y
hueco máximo, seguidas de una fase de datos fallidos, silencio y
recuperación sin reiniciar. Detalle, métricas y límites en
[synthetic-telemetry-tests.md](synthetic-telemetry-tests.md). Estas pruebas
no sustituyen la revalidación en sesión real del issue #4.

## Actualización sobre una versión anterior

Instalar una versión nueva pisa la anterior en el sitio, sin desinstalar
antes y sin duplicar la entrada en Aplicaciones de Windows ni los accesos
directos: el instalador conserva siempre el mismo `AppId` y la misma carpeta
por defecto (`%LOCALAPPDATA%\Programs\T-ReS Multi-Sim`), reutiliza la carpeta,
el grupo del menú Inicio y las opciones elegidas en la instalación previa, y
antes de copiar los archivos nuevos vacía la carpeta del programa para que no
queden ejecutables ni bibliotecas obsoletas de la versión anterior mezclados
con la nueva. Si T-ReS MS está abierto durante la actualización, el
instalador lo cierra limpiamente mediante el Restart Manager de Windows en
vez de fallar por archivos en uso, y al terminar ofrece iniciar la versión
nueva.

Los datos del usuario no se tocan al actualizar: `settings.json` y los
circuitos de `tracks\` viven en `%LOCALAPPDATA%\T-ReS-MS`, fuera de la
carpeta del programa, así que la configuración y las calibraciones se
conservan entre versiones. Nada propio del usuario debe guardarse dentro de
la carpeta del programa, porque esa sí se vacía en cada actualización.

Pendiente de validar en un PC real: instalar dos versiones seguidas (la
segunda con la aplicación abierta) y comprobar que queda una sola entrada en
Aplicaciones, que la configuración y los circuitos siguen ahí y que la
versión nueva arranca. El CI solo compila el instalador con ISCC, lo que
valida la sintaxis del script, no el comportamiento de la actualización.

## Mapa a 60 Hz, reaprendizaje e imagen original

- El mapa se pinta sincronizado al refresco de pantalla (60 Hz típico) con
  capa estática cacheada y marcadores reutilizados; la tabla se refresca a
  10 Hz y los adaptadores a 1 Hz. Validar en sesión real que el movimiento
  es fluido y que la CPU no se dispara: el CI no ejercita la UI WPF.
- Un trazado aprendido de versión antigua se reaprende automáticamente en la
  siguiente vuelta completa, conservando el viejo hasta cerrar; también hay
  botón «Reaprender circuito». Reutilizar el trazado entre formatos UDP
  (2025/2026) es correcto: la identidad del circuito y las coordenadas del
  mundo no dependen del formato.
- Superposición de la imagen original del circuito calibrada a partir del
  trazado aprendido: ver [overlay-imagen-original.md](overlay-imagen-original.md).
