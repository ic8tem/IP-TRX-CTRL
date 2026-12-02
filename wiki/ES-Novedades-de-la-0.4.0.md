# Novedades de la 0.4.0

## .NET 10

El programa pasa de .NET 8 a **.NET 10**, con correcciones hasta noviembre de 2028: .NET 8 ya no recibe correcciones desde el 10 de noviembre de 2026. Los paquetes para Windows 7, 8 y 8.1 siguen con .NET 6 y funcionan como antes.

## Actualizaciones firmadas

Cada versión incluye el archivo **SHA256SUMS**, con la huella de todos los paquetes, firmado con la clave privada del autor (**SHA256SUMS.sig**). Desde la 0.4.0 la actualización automática instala un paquete solo si la firma es válida y la huella está en la lista. Si alguien sustituyera un archivo en GitHub, o si una versión no estuviera firmada, el programa no la instala por sí solo: siempre se puede descargar a mano desde la página de versiones.

Para comprobar a mano un paquete descargado se usa la clave pública `packaging/firma-aggiornamenti.pub.pem` del repositorio:

```
openssl dgst -sha256 -verify firma-aggiornamenti.pub.pem -signature SHA256SUMS.sig SHA256SUMS
sha256sum -c SHA256SUMS --ignore-missing
```

## Nuevas formas de instalarlo

- **Flatpak** para Linux x86_64 y ARM64 (`…-linux-x86_64.flatpak`, `…-linux-aarch64.flatpak`): se abre con un doble clic o con `flatpak install --user ./IP-TRX-CTRL-…flatpak`. Incluye rigctld (Hamlib) y las herramientas para los cables de audio virtuales. Se actualiza descargando el archivo nuevo.
- **Homebrew** en Mac (Apple Silicon e Intel):
  ```
  brew tap ic8tem/tap
  brew trust --cask ic8tem/tap/ip-trx-ctrl
  brew install --cask ic8tem/tap/ip-trx-ctrl
  ```
- **winget** en Windows (x64, x86, ARM64): `winget install ic8tem.IP-TRX-CTRL`, en cuanto Microsoft apruebe el paquete. Las versiones siguientes se proponen a winget automáticamente.

## Menos memoria para el audio

La codificación Opus usa Concentus 2.2: alrededor de una sexta parte menos de memoria temporal por cada bloque de 40 ms.

Compatible con todas las 0.3.x.


---

[Índice](Español) · Otros idiomas: [Italiano](IT-Funzioni-nuove-della-0.4.0) · [English](EN-New-in-0.4.0) · [Français](FR-Nouveautés-de-la-0.4.0) · [Deutsch](DE-Neu-in-0.4.0)
