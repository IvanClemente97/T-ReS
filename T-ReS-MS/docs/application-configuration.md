# Configuración de T-ReS MS

La aplicación lee su configuración desde:

`%LOCALAPPDATA%\T-ReS-MS\settings.json`

Si el archivo no existe, usa valores predeterminados para LMU, ACC, F1 25/2026 y EVO Shared Memory. AC1 se activa cuando se configura `ac1SnapshotPath`.

## Ejemplo

Consulta `settings.example.json` en la raíz de T-ReS-MS. Copia el contenido al archivo de configuración del usuario y ajusta las rutas/contraseñas localmente. No guardes contraseñas reales en Git.

## Puertos predeterminados

| Simulador | Puerto | Dirección |
|---|---:|---|
| LMU-Socket | 5000 | UDP, escucha en todas las interfaces |
| ACC Broadcasting API v2 | 9000 | UDP, destino 127.0.0.1 |
| F1 25 / 2026 Season Pack | 20777 | UDP, escucha en todas las interfaces |

Los puertos deben coincidir con la configuración del plugin/juego. El adaptador ACC envía el paquete de registro y solicita Entry List y Track Data.

## AC1

`ac1SnapshotPath` debe apuntar al `telemetry.json` que escribe el plugin Python T-ReS instalado dentro de Assetto Corsa.

## EVO

Shared Memory se detecta automáticamente. `evoServerLogPath` es opcional y solo se usa si hay un servidor dedicado EVO cuyo log se quiere usar para enriquecer nombres/modelos y clasificación provisional de práctica/clasificación.

## Coordinación y render

La aplicación consulta adaptadores en segundo plano cada 33 ms y renderiza la vista WPF con DispatcherTimer a un objetivo de 30 Hz. Las fuentes conservan sus propios timestamps; los snapshots repetidos no reemplazan muestras más recientes. Las posiciones XYZ/2D se muestran como coordenadas relativas hasta que exista geometría de circuito calibrada; TrackProgress se muestra como progreso lineal y no se representa como un mapa de pista inventado.


## Catálogo de circuitos

Las definiciones de geometría/calibración se leen desde `%LOCALAPPDATA%\\T-ReS-MS\\tracks\\*.json`. Consulta [track-map-calibration.md](track-map-calibration.md) y `track-definition.template.json`. No se distribuyen mapas reales; hay que proporcionar datos de circuito y calibración autorizados.
