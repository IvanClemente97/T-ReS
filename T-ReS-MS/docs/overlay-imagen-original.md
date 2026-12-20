# Superponer la imagen original del circuito sobre el trazado aprendido

Esta guía explica cómo poner una imagen de un circuito (por ejemplo el mapa
oficial de Melbourne) encima del trazado que T-ReS MS aprende de tu vuelta,
para comparar ambas cosas: la imagen como referencia visual y, encima, la
trazada aprendida y los coches en su posición XY exacta.

## Primero, una duda frecuente: ¿vale el trazado aprendido con otro formato UDP?

Sí. Reutilizar el trazado aprendido entre los formatos UDP 2025 y 2026 es
correcto. El formato cambia cómo viajan los datos en los paquetes (tamaños y
campos), pero no cambia ni la identidad del circuito (simulador + circuito +
layout, que es la clave del archivo aprendido) ni las coordenadas del mundo:
la posición XY de los coches es la misma escala y los mismos ejes en ambos
formatos. Por eso un trazado aprendido con 2025 se aplica tal cual en 2026,
como ya comprobaste en sesión real.

Lo que sí obliga a reaprender es la **versión del aprendizaje**, no el
formato UDP. Los trazados guardados por versiones antiguas (sin
`learnedVersion` en el JSON, o con `learnedVersion: 1`) se aprendieron con
otro muestreo/suavizado y sin garantizar que el trazado empiece en meta. La
versión actual es la 2 (`learnedVersion: 2`, muestreo denso cada 1,5 m sin
suavizado y trazado rotado para empezar en la línea de salida, para que la
fracción de vuelta proyectada sobre el trazado coincida con la real).

Si tu trazado guardado es de una versión antigua, la app lo reaprende
automáticamente en cuanto des una vuelta completa, conservando el viejo en
pantalla hasta que la vuelta nueva se cierra (no te quedas sin mapa a mitad
de sesión). También puedes forzarlo cuando quieras con el botón
**Reaprender**. Para la calibración por fracción de vuelta de esta
guía conviene tener el trazado en versión 2: si no, la imagen puede salir
desplazada a lo largo del circuito aunque los puntos estén bien.

## La idea, con honestidad

Una imagen PNG/JPG **no trae coordenadas**: es solo píxeles. Sin decirle a la
app qué punto de la imagen corresponde a qué punto del circuito, no hay
calibración automática posible, y la app no va a inventársela. Lo que sí hace
es, a partir de unos pocos puntos que tú marques (mínimo 2, recomendado 3-4
repartidos por el circuito), calcular la transformación de similitud
(escala uniforme + rotación + traslación + espejo si hace falta, porque en
una imagen la Y crece hacia abajo) que mejor encaja la imagen sobre el
trazado aprendido, y decirte el error RMS de ese encaje en metros.

Ten en cuenta que el mapa oficial de un circuito es un **esquema**, no un
plano a escala: las curvas están simplificadas y a veces ensanchadas para
que se lean. La transformación de similitud no estira un eje más que otro
(eso deformaría el circuito), así que la imagen no coincidirá al metro con
la trazada real en todas partes. La verdad son la trazada aprendida y los
coches en XY; la imagen es la referencia para reconocer el circuito de un
vistazo.

## Paso a paso con Melbourne

### 1. Pon la imagen y el JSON en la carpeta de circuitos

Todo va en `%LOCALAPPDATA%\T-ReS-MS\tracks\`, la misma carpeta donde se
guardan los `learned-*.json`:

- Tu imagen, por ejemplo `melbourne.png` (vale `.png`, `.jpg` o `.jpeg`).
  Descárgala tú de donde la tengas: **no se incluye ninguna imagen de
  terceros en el repositorio**, y la tuya se queda en tu PC.
- El archivo de calibración, por ejemplo `melbourne-overlay.json`. Tienes un
  ejemplo en `docs/examples/melbourne-overlay.example.json`: cópialo a la
  carpeta de circuitos y renómbralo quitando el `.example`.

El JSON del ejemplo trae los píxeles **inventados** para una imagen
hipotética de 1000×600: hay que sustituirlos por los de tu imagen (paso 3).
El campo `file` es relativo a la carpeta del JSON, así que imagen y JSON
viajan juntos. `opacity` va de 0 a 1 (0,85 por defecto).

### 2. Identidad del circuito: qué poner en simulatorId / trackId / displayName

```json
"simulatorId": "f1",
"trackId": "melbourne",
"displayName": "Melbourne"
```

El emparejamiento busca primero por `trackId` y, si no casa, por
`displayName`. En F1 el juego reporta el circuito con un `trackId` numérico,
así que lo que hace que case es el `displayName`: pon el nombre tal y como lo
muestra la app en pantalla (en este caso `Melbourne`, sin importar
mayúsculas). Si la app mostrara otro nombre, usa ese. El `trackId` del JSON
puedes dejarlo como texto legible (`melbourne`) sin problema.

Si el circuito tuviera layouts y tu imagen fuera de uno concreto, añade
`"layout": "..."` con el nombre del layout tal y como lo reporta el juego.
Sin `layout`, la imagen vale para cualquier layout de ese circuito; con
`layout`, nunca se aplicará a otro layout distinto.

### 3. Marca los puntos de calibración sobre tu imagen

Necesitas, para 3-4 sitios reconocibles del circuito (meta, una curva de
cada zona), dos datos por sitio:

- **El píxel en tu imagen** (`imageX`, `imageY`): abre la imagen en
  cualquier editor (Paint mismo vale: al mover el cursor muestra las
  coordenadas en la barra de estado). El origen es la esquina superior
  izquierda, X crece a la derecha e Y hacia abajo. Apunta el centro de la
  pista en ese sitio, no el borde. No des la vuelta a la imagen ni corrijas
  nada: el espejo entre imagen y mundo lo resuelve el ajuste.
- **Dónde está ese sitio en la vuelta** (`lapProgress`): la fracción de
  vuelta por longitud de arco, 0 en meta y 0,5 a mitad de vuelta. Valores
  orientativos para Albert Park (ajústalos a tu imagen y a lo que veas en la
  app; son aproximados, no medidos):

  | Punto | lapProgress orientativo |
  |---|---|
  | Meta (línea de salida) | 0.00 |
  | Curva 3 | 0.17 |
  | Curva 6 | 0.38 |
  | Curva 11 | 0.64 |
  | Curva 14 | 0.84 |

  Elige puntos repartidos por todo el circuito (no tres seguidos en la misma
  zona): el encaje sale mucho mejor. Con solo 2 puntos la transformación
  encaja siempre perfecta (RMS 0) pero puede quedar girada o escalada mal
  sin que nada te avise; con 3-4 el RMS ya te dice si algo está mal.

Ejemplo con esos puntos (píxeles inventados, sustitúyelos):

```json
"calibrationPoints": [
  { "_punto": "meta (línea de salida)", "imageX": 180, "imageY": 470, "lapProgress": 0.0 },
  { "_punto": "curva 3",  "imageX": 760, "imageY": 430, "lapProgress": 0.17 },
  { "_punto": "curva 6",  "imageX": 860, "imageY": 180, "lapProgress": 0.38 },
  { "_punto": "curva 11", "imageX": 420, "imageY": 90,  "lapProgress": 0.64 },
  { "_punto": "curva 14", "imageX": 140, "imageY": 220, "lapProgress": 0.84 }
]
```

Los campos que empiezan por `_` son comentarios para ti: la app los ignora.
Ojo con el formato de números en JSON: decimales con punto (`0.17`), no con
coma.

Este método necesita el trazado aprendido (o una definición del catálogo)
para saber dónde cae cada fracción de vuelta: si aún no has dado una vuelta
completa en ese circuito, la app te lo dirá en vez de colocar la imagen a
ojo.

### 4. Comprueba la superposición

Cierra y vuelve a abrir la app (o recarga los circuitos si la app lo ofrece)
y entra en sesión en Melbourne. Con las capas de la vista de mapa puedes
mostrar/ocultar la imagen original, la trazada aprendida y los coches por
separado para comparar. La app muestra el método de calibración usado
(«puntos por fracción de vuelta») y el **error RMS en metros**: cuánto se
desvían, de media, tus puntos de calibración del encaje calculado.

Qué RMS es bueno:

- **Con puntos por fracción de vuelta: por debajo de 10-15 m** es un buen
  encaje para un esquema oficial. Recuerda que el RMS mide el encaje contra
  tus puntos, no contra la realidad: si tus `lapProgress` son aproximados,
  parte del error viene de ahí.
- **Por encima de ~30 m**, algo está mal: revisa que los píxeles sean del
  centro de la pista, que cada `lapProgress` corresponda a esa curva y que
  el trazado aprendido sea versión 2 (reaprende si hace falta).
- Si la imagen sale desplazada de forma uniforme a lo largo del circuito,
  sospecha del punto de meta o de un trazado antiguo sin rotar a meta. Si
  sale «estirada» en una zona y encogida en otra, es el esquema oficial que
  no está a escala: eso no lo arregla ninguna calibración honesta.

Ajusta `opacity` a tu gusto (0,85 deja ver la trazada y los coches encima
sin que la imagen tape el mapa).

## Alternativas de calibración

La app prueba los métodos en este orden: transformación directa, puntos con
coordenadas del mundo, puntos por fracción de vuelta y contorno vectorial.

### Puntos con coordenadas del mundo (`worldX` / `worldY`)

Si prefieres no depender de fracciones de vuelta, cada punto puede llevar
las coordenadas del mundo de ese sitio, en metros, en el mismo espacio que
los coches y el trazado aprendido:

```json
{ "imageX": 180, "imageY": 470, "worldX": 123.4, "worldY": -567.8 }
```

Esos valores salen del archivo `learned-*.json` de ese circuito: su
`centerline` es la lista de puntos del mundo de tu vuelta, en orden desde
meta. El problema es saber qué punto de la lista es la curva 3; por eso,
para la mayoría de casos, `lapProgress` es más cómodo. Con puntos del mundo
bien elegidos, un RMS por debajo de ~5 m es excelente. Estos puntos no
necesitan trazado aprendido para resolver la imagen (aunque sin trazado ni
coches no hay mucho que superponer).

### Contorno vectorial (`vectorOutline`)

En vez de puntos sueltos, puedes trazar el contorno del circuito sobre tu
imagen: una lista de píxeles siguiendo el centro de la pista, en orden (da
igual el sentido y da igual por dónde empieces):

```json
"vectorOutline": [
  { "x": 180, "y": 470 },
  { "x": 300, "y": 460 }
]
```

Hacen falta al menos 8 puntos; cuantos más (30-80), mejor. La app remuestrea
tu contorno y el trazado aprendido por longitud de arco y busca el encaje de
similitud con menor RMS. Es el método que mejor reparte el error de un
esquema no a escala por todo el circuito, a cambio de trazar el contorno a
mano. También necesita el trazado aprendido o una definición del catálogo.

### Transformación directa (`transform`)

Si ya conoces la transformación imagen→mundo (por ejemplo, la copiaste de
otro sitio), puedes darla tal cual y manda sobre todo lo demás:

```json
"transform": { "a": 2.1, "b": -0.4, "translationX": 100, "translationY": -200, "mirrored": true }
```

Sin espejo: `x' = a·x − b·y + translationX`, `y' = b·x + a·y + translationY`.
Con espejo: `x' = a·x + b·y + translationX`, `y' = b·x − a·y + translationY`.
Como no hay puntos contra los que medir, la app no muestra RMS con este
método.

## Si algo no carga

Los errores de carga se muestran en la app (archivo y motivo) en vez de
fallar en silencio: extensión no válida (solo png/jpg/jpeg), JSON mal
formado, un punto con solo uno de `worldX`/`worldY`, `lapProgress` fuera de
[0, 1], o dos archivos declarando la misma imagen para el mismo circuito
(se conserva la primera). Un archivo puede traer solo `referenceImage` sin
`centerline`, o ambas cosas; cada parte carga o falla por separado.

Y la limitación de fondo, otra vez para que quede clara: la imagen sola no
trae coordenadas. Sin puntos, contorno o transformación, no hay calibración
automática posible; con 3-4 puntos bien repartidos, el encaje es sólido y el
RMS te dice cuánto te puedes fiar de él.
