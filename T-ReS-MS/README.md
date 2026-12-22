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

El instalador se genera en `T-ReS-MS/artifacts/`, se instala por usuario en `%LOCALAPPDATA%\Programs\T-ReS Multi-Sim` sin requerir permisos de administrador ni .NET instalado en el equipo destino. El workflow de GitHub Actions restaura, compila, publica self-contained win-x64, crea el instalador y lo publica como artefacto descargable. El instalador no está firmado, así que Windows SmartScreen puede avisar al ejecutarlo.

## Validación local en Windows
Consulta el [informe de pruebas locales](docs/windows-validation.md) para resultados de tests, compilación, publicación, instalador y el estado de la prueba de telemetría en vivo.

## Auditoría y compatibilidad
Consulta [la auditoría y matriz técnica](docs/audit-and-compatibility-matrix.md) y las guías de [LMU](docs/lmu-integration.md), [ACC](docs/acc-integration.md), [F1 25/2026](docs/f1-integration.md), [AC1](docs/ac1-integration.md) y [EVO](docs/evo-integration.md).

Estado: contrato de dominio, coordinador de adaptadores y dashboard WPF conectados. Adaptadores iniciales LMU, ACC, F1 25/2026, AC1 JSON bridge y EVO shared memory implementados. EVO ofrece mapa de posiciones/GUIDs; un log de servidor dedicado opcional enriquece nombres/modelos y standings provisionales de práctica/clasificación, pero no completa la clasificación de carrera ni las categorías. La ventana WPF ya muestra snapshots, clasificación, estados de adaptadores y un mapa a objetivo 30 Hz: con una definición de circuito cargada dibuja la geometría y proyecta los coches (por progreso de vuelta o por calibración XYZ de tres puntos); sin definición usa el scatter relativo XYZ/2D o la banda lineal TrackProgress. No se incluyen trazados reales ni se ha calibrado ningún circuito. No se muestran datos ficticios; la compatibilidad en vivo se declarará tras validar cada juego en una sesión real.


Configuración local: [guía de configuración](docs/application-configuration.md) y [settings.example.json](settings.example.json). La aplicación lee `%LOCALAPPDATA%\\T-ReS-MS\\settings.json`.


Mapas de circuito: [catálogo y calibración](docs/track-map-calibration.md) y [plantilla JSON](track-definition.template.json). No se incluyen trazados reales.

## Logo

El logo T-Rex elegido por Ivan vive en `src/TReS.App/Assets/` como `logo.png.b64` (cabecera de la app e icono de ventana) y `app.ico.b64` (ICO multi-tamaño 16-256 del ejecutable y del instalador Inno Setup). Como el conector de GitHub solo sube texto, los binarios se materializan desde el base64 antes de compilar/publicar; por eso hay que publicar la app antes de ejecutar ISCC para crear el instalador.
