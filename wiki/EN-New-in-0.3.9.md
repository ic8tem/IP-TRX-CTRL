# New in 0.3.9

## CW decoding with the DeepCW neural network

In the **CW** tab the **Decoding** menu chooses between **DeepCW (neural network)**, the default, and **Classic**, the decoder of earlier versions.

DeepCW is the "narrow" model of [deepcw-engine](https://github.com/e04/deepcw-engine) by e04 (MIT licence), rewritten in C# without external libraries: it works the same on Windows (7 included), Mac, Linux and Raspberry Pi. The network listens to three 12.5 Hz rows centred on the signal and copies CW even below the noise: in the tests it decodes 28 WPM CW at a signal-to-noise ratio of −8 dB in 2500 Hz without errors.

- Text appears with a 2–3 second delay, once the network is sure: every second it listens again to the last few seconds and merges the windows.
- **Automatic fine tuning** keeps the network centred on the signal. **Width** (50–200 Hz) becomes the search range: ±25–100 Hz around the pitch or the clicked point.
- It also works in the extra decoding windows (click outside the pitch band).
- Each channel uses 1–2 % of a core. The classic decoder still estimates the speed in WPM.
- With **Classic**, threshold and RX speed work as before.

## CW waterfall in SkyRoof style

The waterfall follows the method of [SkyRoof](https://github.com/VE3NEA/SkyRoof) by Alex Shovkoplyas VE3NEA (AGPL 3.0, the same licence as IP-TRX-CTRL):

- **Blackman** window: strong signals no longer have "wings";
- every row is referred to **its own noise** (the median): the background stays even when the radio's AGC goes up and down;
- separate **Intensity** (brightness) and **Contrast**;
- **Colours**: the six SkyRoof palettes plus the blue one of earlier versions; the choice also applies to the panadapter;
- when the waterfall is lower than the 256 spectrum rows, each pixel takes the **maximum** of the rows it covers: weak, narrow signals do not disappear.

## Less RAM and less CPU

- The executable is no longer compressed inside: the program uses 26–40 MB less RAM. The download files are already compressed and do not grow.
- **Router search (UPnP)**: during the search the Open.NAT library could keep up to three cores busy for 30 seconds every minute and a half (also in 0.3.6–0.3.8). Now the program first asks the router whether it answers (SSDP and NAT-PMP) and only then uses Open.NAT. Headless server: 0.2–1 % of a core.
- Linux: no busy loop when the USB sound card is unplugged.

Compatible with all 0.3.x versions.


---

[Contents](English) · Other languages: [Italiano](IT-Funzioni-nuove-della-0.3.9) · [Español](ES-Novedades-de-la-0.3.9) · [Français](FR-Nouveautés-de-la-0.3.9) · [Deutsch](DE-Neu-in-0.3.9)
