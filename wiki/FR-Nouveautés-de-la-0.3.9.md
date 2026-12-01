# Nouveautés de la 0.3.9

## Décodage CW avec le réseau neuronal DeepCW

Dans l'onglet **CW**, le menu **Décodage** choisit entre **DeepCW (réseau neuronal)**, par défaut, et **Classique**, le décodeur des versions précédentes.

DeepCW est le modèle « étroit » de [deepcw-engine](https://github.com/e04/deepcw-engine) d'e04 (licence MIT), réécrit en C# sans bibliothèques externes : il fonctionne de la même façon sous Windows (7 compris), Mac, Linux et Raspberry Pi. Le réseau écoute trois lignes de 12,5 Hz centrées sur le signal et lit la CW même sous le bruit : lors des essais, il décode sans erreur une CW à 28 WPM avec un rapport signal/bruit de −8 dB sur 2500 Hz.

- Le texte apparaît avec 2 à 3 secondes de retard, quand le réseau est sûr : chaque seconde il réécoute les dernières secondes et assemble les fenêtres.
- L'**accord fin automatique** garde le réseau centré sur le signal. La **Largeur** (50–200 Hz) devient la plage de recherche : ±25–100 Hz autour du pitch ou du point cliqué.
- Cela vaut aussi pour les fenêtres de décodage supplémentaires (clic hors de la bande du pitch).
- Chaque canal utilise 1 à 2 % d'un cœur. Le décodeur classique continue d'estimer la vitesse en WPM.
- Avec **Classique**, le seuil et la vitesse RX fonctionnent comme avant.

## Cascade CW façon SkyRoof

La cascade reprend la méthode de [SkyRoof](https://github.com/VE3NEA/SkyRoof) d'Alex Shovkoplyas VE3NEA (AGPL 3.0, la même licence qu'IP-TRX-CTRL) :

- fenêtre de **Blackman** : les signaux forts n'ont plus d'« ailes » ;
- chaque ligne est rapportée à **son propre bruit** (la médiane) : le fond reste uniforme même quand l'AGC de la radio monte et descend ;
- **Intensité** (luminosité) et **Contraste** séparés ;
- **Couleurs** : les six palettes de SkyRoof plus la bleue des versions précédentes ; le choix vaut aussi pour le panadapter ;
- quand la cascade est moins haute que les 256 lignes du spectre, chaque pixel prend le **maximum** des lignes qu'il couvre : les signaux faibles et étroits ne disparaissent pas.

## Moins de RAM et moins de CPU

- L'exécutable n'est plus compressé à l'intérieur : le programme utilise 26 à 40 Mo de RAM en moins. Les fichiers à télécharger sont déjà compressés et ne grossissent pas.
- **Recherche du routeur (UPnP)** : pendant la recherche, la bibliothèque Open.NAT pouvait occuper jusqu'à trois cœurs pendant 30 secondes toutes les minutes et demie (aussi dans les 0.3.6–0.3.8). Désormais le programme demande d'abord au routeur s'il répond (SSDP et NAT-PMP) et n'utilise Open.NAT qu'ensuite. Serveur sans fenêtre : 0,2 à 1 % d'un cœur.
- Linux : plus de boucle à vide quand la carte son USB est débranchée.

Compatible avec toutes les 0.3.x.


---

[Sommaire](Français) · Autres langues: [Italiano](IT-Funzioni-nuove-della-0.3.9) · [English](EN-New-in-0.3.9) · [Español](ES-Novedades-de-la-0.3.9) · [Deutsch](DE-Neu-in-0.3.9)
