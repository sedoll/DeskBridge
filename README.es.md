<img src="docs/icon.png" width="96" alt="">

# DeskBridge

[한국어](README.md) | [English](README.en.md) | [简体中文](README.zh.md) | [日本語](README.ja.md) | **Español** | [Français](README.fr.md)

Usa hasta 4 PC con un solo ratón y un solo teclado (como Mouse Without Borders o Synergy).
Lleva el ratón más allá del borde de la pantalla y pasa al PC colocado a su lado.

- Hasta 4 PC, mezclando Windows y Linux (X11)
- Ratón y teclado compartidos (incluidas las teclas coreanas Han/Eng y Hanja)
- Portapapeles compartido (texto; también imágenes entre PC con Windows)
- Arrastrar y soltar archivos (entre PC con Windows): arrastra archivos en el Explorador hasta la pantalla de otro PC y suéltalos en cualquier carpeta para copiarlos. Mientras llevas archivos a otro PC, una etiqueta con el icono y el nombre del archivo (p. ej. `report.pdf 외 2개`, «y 2 más») sigue al cursor
- Disposición de pantallas: la pantalla de cada PC se dibuja a escala según su resolución; arrástralas para que se toquen por cualquier lado (arriba, abajo, izquierda, derecha). La disposición se comparte entre todos los PC
- Cuando un PC se conecta a los demás, el resto se conecta entre sí automáticamente (cada PC se enlaza directamente con todos)
- El primer emparejamiento busca los PC en la red local automáticamente; después se reconecta solo con las direcciones recordadas, aunque cambie la red
- Todo el tráfico va cifrado y autenticado con una clave derivada de la contraseña (AES-GCM, claves por sesión)

La interfaz de la aplicación está en coreano. Abajo, los nombres de menús y botones van en español con la etiqueta coreana entre paréntesis.

## Descarga

Descárgalo desde [Releases](../../releases).

- Windows: `DeskBridge.exe` (sin instalación, incluye .NET)
- Linux x64: `deskbridge`

## Uso

### Windows
1. Ejecuta `DeskBridge.exe` en todos los PC. Cuando pregunte si se permite a través del firewall, elige **Sí** (예).
2. Escribe la **misma contraseña** (8 caracteres o más) en todos los PC (비밀번호).
3. En un PC, pulsa **Buscar en esta red** (같은 네트워크에서 찾기), marca los PC que quieras añadir y guarda (저장). Esos PC también se conectan entre sí automáticamente.
4. En la disposición de pantallas, arrastra cada pantalla para que coincida con la posición real de tus monitores. Un cambio hecho en un PC se aplica a todos.

Para quitar un PC, selecciónalo en la lista **PC conectados** (연결된 PC) de la configuración y pulsa **Desconectar** (연결 해제).

Menú del icono de la bandeja: **Desconectar / Reconectar** (연결 끊기 / 다시 연결), Configuración (설정), Ventana de depuración (디버그 창), Salir (종료).
Pulsa **Pausa** para devolver el ratón a tu propio PC al instante.
Si ejecutas `DeskBridge.exe` otra vez, no se abre una segunda copia: se abre la configuración de la que ya está en marcha.

### Linux (sesión Xorg)
```bash
sudo apt install libxtst6 xclip      # adáptalo a tu distribución
chmod +x deskbridge
./deskbridge setup                   # contraseña, añadir/quitar PC, posición de la pantalla
./deskbridge
```
Las sesiones Wayland no son compatibles (elige una sesión «Xorg» en la pantalla de inicio de sesión).
En Linux no están disponibles arrastrar y soltar archivos ni el portapapeles de imágenes.
Si el firewall ufw está activo, abre el puerto: `sudo ufw allow 24850`.

## Uso entre redes distintas

DeskBridge conecta los PC directamente, sin servidor intermedio. Cuando los PC están en redes distintas, deben poder alcanzarse mediante alguna de estas opciones:

- Una VPN como [Tailscale](https://tailscale.com) (lo más sencillo; sus direcciones se recuerdan solas tras la primera conexión)
- IPv6
- Redirección de puertos en el router (TCP 24850)

También puedes poner una IP de Tailscale o un nombre de dominio en **Dirección de un PC en otra red** (다른 네트워크의 PC 주소) en la configuración.

## Puertos

- TCP 24850: conexiones
- UDP 24850: búsqueda de PC en la red local

## Solución de problemas

- **Los PC no aparecen al buscar**: comprueba que todos tengan la última versión y estén permitidos en el firewall. Cambia el perfil de red a «Privada» o desactiva el aislamiento de AP (aislamiento inalámbrico) del router.
- **El cursor no se ve en el otro PC**: Windows oculta el cursor en los PC sin ratón conectado. Mientras un PC está siendo controlado, DeskBridge activa las «Teclas de mouse» de Windows para forzar que se vea, y luego restaura el ajuste. Mientras tanto, el teclado numérico puede mover el ratón.
- **Aparece un aviso de seguridad cada vez que se abre**: los exe descargados de internet llevan una marca de «procede de internet». DeskBridge se quita esa marca a sí mismo la primera vez que se ejecuta, así que el aviso deja de salir después. El aviso de la primera vez solo lo evita un exe firmado digitalmente.

## Modo de depuración

- Windows: usa **Ventana de depuración** (디버그 창) en el menú de la bandeja, o ejecuta `DeskBridge-debug.bat` (= `DeskBridge.exe --debug`).
  Muestra el estado en vivo de este PC (modo, posición del cursor, conexiones, disposición de pantallas) y el registro a medida que crece. Activa **Registrar cada movimiento del ratón** (모든 마우스 이동 기록) para anotar cada movimiento.
- Linux: `./deskbridge --debug` muestra lo mismo en la terminal.
- Ubicación de la configuración y el registro: Windows `%APPDATA%\DeskBridge\`, Linux `~/.config/DeskBridge/` (`deskbridge.json`, `deskbridge.log`)

## Problemas corregidos y sus causas

Problemas reales encontrados durante el desarrollo. Consúltalos si ves un síntoma parecido.

| Versión | Síntoma | Causa | Solución |
|---|---|---|---|
| v0.2 | Los PC en el mismo router no aparecen al buscar | En la primera ejecución la contraseña está vacía, así que se abre antes la configuración, y hasta cerrarla la aplicación no respondía a las búsquedas. Con esa ventana abierta en ambos PC, ninguno encontraba al otro. Además, la red estaba como «Pública» y el firewall la bloqueaba | Responder a las búsquedas aunque la configuración esté abierta. Preguntar en la primera ejecución si se añade una regla de firewall |
| v0.2 | Tras una búsqueda, los PC no vuelven a aparecer nunca | Si el lado que busca se cierra primero, Windows devuelve un error (ConnectionReset) al lado que responde, y ese error detenía el hilo de respuesta | Ignorar ese error y seguir respondiendo |
| v0.2 | El teclado funciona pero el cursor no se ve en el otro PC | Windows oculta el cursor en los PC sin ratón conectado (p. ej. portátiles) | Activar las «Teclas de mouse» de Windows solo mientras se controla el PC para forzar el cursor, y luego restaurarlas |
| v0.3.2 | El mismo PC aparece dos veces en la disposición y las conexiones se rehacen sin parar | La configuración se guardaba junto al exe, así que ejecutarlo desde otra carpeta lo registraba como un PC nuevo. El otro PC recordaba las entradas antiguas y seguía conectándose a ellas | Guardar la configuración en `%APPDATA%\DeskBridge\` y eliminar automáticamente las entradas antiguas con el mismo nombre de equipo |
| v0.3.3 | El cursor en el otro PC corre a una esquina de la pantalla y se queda ahí | Al llegar al borde, la aplicación aparca el cursor oculto en el centro de la pantalla, pero el movimiento que tocó el borde se dejaba pasar y devolvía el cursor al borde. Desde entonces cada movimiento contaba como un salto del centro al borde (unos 960 px). El registro de depuración lo mostraba como saltos de unos 1000 px por movimiento | Bloquear el movimiento que cruza el borde y medir el desplazamiento desde la posición real del cursor |
| v0.3.4 | En el PC controlado (portátil), abrir la configuración de DeskBridge y pulsar su botón de cerrar (X) congela el ratón en su sitio | Al pulsar el botón de cerrar de una ventana, Windows ejecuta dentro del programa de esa ventana un bucle de «esperar hasta soltar el botón del ratón» que solo atiende mensajes del ratón. DeskBridge inyectaba la entrada recibida a través de ese mismo hilo de interfaz, así que el «soltar» que terminaría el bucle nunca podía inyectarse (interbloqueo). Los botones de cerrar de otros programas iban bien porque su bucle corre en su propio hilo | Inyectar la entrada de ratón y teclado recibida directamente desde el hilo de red, sin pasar por el de interfaz |
| v0.3.6 | Al ir y venir rápido entre PC con archivos a cuestas, a veces los archivos se pierden | Cruzar un borde tarda un momento en comprobar qué se está arrastrando. (1) Soltar el botón durante esa comprobación enviaba el «soltar» al PC equivocado, así que los archivos se cogían pero nunca se soltaban. (2) Ir hacia el borde justo después de coger un archivo terminaba la comprobación de 0,45 s antes de que el Explorador empezara el arrastre | Retener el «soltar» hecho durante la comprobación y reproducirlo como soltar en el PC donde llega el cursor. Esperar hasta 0,9 s. Borrar el estado de «llevando archivos» en cuanto se sueltan en otro PC |
| v0.3.8 | Al conectarse por NoMachine a un PC con Linux, la resolución en la disposición es menor que la real | La resolución se leía una sola vez al arrancar, y NoMachine la cambia temporalmente al conectarse | Linux comprueba la resolución cada segundo y Windows cuando cambia la configuración de pantalla; si cambia, avisa a los PC conectados |

## Limitaciones

- Los botones laterales del ratón (atrás/adelante), Ctrl+Alt+Supr y la entrada en ventanas elevadas (administrador) no se reenvían.
- Los archivos soltados fuera del Explorador o del escritorio se guardan en el escritorio. Con varias pestañas en una ventana del Explorador de Windows 11, los archivos pueden ir a la carpeta de la primera pestaña.
- Como máximo 4 PC. Un PC con varios monitores se trata como una sola pantalla grande.
- Para iniciar con Windows: pulsa `Win+R` → `shell:startup` y pon ahí un acceso directo al exe.

## Compilación

Requiere el SDK de .NET 9.

```bash
dotnet publish DeskBridge -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
dotnet publish DeskBridge.Linux -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true
DeskBridge.exe --selftest            # autoprueba (selftest.log)
```

## Licencia

MIT
