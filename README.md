# ZolKaAirPlay

Affichez l'écran et le son d'un iPhone ou iPad sur n'importe quel PC Windows 10/11 (x64), depuis une clé USB,
**sans rien installer** : ni sur le PC, ni sur l'iPhone, ni Bonjour/iTunes.

![ZolKaAirPlay avec un iPhone connecté](docs/connecte.png)

- Recopie d'écran jusqu'en 4K / 60 i/s et audio
- Code PIN demandé aux nouveaux appareils
- Diagnostic réseau intégré (pare-feu, VPN, Wi-Fi invité, isolation des clients)
- 100 % portable : réglages, cache et journaux restent sur la clé

## 1. Architecture de la clé USB

```
ZolKaAirPlay\
├─ ZolKaAirPlay.exe          Lanceur C# .NET 8 autonome (runtime .NET embarqué, manifeste UAC admin)
├─ settings.json                Configuration portable (créée au 1er lancement)
├─ LISEZMOI.txt
├─ runtime\                     Préfixe MinGW UCRT64 relocalisable (moteur)
│  ├─ bin\
│  │  ├─ uxplay.exe             Moteur AirPlay (UxPlay 1.74, mDNS intégré)
│  │  ├─ gst-inspect-1.0.exe    Outil de diagnostic GStreamer
│  │  └─ *.dll                  GStreamer, GLib, FFmpeg, OpenSSL, libplist... (résolues par ntldd)
│  ├─ lib\gstreamer-1.0\*.dll   Plugins GStreamer (base, good, bad, libav : d3d11/d3d12, wasapi, h264/h265...)
│  ├─ libexec\gstreamer-1.0\gst-plugin-scanner.exe
│  └─ licenses\                 Licence UxPlay (GPLv3) + provenance des sources
├─ data\                        Écrit à l'exécution : cache GStreamer, HOME factice d'UxPlay
└─ logs\launcher.log            Journal (rotation à 5 Mo)
```

Rien n'est écrit dans le registre ni dans `AppData` : le lanceur redirige `GST_REGISTRY`, `HOME`,
`XDG_*`, `UXPLAYRC` vers `data\`. Seules modifications système : les 2 règles de pare-feu
`ZolKaAirPlay-*` (supprimées à la fermeture par défaut).

## 2. Choix technologiques

| Élément | Choix | Pourquoi |
|---|---|---|
| Protocole AirPlay (FairPlay, RTSP, RTP, NTP) | **UxPlay 1.74** ([FDH2/UxPlay](https://github.com/FDH2/UxPlay), commit `05b0275`) | Implémentation éprouvée, maintenue, compatible iOS récents. Aucun code crypto réécrit. |
| Découverte mDNS / DNS-SD | **Répondeur mDNS intégré d'UxPlay ≥ 1.74** (`lib/mdnsd`, défaut sous Windows) | Supprime la dépendance au service Apple Bonjour. Socket en `SO_REUSEADDR` : cohabite avec le mDNS de Windows et un Bonjour éventuel. |
| Décodage / rendu | **GStreamer 1.28** (paquets MSYS2 UCRT64) | Moteur natif d'UxPlay ; sorties `d3d11videosink` / `d3d12videosink`, `wasapisink`. |
| Lanceur | **C# .NET 8 WinForms, self-contained, single-file** | Un seul `.exe` sans runtime à installer ; `NotifyIcon` natif pour la zone de notification ; P/Invoke direct pour Job Object et Ctrl+C ; aucune dépendance NuGet. (WPF n'a pas d'icône de notification native ; Go + WebView2 dépendrait du runtime WebView2.) |
| Compilation du moteur | **MSYS2 privé** téléchargé dans `build\` | Chaîne officiellement supportée par UxPlay sous Windows ; n'altère pas un MSYS2 existant. |

Points délicats traités :
- `-DNO_MARCH_NATIVE=ON` : sinon UxPlay est compilé pour le CPU du PC de build et plante (instruction illégale) sur d'autres PC.
- Patch `setvbuf(stdout, _IONBF)` : sans lui, la sortie d'UxPlay redirigée vers le lanceur est tamponnée par blocs de 4 Ko et le journal n'apparaît pas en temps réel.
- Arrêt propre par **Ctrl+C** (AttachConsole + GenerateConsoleCtrlEvent) → UxPlay envoie ses annonces mDNS « goodbye » ; kill en secours.
- **Job Object** `KILL_ON_JOB_CLOSE` : si le lanceur est tué, UxPlay meurt aussi (pas de processus fantôme bloquant la clé).

## 3. Construire le dossier

Prérequis sur le PC de build : Windows 10/11 x64, Internet, ~4 Go libres. Le SDK .NET 8 est utilisé
s'il est présent, sinon installé localement dans `build\dotnet`.

```powershell
powershell -ExecutionPolicy Bypass -File .\build_usb.ps1
```

Résultat : `dist\ZolKaAirPlay\` à copier à la racine de la clé. Options :
`-SkipEngine` (lanceur seul), `-SkipLauncher` (moteur seul), `-Clean`, `-UxPlayRef <commit>`.

Compiler uniquement le lanceur (une commande) :

```powershell
dotnet publish src\ZolKaAirPlay\ZolKaAirPlay.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o dist\ZolKaAirPlay
```

## 4. Utilisation

1. `ZolKaAirPlay.exe` → accepter l'UAC.
2. Nom, résolution (720p/1080p/1440p/4K), 30/60 i/s, faible latence → **Démarrer**.
3. iPhone : Centre de contrôle → Recopie de l'écran → le nom choisi, puis saisir le code PIN affiché dans la fenêtre (première connexion seulement).

Options UxPlay générées : `-n <nom> -nh -s WxH@fps -fps N -vs <sink> -as <sink> [-vsync no] [-fs] [-nohold] [-d] [-pin NNNN -reg trusted-devices.txt]`
+ `ExtraArgs` libre dans `settings.json`.

![Options avancées](docs/avance.png)

### Code PIN
Activé par défaut, avec un code aléatoire généré au premier lancement. Les appareils acceptés sont enregistrés dans
`data\trusted-devices.txt` et n'ont plus à le saisir ; changer le code ne les révoque pas, **Oublier les appareils** si.
L'option `-reg` d'UxPlay est toujours passée avec `-pin` : sans elle, un appareil qui saute l'étape du code est accepté.
Le code est stocké en clair dans `settings.json` : il protège contre les voisins de Wi-Fi, pas contre quelqu'un qui a la clé.

### Diagnostic intégré
- Interfaces actives, VPN/cartes virtuelles, APIPA, plusieurs passerelles.
- SSID Wi-Fi (alerte réseau « invité »), ping de la passerelle.
- Profil réseau Public/Privé.
- Règles de pare-feu **bloquantes** visant `uxplay.exe` (proposées à la suppression).
- **Écoute mDNS passive** (90 s après démarrage, 45 s sur demande) : aucun paquet multicast reçu
  d'un autre appareil ⇒ isolation AP / réseau invité ; requête `_airplay._tcp` reçue ⇒ l'iPhone voit le réseau.

### Pare-feu
Règles entrantes, tous profils : `ZolKaAirPlay-UxPlay` (programme `runtime\bin\uxplay.exe`, TCP+UDP,
UxPlay utilisant des ports dynamiques) et `ZolKaAirPlay-mDNS-UDP5353`. Recréées à chaque démarrage
(la lettre de lecteur de la clé peut changer), supprimées à la fermeture si l'option est cochée.

## 5. Tests

```powershell
dotnet test tests\ZolKaAirPlay.Tests
```

Les tests utilisent un faux moteur : ni réseau, ni pare-feu, ni droits administrateur. Ils sont lancés à chaque push
par GitHub Actions. Pour régénérer les captures : définir `ZOLKA_SCREENSHOTS` sur un dossier existant.

## Licence
[GPL-3.0](LICENSE), comme UxPlay. Si vous redistribuez la clé, joignez `runtime\licenses\` (fait automatiquement).

AirPlay, iPhone et iPad sont des marques d'Apple Inc. Ce projet n'est pas affilié à Apple.
