# New in 0.4.0

## .NET 10

The program moves from .NET 8 to **.NET 10**, supported until November 2028: .NET 8 has received no fixes since 10 November 2026. The packages for Windows 7, 8 and 8.1 stay on .NET 6 and work as before.

## Signed updates

Every release carries a **SHA256SUMS** file with the hash of every package, signed with the author's private key (**SHA256SUMS.sig**). From 0.4.0 the automatic update installs a package only if the signature is valid and the hash is in the list. If a file on GitHub were replaced, or a release were unsigned, the program would not install it by itself: it can always be downloaded by hand from the releases page.

To check a downloaded package by hand, use the public key `packaging/firma-aggiornamenti.pub.pem` in the repository:

```
openssl dgst -sha256 -verify firma-aggiornamenti.pub.pem -signature SHA256SUMS.sig SHA256SUMS
sha256sum -c SHA256SUMS --ignore-missing
```

## New ways to install it

- **Flatpak** for Linux x86_64 and ARM64 (`…-linux-x86_64.flatpak`, `…-linux-aarch64.flatpak`): open it with a double click or run `flatpak install --user ./IP-TRX-CTRL-…flatpak`. It includes rigctld (Hamlib) and the tools for the virtual audio cables. Update it by downloading the new file.
- **Homebrew** on Macs (Apple Silicon and Intel):
  ```
  brew tap ic8tem/tap
  brew trust --cask ic8tem/tap/ip-trx-ctrl
  brew install --cask ic8tem/tap/ip-trx-ctrl
  ```
- **winget** on Windows (x64, x86, ARM64): `winget install ic8tem.IP-TRX-CTRL`, as soon as Microsoft approves the package. Later versions are submitted to winget automatically.

## Less memory for audio

Opus encoding now uses Concentus 2.2: about one sixth less temporary memory for every 40 ms block.

Compatible with all 0.3.x versions.


---

[Contents](English) · Other languages: [Italiano](IT-Funzioni-nuove-della-0.4.0) · [Español](ES-Novedades-de-la-0.4.0) · [Français](FR-Nouveautés-de-la-0.4.0) · [Deutsch](DE-Neu-in-0.4.0)
