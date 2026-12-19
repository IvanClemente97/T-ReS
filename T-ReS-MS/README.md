# T-ReS Multi-Sim (T-ReS MS)
Nueva aplicación Windows nativa en C#/.NET 10, independiente del dashboard Python existente y de LedsFanatecLinux.

Requisitos: Windows 10/11 x64, .NET 10 SDK y Visual Studio 2026 o VS Code con C# Dev Kit. Para crear el instalador local, Inno Setup 6.

Compilar desde la raíz:
dotnet restore .\T-ReS-MS\T-ReS-MS.sln
dotnet build .\T-ReS-MS\T-ReS-MS.sln -c Release

Publicar autónomo:
dotnet publish .\T-ReS-MS\src\TReS.App\TReS.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o .\T-ReS-MS\publish\win-x64

Crear instalador con Inno Setup 6:
& "$env:ProgramFiles(x86)\Inno Setup 6\ISCC.exe" /DMyAppVersion=0.1.0 .\T-ReS-MS\installer\TReS-MS.iss

El instalador se genera en T-ReS-MS/artifacts/ y no requiere .NET instalado en el equipo destino. El workflow de GitHub Actions restaura, compila, publica self-contained win-x64, crea el instalador y lo publica como artefacto descargable.

Estado inicial: solución, proyectos base, modelo normalizado, contrato de adaptador, shell WPF e instalador. Aún no incluye adaptadores funcionales de simuladores. No se muestran datos ficticios; la compatibilidad en vivo se declarará tras validar cada juego.
