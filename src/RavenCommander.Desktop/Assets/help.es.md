# Ayuda de RavenCommander

RavenCommander es un gestor de archivos de dos paneles que combina las formas de trabajo de Total Commander y Midnight Commander.
Cada acción tiene una tecla; la paleta de comandos **Alt+X** (F9 en el perfil MC) encuentra cualquier comando por su nombre. La cinta
de la parte superior agrupa los comandos por tema (Inicio, Ver, Herramientas, Archivos comprimidos, Red; la configuración y la ayuda están en **Archivo**);
la flecha de su extremo derecho la contrae a sus pestañas. Lo que no está en ella (movimiento del cursor,
historial…) tiene su tecla y está en la paleta. F9 muestra las teclas de acceso de la cinta (perfil TC).

## Panel

| Tecla | Acción |
| --- | --- |
| Tab | cambiar de panel |
| Enter | entrar, abrir (también archivos comprimidos) |
| Backspace | directorio superior |
| Insert / Space | marcar (Space: también el tamaño del directorio) |
| Num+ / Num− / Num* | marcar por máscara, desmarcar, invertir |
| Ctrl+F3…F7 | ordenar por nombre, extensión, fecha, tamaño, sin ordenar |
| Ctrl+H | archivos ocultos |
| Ctrl+F1 / Ctrl+F2 / Ctrl+Shift+F1 | vista breve, completa, de miniaturas |
| Ctrl+B | vista en rama: los archivos de los subdirectorios en una sola lista (de nuevo: volver) |
| Ctrl+Q / Ctrl+Shift+I / Ctrl+F8 | vista rápida, información, árbol de directorios en el otro panel |
| Ctrl+T / Ctrl+W | nueva pestaña, cerrar pestaña |
| Alt+F1 / Alt+F2 | volumen en el panel izquierdo / derecho |
| Ctrl+D | directorios favoritos |
| Ctrl+Alt+L | navegación vinculada (el otro panel sigue al activo) |

## Operaciones con archivos

| Tecla | Acción |
| --- | --- |
| F3 / F4 | visor / editor |
| F5 / F6 | copiar / mover (también con máscara de destino: `*.bak`; varios destinos con `;`: `/mnt/a; ~/b`) |
| Shift+F6 / F2 | renombrar |
| F7 | nuevo directorio |
| F8 / Shift+F8 | a la papelera / eliminar permanentemente |
| Ctrl+M | renombrado múltiple (F2 plantillas, F3 lista de nombres en el editor externo) |
| Alt+Enter | propiedades (permisos, propietario, chattr) |
| Alt+F5 / Alt+F9 | comprimir / descomprimir |
| Ctrl+Shift+F3 | edición hexadecimal |
| Ctrl+Shift+U | herramientas (dividir, sumas de verificación, codificación en partes, impresión…) |

## Búsqueda

La ventana de búsqueda **Alt+F7** busca por nombre, contenido (texto, palabra completa, expresión regular, bytes hex), tamaño y
fecha; el botón “Enviar al panel” muestra los resultados como un panel en el que todas las operaciones con archivos actúan sobre los archivos reales.
También encuentra duplicados. **Shift+F2** compara los directorios de los dos paneles, **Ctrl+Shift+D** compara dos archivos.

## Visor

Esc cierra · Space/PageDown avanza página · H hex · W ajuste de línea · E codificación · F7 / F3 buscar · Ctrl+G ir a una línea, a un desplazamiento `0x…`
o a un porcentaje · N / P archivo siguiente / anterior · Ctrl+B / Alt+B marcadores · F seguimiento (tail) · T vista de código fuente o
formateada de Markdown y HTML. Los archivos de texto `.gz`, `.bz2`, `.xz` y `.zst` se muestran descomprimidos.

## Editor

Ctrl+S guardar (se conservan la codificación y los finales de línea) · Ctrl+F / Ctrl+H buscar y reemplazar · Ctrl+G línea ·
Ctrl+F2 / F2 marcador · Ctrl+B paréntesis correspondiente · Ctrl+Space autocompletado · Ctrl+] ctags · Ctrl+Shift+R / Ctrl+Shift+P
macro · Ctrl+Shift+X filtro · Alt+Q párrafo · Insert sobrescritura · Ctrl+E codificación y finales de línea · Alt+arrastrar o
Alt+Shift+flechas: selección por columnas (rectangular); escribir, borrar, copiar y pegar actúan en cada una de sus líneas ·
Ctrl+Z / Ctrl+Y deshacer, rehacer.

## Línea de comandos y terminal

La línea de comandos situada bajo los paneles se ejecuta en el shell del terminal integrado; **Ctrl+O** muestra u oculta el
terminal. El `cd` integrado también funciona en archivos comprimidos y ubicaciones remotas. Macros: `%f` el archivo bajo el cursor, `%F` el del
otro panel, `%d` / `%D` directorios, `%s` / `%S` elementos marcados, `%t` / `%T` solo los marcados. Tab completa,
Up/Down recorren el historial, Ctrl+Enter inserta el nombre del archivo bajo el cursor, Ctrl+Shift+Enter su ruta. El panel
sigue el directorio del shell (bash, zsh, fish).

## Red y archivos comprimidos

**Ctrl+F**: conexiones (SFTP, FTP, FTPS, GVfs), conexiones activas, registro. **Ctrl+Shift+Y**: sincronizar. Enter abre
los archivos comprimidos; ZIP y la familia tar también se pueden modificar.

## Configuración

**Ctrl+Alt+K** teclas (perfil TC / MC, teclas propias, conflictos, restablecer valores de fábrica). **Archivo → Configuración → Idioma**: English,
Magyar, Deutsch, Français, Español, Português, 简体中文, 日本語, o el idioma del sistema; se aplica tras
reiniciar. **Archivo → Editar cinta**: se puede modificar la cinta (pestañas, grupos, botones y su tamaño). La
configuración está en `~/.config/RavenCommander`; el comando “Configuración” la exporta y la importa. Ctrl+Plus / Ctrl+Minus /
Ctrl+0: zoom.
