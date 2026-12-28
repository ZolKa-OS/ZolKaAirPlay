# ZolKaAirPlay

Affichez l'écran et le son d'un iPhone ou iPad sur un PC Windows 10/11 (x64), **sans rien installer** :
ni sur le PC, ni sur l'iPhone, ni Bonjour/iTunes. Le dossier est portable (clé USB comprise).

![ZolKaAirPlay avec un iPhone connecté](docs/connecte.png)

- Recopie d'écran jusqu'en 4K, 30 à 120 i/s, et audio
- Fenêtre vidéo sans bordure qui suit la rotation de l'appareil, cadre façon iPhone en option, plein écran
- Barre flottante : plein écran, premier plan, pivoter, capture, déconnecter
- Code PIN, nouveau à chaque lancement
- Diagnostic réseau intégré (pare-feu, VPN, Wi-Fi invité, isolation des clients)

## Télécharger

[**ZolKaAirPlay-2.0.0-win-x64.zip**](https://github.com/ZolKa-OS/ZolKaAirPlay/releases/latest) : extraire tout le dossier, puis lancer `ZolKaAirPlay.exe`.
Le logiciel n'est pas signé : si Windows affiche « Windows a protégé votre ordinateur », cliquer sur *Informations complémentaires* → *Exécuter quand même*.

## Utilisation

1. Lancer `ZolKaAirPlay.exe` et accepter l'invite administrateur (nécessaire pour le pare-feu).
2. **Démarrer**.
3. iPhone, sur le même Wi-Fi : Centre de contrôle → Recopie de l'écran → le nom affiché, puis saisir le code PIN.

Dans la vidéo : glisser pour déplacer, bords pour redimensionner, `F11` ou double-clic pour le plein écran, `Échap` pour en sortir,
bouger la souris pour la barre flottante.

**Code PIN** : chaque appareil le saisit une fois, puis se reconnecte sans code jusqu'à la fermeture du logiciel.
« Oublier les appareils » ou ⟳ crée un nouveau code sans quitter.

**120 i/s** est un maximum demandé : l'iPhone choisit, et peut rester à 60.

## Construire

Windows 10/11 x64, Internet, ~4 Go libres le temps de la compilation :

```powershell
powershell -ExecutionPolicy Bypass -File .\build_usb.ps1               # moteur + lanceur (20 min la 1re fois)
powershell -ExecutionPolicy Bypass -File .\build_usb.ps1 -SkipEngine   # lanceur seul
dotnet test tests\ZolKaAirPlay.Tests                                   # sans réseau, pare-feu ni droits administrateur
```

Le logiciel est dans `dist\`. `build\` ne sert qu'à compiler et peut être supprimé : il est retéléchargé au besoin.

```
dist\
├─ ZolKaAirPlay.exe + 5 DLL   Lanceur C# / WPF, runtime .NET 8 embarqué
├─ runtime\                   Moteur : UxPlay, GStreamer et FFmpeg réduits au nécessaire
├─ settings.json              Réglages
└─ data\  logs\  captures\    Créés à l'utilisation
```

## Points techniques

- Moteur : [UxPlay](https://github.com/FDH2/UxPlay) 1.74 (mDNS intégré), dans un processus séparé. Un Job Object l'arrête si le lanceur plante.
- `build_usb.ps1` patche UxPlay : sortie non tamponnée, et `engine\zolka_control.h` (rotation en direct, taille de l'image).
- FFmpeg est compilé avec 4 décodeurs (AAC, ALAC, H.264, H.265), et seuls 16 plugins GStreamer sont copiés. Une option d'UxPlay
  passée par `ExtraArgs` peut donc demander un plugin à ajouter à `$GstPlugins`.
- La fenêtre de GStreamer naît cachée puis devient l'enfant de la nôtre (`Video\VideoController.cs`). La barre flottante est une fenêtre à part :
  WPF ne peut pas dessiner au-dessus de Direct3D.
- `-reg` est toujours passé avec `-pin` : sans lui, UxPlay accepte un appareil qui saute l'étape du code.
- Rien n'est écrit dans le registre ni dans `AppData`. Seules les règles de pare-feu `ZolKaAirPlay-*` touchent au système, retirées à la fermeture.
- Tests : `ZOLKA_SCREENSHOTS=<dossier>` enregistre les captures, `ZOLKA_GST=<gst-launch-1.0.exe>` teste une vraie fenêtre GStreamer.

## Licence

[GPL-3.0](LICENSE), comme UxPlay. AirPlay, iPhone et iPad sont des marques d'Apple Inc. ; ce projet n'est pas affilié à Apple.
