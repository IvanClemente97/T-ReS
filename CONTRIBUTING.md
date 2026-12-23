# Contribuir a T-ReS

Gracias por querer contribuir. Este documento resume cómo trabajamos; la
arquitectura está en [T-ReS-MS/docs/architecture.md](T-ReS-MS/docs/architecture.md)
y el backlog épico en [backlog.yml](backlog.yml).

## Versiones (importante)

- **Versión oficial del software generado: siempre 0.2.0** en instalador,
  aplicación y artefactos, hasta que el propietario diga lo contrario.
- «0.2.1» es solo el nombre interno del trabajo en curso (pruebas y mejoras
  nuevas sobre la 0.2.0). No subas la versión en builds ni en el instalador.

## Flujo de ramas y PR

1. Rama desde `main`: `feature/<tema>` o `fix/<tema>`. No trabajes directo en `main`.
2. PR en borrador hasta que el CI esté verde y, si toca interfaz o un
   simulador, hasta validarlo en un PC Windows real con sesión real.
3. El CI verde prueba que compila y que los tests pasan; **no** prueba que
   la pantalla se vea bien ni que el juego real envíe lo esperado. Di en el
   PR qué queda sin validar y cómo validarlo.
4. Cambios visuales grandes: primero imagen de propuesta aprobada por el
   propietario; la imagen aprobada es la especificación (colores, funciones
   y layout). La Fase 0 y siguientes **se suman** a la interfaz muro de
   boxes aprobada, no la sustituyen.
5. No toques `.github/workflows/` sin permiso específico: la automatización
   puede no tener permiso `workflows`; prepara el cambio aparte.

## Reglas de datos

- Datos reales o «—»: nunca inventes posiciones, gaps, tiempos ni setups.
  Lo estimado se etiqueta como estimación; lo sintético, como sintético.
- El circuito se lee de la telemetría; nada de circuitos hardcodeados.
- La telemetría UDP es solo lectura: la app recomienda, el piloto aplica
  los ajustes en boxes.
- Un alimentador de pruebas sintéticas se deriva de la especificación
  oficial o de una muestra real, nunca del parser bajo prueba.

## Estilo y pruebas

- C# / .NET 10, nullable activado, nombres en inglés en código y textos de
  UI en español.
- Tests xUnit en `T-ReS-MS/tests/TReS.Domain.Tests`, incluidos los
  sintéticos por puerto de los cinco simuladores y malfunction
  (ver `T-ReS-MS/docs/synthetic-telemetry-tests.md`) y el modo sintético
  integrado (ver `T-ReS-MS/docs/synthetic-mode.md`).
- Antes de pedir revisión:

```powershell
dotnet test .\T-ReS-MS\tests\TReS.Domain.Tests\TReS.Domain.Tests.csproj -c Release
dotnet build .\T-ReS-MS\T-ReS-MS.sln -c Release
```

- Instalador: Inno Setup, por usuario, sin firma de momento (SmartScreen
  avisa; es esperado). Instalar una versión nueva pisa la antigua y
  conserva `%LOCALAPPDATA%\T-ReS-MS` (configuración y circuitos).

## Validación en PC real

La prueba que decide es la del propietario en su PC con el simulador real:
captura de pantalla comparada con la maqueta aprobada y diagnóstico de la
app. Si tu cambio no se puede ver desde CI, dilo en el PR y pide esa captura.
