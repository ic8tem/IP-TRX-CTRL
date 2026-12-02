# Nouveautés de la 0.4.0

## .NET 10

Le programme passe de .NET 8 à **.NET 10**, corrigé jusqu'en novembre 2028 : .NET 8 ne reçoit plus de corrections depuis le 10 novembre 2026. Les paquets pour Windows 7, 8 et 8.1 restent sur .NET 6 et fonctionnent comme avant.

## Mises à jour signées

Chaque version contient le fichier **SHA256SUMS**, avec l'empreinte de tous les paquets, signé avec la clé privée de l'auteur (**SHA256SUMS.sig**). Depuis la 0.4.0, la mise à jour automatique n'installe un paquet que si la signature est valide et que l'empreinte figure dans la liste. Si quelqu'un remplaçait un fichier sur GitHub, ou si une version n'était pas signée, le programme ne l'installerait pas tout seul : on peut toujours la télécharger à la main depuis la page des versions.

Pour vérifier à la main un paquet téléchargé, utilisez la clé publique `packaging/firma-aggiornamenti.pub.pem` du dépôt :

```
openssl dgst -sha256 -verify firma-aggiornamenti.pub.pem -signature SHA256SUMS.sig SHA256SUMS
sha256sum -c SHA256SUMS --ignore-missing
```

## Nouvelles façons de l'installer

- **Flatpak** pour Linux x86_64 et ARM64 (`…-linux-x86_64.flatpak`, `…-linux-aarch64.flatpak`) : s'ouvre d'un double clic ou avec `flatpak install --user ./IP-TRX-CTRL-…flatpak`. Il contient aussi rigctld (Hamlib) et les outils pour les câbles audio virtuels. On le met à jour en téléchargeant le nouveau fichier.
- **Homebrew** sur Mac (Apple Silicon et Intel) :
  ```
  brew tap ic8tem/tap
  brew trust --cask ic8tem/tap/ip-trx-ctrl
  brew install --cask ic8tem/tap/ip-trx-ctrl
  ```
- **winget** sous Windows (x64, x86, ARM64) : `winget install ic8tem.IP-TRX-CTRL`, dès que Microsoft approuve le paquet. Les versions suivantes sont proposées à winget automatiquement.

## Moins de mémoire pour l'audio

L'encodage Opus utilise Concentus 2.2 : environ un sixième de mémoire temporaire en moins pour chaque bloc de 40 ms.

Compatible avec toutes les 0.3.x.


---

[Sommaire](Français) · Autres langues: [Italiano](IT-Funzioni-nuove-della-0.4.0) · [English](EN-New-in-0.4.0) · [Español](ES-Novedades-de-la-0.4.0) · [Deutsch](DE-Neu-in-0.4.0)
