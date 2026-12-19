# T-ReS Multi-Sim (T-ReS MS)

Nueva aplicación Windows nativa en C#/.NET 10, independiente del dashboard Python existente y de LedsFanatecLinux.

Requisitos: Windows 10/11 x64, .NET 10 SDK y Visual Studio 2026 o VS Code con C# Dev Kit. Para crear el instalador local, Inno Setup 6.

Compilar desde la raíz:
```powershell
dotnet restore .\T-ReS-MS\T-ReS-MS.sln
dotnet build .\T-ReS-MS\T-ReS-MS.sln -c Release
```

Publicar autónomo:
```powershell
dotnet publish .\T-ReS-MS\src\TReS.App\TReS.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o .\T-ReS-MS\publish\win-x64
```

Crear instalador con Inno Setup 6:
```powershell
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" /DMyAppVersion=0.1.0 .\T-ReS-MS\installer\TReS-MS.iss
```

El instalador se genera en `T-ReS-MS/artifacts/` y no requiere .NET instalado en el equipo destino. El workflow de GitHub Actions restaura, compila, publica self-contained win-x64, crea el instalador y lo publica como artefacto descargable.

## Auditoría y compatibilidad
Consulta [la auditoría del repositorio y la matriz técnica por simulador](docs/audit-and-compatibility-matrix.md) y la [guía de integración LMU](docs/lmu-integration.md). La guía documenta el plugin externo requerido, el protocolo UDP, la normalización de campos y las limitaciones conocidas.

Estado: contrato de dominio validado con tests, caché de snapshots, proyección de mapa y primer adaptador de scoring LMU por UDP implementados. ACC, F1, AC1 y EVO siguen pendientes. La shell WPF aún no muestra telemetría. No se muestran datos ficticios; la compatibilidad en vivo se declarará tras validar cada juego en una sesión real.
