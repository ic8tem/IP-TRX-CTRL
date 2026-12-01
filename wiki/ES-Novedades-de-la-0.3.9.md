# Novedades de la 0.3.9

## Decodificación CW con la red neuronal DeepCW

En la pestaña **CW** el menú **Decodificación** elige entre **DeepCW (red neuronal)**, por defecto, y **Clásico**, el decodificador de las versiones anteriores.

DeepCW es el modelo «estrecho» de [deepcw-engine](https://github.com/e04/deepcw-engine) de e04 (licencia MIT), reescrito en C# sin bibliotecas externas: funciona igual en Windows (también 7), Mac, Linux y Raspberry Pi. La red escucha tres filas de 12,5 Hz centradas en la señal y lee el CW incluso bajo el ruido: en las pruebas decodifica sin errores CW a 28 WPM con una relación señal/ruido de −8 dB en 2500 Hz.

- El texto aparece con 2–3 segundos de retardo, cuando la red está segura: cada segundo vuelve a escuchar los últimos segundos y une las ventanas.
- La **sintonía fina automática** mantiene la red centrada en la señal. El **Ancho** (50–200 Hz) pasa a ser el margen de búsqueda: ±25–100 Hz alrededor del pitch o del punto pulsado.
- Vale también para las ventanas de decodificación adicionales (clic fuera de la franja del pitch).
- Cada canal usa el 1–2 % de un núcleo. El decodificador clásico sigue estimando la velocidad en WPM.
- Con **Clásico** vuelven el umbral y la velocidad RX como antes.

## Cascada CW al estilo SkyRoof

La cascada sigue el método de [SkyRoof](https://github.com/VE3NEA/SkyRoof) de Alex Shovkoplyas VE3NEA (AGPL 3.0, la misma licencia de IP-TRX-CTRL):

- ventana de **Blackman**: las señales fuertes ya no tienen «alas»;
- cada fila se refiere a **su propio ruido** (la mediana): el fondo queda uniforme aunque el AGC de la radio suba y baje;
- **Intensidad** (brillo) y **Contraste** separados;
- **Colores**: las seis paletas de SkyRoof más la azul de las versiones anteriores; la elección vale también para el panadaptador;
- cuando la cascada es más baja que las 256 filas del espectro, cada píxel toma el **máximo** de las filas que cubre: las señales débiles y estrechas no desaparecen.

## Menos RAM y menos CPU

- El ejecutable ya no está comprimido por dentro: el programa usa 26–40 MB menos de RAM. Los archivos de descarga ya están comprimidos y no crecen.
- **Búsqueda del router (UPnP)**: durante la búsqueda la biblioteca Open.NAT podía ocupar hasta tres núcleos durante 30 segundos cada minuto y medio (también en las 0.3.6–0.3.8). Ahora el programa pregunta primero al router si responde (SSDP y NAT-PMP) y solo después usa Open.NAT. Servidor sin ventana: 0,2–1 % de un núcleo.
- Linux: sin bucles en vacío si se desconecta la tarjeta de sonido USB.

Compatible con todas las 0.3.x.


---

[Índice](Español) · Otros idiomas: [Italiano](IT-Funzioni-nuove-della-0.3.9) · [English](EN-New-in-0.3.9) · [Français](FR-Nouveautés-de-la-0.3.9) · [Deutsch](DE-Neu-in-0.3.9)
