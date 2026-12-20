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
