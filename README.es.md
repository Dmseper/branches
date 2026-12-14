# Branches

[English](README.md) · [Русский](README.ru.md) · [Deutsch](README.de.md) · **Español** · [简体中文](README.zh-CN.md)

Branches es un cliente de Git de escritorio para trabajar con uno o varios repositorios. Abre la carpeta del proyecto, localiza un cambio en el gráfico de commits y revisa el código en la misma ventana.

**[Descargar para Windows, macOS o Linux](https://github.com/Dmseper/branches/releases)**

![Árbol de ramas, historial y cinco archivos del commit seleccionado en Northstar Shop](docs/screenshots/readme/es/main.png)

## Localizar un cambio

Añade un repositorio o la carpeta que contiene varios. Filtra el historial conjunto por repositorio, rama, autor, fecha o ruta de archivo.

En el proyecto de ejemplo Northstar Shop, `main` lleva dos commits de ventaja sobre `origin/main`. Selecciona el primero de la lista y abre `ProductFilter.cs` en el árbol de la derecha. En un commit de fusión puedes elegir el padre con el que quieres comparar el resultado.

Al cambiar de proyecto, Branches ejecuta Fetch en los repositorios con remotos configurados. El número junto a **Update** indica cuántos commits entrantes hay para las ramas actuales. Pulsa **Update** para aplicar los cambios a las copias de trabajo.

## Gestionar archivos del proyecto

En **Archivos**, pulsa **+** para crear un archivo o una carpeta. En el árbol, usa `F2` para cambiar el nombre y `Delete` para enviar el elemento a la papelera tras confirmar. En Linux se necesita `gio` para usar la papelera. El árbol y la búsqueda incluyen los archivos `.env` y `.env.*` que Git ignora.

Arrastra un elemento a una carpeta o usa `Ctrl+X` y `Ctrl+V` para moverlo dentro del proyecto. Comprueba ambas rutas antes de confirmar. Para copiar, mantén pulsada la tecla `Ctrl` al arrastrar (`Option` en macOS).

## Notas y revisión

El filtro nuevo comprueba dos límites de precio. ¿Qué pasa si el mínimo supera al máximo? Selecciona las líneas 13–14 y añádelas a las notas. El fragmento conserva la ruta, la revisión y los números de línea. Copia la lista en Markdown o guárdala en un archivo para la revisión.

![Dos versiones de ProductFilter.cs y una nota sobre el intervalo de precios](docs/screenshots/readme/es/diff.png)

Compara versiones en paralelo o en una sola columna, muestra los espacios en blanco o consulta el archivo completo. También puedes comparar imágenes. Los cambios en la copia de trabajo se guardan automáticamente tras una breve pausa.

Pulsa **+** en **Notas y revisión** para crear una lista. Escribe un recordatorio y añade código u otra entrada con **Añadir texto**. Cada carpeta de proyecto muestra las cinco listas más recientes. Pulsa **Mostrar más** para ver las demás. Puedes asignar las listas antiguas sin proyecto desde su menú.

![Dos carpetas de proyectos y una lista con código y texto libre](docs/screenshots/readme/es/notes.png)

## Preparar un commit

Abre el panel de commits con `Ctrl+K`. Selecciona archivos o bloques de cambios. En el ejemplo, la corrección del cálculo del envío y su prueba van juntas. `shipping.md` queda en la copia de trabajo. Puedes crear el commit localmente o enviarlo de inmediato con Push.

![Tres archivos seleccionados para corregir los gastos de envío, sin incluir shipping.md](docs/screenshots/readme/es/commit.png)

Para cambiar de tarea, guarda los cambios en Stash o Shelf. Si has renombrado archivos, usa Stash con todos los cambios o Shelf. Resuelve conflictos en el editor de tres vías. Al actualizar el proyecto, verás el resultado de cada repositorio.

## Instalación

Instala Git y comprueba que funciona `git --version`. Los paquetes incluyen .NET. Configura el acceso al servidor en Git antes de usar Fetch o Push. Para repositorios de WSL, instala Git dentro de la distribución.

| Plataforma | Paquete y primer inicio |
| --- | --- |
| Windows x64 | Ejecuta `Branches-win-x64-setup.exe` o extrae `Branches-win-x64-portable.zip` y abre `Branches.exe`. |
| Linux x64 | Extrae `Branches-linux-x64.tar.gz` y ejecuta `Branches/Branches.App`. Para AppImage, ejecuta `chmod +x Branches-x86_64.AppImage` y abre el archivo. |
| macOS | Elige `Branches-macos-arm64.zip` para Apple Silicon o `Branches-macos-x64.zip` para Intel. Consulta la [guía de primer inicio](packaging/macos/README-macOS.txt). |

Debian y Ubuntu requieren `libice6` y `libsm6`. Ejecuta `Branches/install.sh` desde la carpeta extraída para añadir la aplicación al menú del escritorio.

## Atajos de teclado

| Buscar | Actualizar | Push | Terminal |
| --- | --- | --- | --- |
| `Ctrl+F` | `Ctrl+T` | `Ctrl+Shift+K` | `Alt+F12` |

En macOS usa `Cmd` en lugar de `Ctrl`. Personaliza los atajos en la sección `KeyBindings` de `settings.json`.

## Compilar desde el código fuente

Necesitas Git y el [SDK de .NET 10](global.json). En Linux y WSL también necesitas un compilador de C que admita el enlazado estático.

```sh
dotnet restore Branches.sln
dotnet run --project src/Branches.App/Branches.App.csproj
dotnet test Branches.sln --filter 'TestTier!=UiAudit'
```

[Pruebas](docs/testing.md) · [Mapa de la aplicación (ruso)](docs/application-map.md) · [Capturas, paquetes y diagnóstico](docs/maintenance.md)
