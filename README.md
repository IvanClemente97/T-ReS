# T-ReS — Telemetría para simuladores de carreras

**Versión del repositorio: 0.2.0**

T-ReS es un monorepo con tres aplicaciones independientes para telemetría de simulación y hardware Fanatec. La aplicación principal de esta versión es **T-ReS Multi-Sim (T-ReS MS)**, una aplicación nativa para Windows que unifica datos de distintos simuladores en un dashboard común.

> **Importante:** que un adaptador esté implementado y supere pruebas automatizadas no significa que se haya validado en una sesión real del juego. Las fuentes sin validar se identifican expresamente y los campos que el simulador no proporciona permanecen vacíos; la aplicación no inventa posiciones, tiempos, marcas ni categorías.

## Aplicaciones del repositorio

| Proyecto | Tecnología | Plataforma | Función |
|---|---|---|---|
| **T-ReS Multi-Sim** (`T-ReS-MS/`) | C#, .NET 10, WPF | Windows 10/11 x64 | Dashboard multi-simulador, clasificación, mapa, diagnóstico y telemetría compartida |
| **T-ReS** (`T-ReS/`) | Python 3.10+, PySide6 | Windows, Linux y macOS (según fuente) | Dashboard clásico de Assetto Corsa original |
| **LedsFanatecLinux** (`LedsFanatecLinux/`) | Python 3.11+, PySide6, systemd | Linux | Servicio y GUI para controlar LED y pantalla de volantes Fanatec compatibles |

Los tres proyectos mantienen dependencias y ciclos de ejecución separados. LedsFanatecLinux no forma parte del instalador Windows de T-ReS MS.

## T-ReS Multi-Sim (Windows)

### Funcionalidades

- Dashboard WPF con clasificación, datos disponibles de sesión, estado de adaptadores y diagnóstico de recepción.
- Coordinador común que recibe snapshots fuera del hilo de interfaz, valida su integridad y frescura y conserva la última muestra válida.
- Mapa con posiciones espaciales cuando la fuente las proporciona, proyección por progreso cuando solo existe ese dato y soporte para definiciones/calibraciones de circuito.
- Aprendizaje y persistencia del trazado recorrido por circuito y layout cuando el simulador proporciona coordenadas y una identidad de circuito válida.
- Separación entre identidad del coche y del piloto, posiciones, gaps y tipos de coordenadas. Los datos no disponibles no se estiman.
- Configuración local en `%LOCALAPPDATA%\T-ReS-MS\settings.json`; circuitos y calibraciones en `%LOCALAPPDATA%\T-ReS-MS\tracks\`.

### Adaptadores

| Simulador | Interfaz | Cobertura y estado |
|---|---|---|
| Le Mans Ultimate (LMU) | UDP JSON mediante LMU-Socket 0.2.2 | Scoring y parrilla por fragmentos, identidad, clase, tiempos, gaps y coordenadas cuando vienen en los paquetes. Requiere instalar el plugin externo; no se redistribuye. Sin validación en sesión real. |
| Assetto Corsa Competizione (ACC) | UDP Broadcasting API v2 | Registro, Entry List, Track Data y actualizaciones por coche; clasificación y campos disponibles según el protocolo. Sin validación en sesión real. |
| F1 25 / 2026 Season Pack | UDP, formatos 2023/2024 legacy, 2025 y 2026 | Participantes, vueltas, tiempos, clasificación, gaps y telemetría. Motion permite posiciones mundiales de la parrilla cuando el paquete está disponible; si no, se conserva el progreso de vuelta. Configuración de juego requerida. |
| Assetto Corsa original (AC1) | Puente JSON del proyecto Python | Lee el snapshot atómico publicado por el plugin T-ReS dentro del juego. Requiere instalar y activar el puente. Sin validación en sesión real de esta aplicación C#. |
| Assetto Corsa EVO | Windows Shared Memory | Adaptador experimental: coordenadas y GUID/slot de coches activos; el log opcional de servidor dedicado puede enriquecer algunos nombres, modelos y tiempos. Clasificación de rivales, categorías y datos de carrera siguen incompletos. Sin validación en sesión real. |

Documentación específica: [LMU](T-ReS-MS/docs/lmu-integration.md), [ACC](T-ReS-MS/docs/acc-integration.md), [F1 25/2026](T-ReS-MS/docs/f1-integration.md), [AC1](T-ReS-MS/docs/ac1-integration.md), [EVO](T-ReS-MS/docs/evo-integration.md).

Para desarrolladores: [CONTRIBUTING.md](CONTRIBUTING.md) · [Arquitectura](T-ReS-MS/docs/architecture.md) · [Modo sintético integrado](T-ReS-MS/docs/synthetic-mode.md) · [Backlog épico](backlog.yml). El trabajo en curso se nombra internamente «0.2.1»; el software generado sigue siendo la versión oficial **0.2.0**.

### Requisitos

- Windows 10/11 de 64 bits.
- Para compilar: .NET 10 SDK.
- Para compilar el instalador: Inno Setup 6.
- Visual Studio 2026 o VS Code con C# Dev Kit como entorno de desarrollo recomendado.

El instalador es self-contained: el equipo de destino no necesita tener .NET instalado. Se instala por usuario en `%LOCALAPPDATA%\Programs\T-ReS Multi-Sim`, sin privilegios de administrador. La configuración y los circuitos permanecen fuera de la carpeta de instalación y se conservan al actualizar. El instalador no está firmado, por lo que Windows SmartScreen puede mostrar un aviso.

### Descargar el instalador

El workflow **T-ReS MS Windows installer** compila el instalador en Windows y lo publica como artefacto de GitHub Actions durante 30 días:

1. Abre la pestaña **Actions** del repositorio.
2. Selecciona una ejecución correcta del workflow **T-ReS MS Windows installer**.
3. Descarga el artefacto `T-ReS-MS-Windows-Installer`.
4. Ejecuta el instalador descargado.

El artefacto de Actions es una compilación de CI, no equivale por sí mismo a una publicación firmada de GitHub Release.

### Compilar y crear el instalador

Desde la raíz del repositorio, en PowerShell:

```powershell
dotnet restore .\T-ReS-MS\T-ReS-MS.sln
dotnet test .\T-ReS-MS\tests\TReS.Domain.Tests\TReS.Domain.Tests.csproj -c Release
dotnet build .\T-ReS-MS\T-ReS-MS.sln -c Release

dotnet publish .\T-ReS-MS\src\TReS.App\TReS.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o .\T-ReS-MS\publish\win-x64

& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" /DMyAppVersion=0.2.0 .\T-ReS-MS\installer\TReS-MS.iss
```

El instalador se genera en `T-ReS-MS/artifacts/`.

### Configuración de simuladores

Los puertos y rutas se documentan en [application-configuration.md](T-ReS-MS/docs/application-configuration.md). Valores predeterminados:

| Fuente | Puerto / ruta |
|---|---|
| LMU-Socket | UDP 5000 |
| ACC Broadcasting API v2 | UDP 9000 |
| F1 25 / 2026 Season Pack | UDP 20777 |
| AC1 | Ruta al `telemetry.json` del puente Python |
| EVO | Shared Memory local; log de servidor dedicado opcional |

Los puertos deben coincidir con la configuración del juego o del plugin. T-ReS MS no modifica automáticamente configuraciones de los simuladores.

### Mapas de circuito

No se distribuyen trazados reales ni imágenes de terceros. La aplicación puede usar definiciones JSON propias/autorizadas y calibraciones de tres puntos, o aprender la trayectoria del coche de referencia tras completar una vuelta. La trayectoria aprendida representa el recorrido registrado, no los bordes oficiales ni necesariamente el centro geométrico de la pista.

Consulta [catálogo y calibración](T-ReS-MS/docs/track-map-calibration.md), [superposición de imagen original](T-ReS-MS/docs/overlay-imagen-original.md) y la [plantilla de circuito](T-ReS-MS/track-definition.template.json).

### Validación conocida

La validación local documentada en Windows 11 x64 con .NET SDK 10.0.405 e Inno Setup 6.7.3 registra:

- 72/72 pruebas C# superadas.
- Build Release sin errores ni advertencias.
- Publicación self-contained win-x64 correcta.
- Compilación del instalador, instalación temporal, arranque y desinstalación correctos.
- 33/33 pruebas del dashboard Python T-ReS superadas.

El CI ejecuta además la regresión Python de T-ReS y LedsFanatecLinux en Ubuntu, y las pruebas C# y empaquetado en Windows. Las pruebas sintéticas de continuidad/malfunction ejercitan los transportes de los cinco adaptadores, pero no sustituyen una sesión real.

**Pendiente de validación en vivo:** LMU, ACC, AC1 y EVO no se han probado en sesiones reales. F1 25 tiene configuración UDP preparada y listener comprobado, pero debe validarse la recepción y visualización durante una sesión real. Consulta el [informe de validación Windows](T-ReS-MS/docs/windows-validation.md), la [auditoría y matriz de compatibilidad](T-ReS-MS/docs/audit-and-compatibility-matrix.md) y las [pruebas sintéticas](T-ReS-MS/docs/synthetic-telemetry-tests.md).

## T-ReS clásico (Python)

Dashboard independiente con vistas de carrera y vuelta para Assetto Corsa original (2014). Utiliza Shared Memory para los datos del jugador y el puente Python instalado dentro del juego para recibir información de la parrilla, posiciones y metadatos locales.

Requisitos: Python 3.10+ y PySide6.

### Instalar y ejecutar

Linux/macOS:

```bash
cd T-ReS
python3 -m venv .venv
source .venv/bin/activate
python -m pip install -e .
./run.sh
```

Windows (PowerShell):

```powershell
cd T-ReS
py -m venv .venv
.\.venv\Scripts\Activate.ps1
python -m pip install -e .
.\run.bat
```

### Conectar Assetto Corsa original

1. Copia `T-ReS/integrations/assetto_corsa/TReS.py` y `t_res_ac_shared_memory.py` a `apps/python/TReS/` dentro de la instalación del juego.
2. Activa `[TRES] ACTIVE=1` en `cfg/python.ini`.
3. Reinicia Assetto Corsa y abre **T-ReS Telemetry** desde la barra de apps Python.
4. Selecciona en T-ReS el `telemetry.json` generado y la carpeta `content/tracks` del juego.

Más detalles en [T-ReS/README.md](T-ReS/README.md) y [guía del puente](T-ReS/integrations/assetto_corsa/README.md).

## LedsFanatecLinux

Aplicación Linux independiente para controlar las zonas RGB de RPM/banderas y la pantalla numérica de volantes Fanatec compatibles. Se compone de un servicio `systemd --user` persistente y una GUI PySide6 separada para gestionar perfiles. El servicio es el único proceso que escribe en el hardware y puede seguir activo sin la GUI.

Requisitos: Linux, Python 3.11+, `systemd --user`, driver `hid_fanatec`, soporte `led_class_multicolor` y permisos de escritura del usuario en la interfaz del volante. Para Assetto Corsa original, la fuente completa es Fanatec Rivals; el snapshot de T-ReS es una alternativa parcial.

Instalación:

```bash
cd LedsFanatecLinux
python3 -m pip install -e '.[gui]'
./scripts/install-service.sh
./scripts/run-gui.sh
```

Diagnóstico y mantenimiento:

```bash
systemctl --user status leds-fanatec-linux.service
journalctl --user -u leds-fanatec-linux.service -f
PYTHONPATH=src python3 -m leds_fanatec_linux.diagnose
./scripts/uninstall-service.sh
```

El límite de RPM procede de la telemetría; si falta `max_rpm`, las RPM permanecen apagadas. Si se pierde una muestra reciente, el servicio apaga las zonas y borra la pantalla. Consulta [LedsFanatecLinux/README.md](LedsFanatecLinux/README.md) para requisitos, perfiles y límites completos.

## Pruebas de regresión de los proyectos Python

Desde la raíz del repositorio:

```bash
(cd T-ReS && PYTHONPATH=src python -m unittest discover -s tests -v)
(cd T-ReS && python -m compileall -q src integrations/assetto_corsa)

(cd LedsFanatecLinux && PYTHONPATH=src python3 -m unittest discover -s tests -v)
(cd LedsFanatecLinux && python3 -m compileall -q src scripts)
```

## Estructura

```text
.
├── .github/workflows/       # CI y compilación del instalador Windows
├── T-ReS-MS/                # Aplicación C#/.NET 10 y WPF para Windows
│   ├── src/                 # Dominio, telemetría, adaptadores y aplicación
│   ├── tests/               # Pruebas automatizadas
│   ├── docs/                # Integraciones, auditoría y validación
│   └── installer/           # Script de Inno Setup
├── T-ReS/                   # Dashboard Python y puente de Assetto Corsa
└── LedsFanatecLinux/        # Servicio y GUI Linux para Fanatec
```

## Principios del proyecto

- **Datos reales:** no generar sesiones ni completar campos ausentes con valores supuestos.
- **Compatibilidad honesta:** diferenciar implementación, pruebas automatizadas y validación en vivo.
- **Fuentes desacopladas:** cada simulador tiene su adaptador y contrato de datos.
- **Seguridad de ejecución:** receptores fuera del hilo UI, snapshots validados y datos caducados no presentados como actuales.
- **Independencia:** los proyectos Python existentes y el controlador Linux no dependen de T-ReS MS.

