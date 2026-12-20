# BDM — Boitier Download Manager — prototype Windows natif

Projet WinUI 3/XAML ciblant Windows 10/11. `MainWindow` consomme `IDownloadService`; `Aria2DownloadService` est l’implémentation par défaut et pilote aria2 via son processus supervisé et son RPC loopback authentifié. Le moteur expose les transferts HTTP(S), FTP/SFTP, magnet, torrent et Metalink, ainsi que pause/reprise, réordonnancement, suppression, limites de débit et simultanéité. `DemoDownloadService` reste disponible pour les tests visuels injectés, mais n’est plus le service par défaut.

Le workflow Windows compile et publie BDM, l’hôte Native Messaging, les extensions Chrome/Edge/Firefox et un runtime aria2 épinglé par version et SHA-256. Il vérifie les capacités annoncées par aria2 (HTTPS, BitTorrent, Metalink et SFTP), exécute des transferts aria2 réels HTTP, FTP, Metalink et un torrent mono-fichier avec web seed HTTP, en vérifiant les octets/digest, puis contrôle le paquet : le worker Edge produit une trame Native Messaging, l’hôte Windows la relaie au named pipe BDM et le test vérifie l’acquittement. Le worker utilise une API d’extension simulée et le named pipe reçoit une réponse de test : l’application WinUI n’est pas démarrée par ce contrôle, et aucun navigateur réel n’est lancé. **Le démarrage interactif de WinUI, le chargement dans Edge/Chrome et les transferts SFTP et BitTorrent pair-à-pair (au-delà du web seed HTTP) restent à valider.**

Le workflow publie aussi l’archive non installable `BDM-win-x64-unpackaged` comme artefact de CI. Il ne s’agit pas d’un installateur signé. Le runtime aria2 n’est pas inclus au dépôt : `package-bdm.ps1` exige un dossier `-Aria2RuntimeDirectory` contenant `aria2c.exe` et ses DLL; sans moteur dans `app\aria2`, BDM affiche le moteur indisponible et refuse les demandes navigateur.

La session aria2 est sauvegardée dans `%LOCALAPPDATA%\BDM\session\aria2.session`; les préférences non secrètes restent dans `%LOCALAPPDATA%\BDM\config\settings.json`. L’ancien instantané de démonstration `ui-session.json` n’est pas la source de vérité du service aria2. Les secrets RPC sont temporaires et absents du fichier de préférences.

## Prérequis de développement

- Windows 10/11 x64.
- .NET 8 SDK et Visual Studio avec les outils de développement WinUI / Windows App SDK.
- Node.js 22 ou ultérieur pour construire et vérifier les extensions navigateur.
- La restauration NuGet doit pouvoir accéder à `Microsoft.WindowsAppSDK`.

## Compilation et contrôles sur Windows

Avec le SDK .NET 8 et une machine Windows 10/11 x64 :

```powershell
.\windows\verify-bidm.ps1 -Configuration Release
```

Le workflow `.github/workflows/windows-bdm.yml` exécute la compilation, vérifie les extensions et les capacités du runtime aria2, crée le paquet, puis lance les contrôles fonctionnels. Les contrôles aria2 réels utilisent le `aria2c.exe` copié dans le paquet pour les transferts HTTP et FTP locaux, un Metalink avec digest SHA-256, et un `.torrent` d’un seul fichier distribué par web seed HTTP. Ils vérifient aussi pause/reprise HTTP, suppression d’un transfert en pause et effacement de l’historique. Un autre contrôle exerce le worker Edge et l’hôte Native Messaging jusqu’au named pipe BDM, avec un répondant de test. L’API navigateur y est simulée : aucun navigateur Edge/Chrome n’est lancé et ce contrôle ne démarre pas la fenêtre WinUI.

Pour lancer seulement les contrôles cœur et aria2 avec un runtime local :

```powershell
dotnet run --project windows/BIDM.FunctionalChecks/BIDM.FunctionalChecks.csproj --configuration Release --runtime win-x64 -- --aria2-path C:\chemin\aria2\aria2c.exe
```

## Lancement interactif sur Windows

```powershell
dotnet run --project windows/BIDM.Desktop/BIDM.Desktop.csproj -r win-x64
```

Le contrôle fonctionnel régulier ne démarre pas WinUI. Un diagnostic optionnel (workflow dispatch `live_desktop_smoke` ou commit contenant `[live-winui]`) démarre directement `BDM.exe`, puis exerce le relais navigateur simulé. Aux runs [50610839166](https://github.com/Boitier13/BIDM/actions/runs/50610839166) et [50611170713](https://github.com/Boitier13/BIDM/actions/runs/50611170713), la compilation, le packaging et les contrôles fonctionnels réguliers ont réussi, mais le processus WinUI s’est terminé avant d’écrire le journal géré ou d’ouvrir le named pipe : code `0xC000027B` (`STATUS_STOWED_EXCEPTION`). Le second diagnostic a aussi recherché des événements Windows pertinents sans en trouver. Le diagnostic est toléré par le workflow et ne constitue donc pas une validation réussie; la cause reste à déterminer. Pour tester le lancement et le transfert via l’application, exécuter depuis une session Windows interactive (le worker reste piloté par une API simulée, pas par Edge lui-même) :

```powershell
dotnet run --project windows/BIDM.FunctionalChecks/BIDM.FunctionalChecks.csproj --configuration Release --runtime win-x64 -- `
  --aria2-path C:\build\aria2\aria2c.exe `
  --desktop-path C:\bdm\app\BDM.exe `
  --browser-host-path C:\bdm\app\native-host\BDM.BrowserHost.exe `
  --edge-background-path C:\bdm\app\extensions\edge\background.js `
  --extension-harness-path browser-extension\test-native-flow.mjs `
  --test-live-desktop
```

## Extension et hôte natif Windows

`BrowserMessageServer` démarre après l’initialisation de l’application; le named pipe versionné est limité à l’utilisateur Windows courant. `windows/BIDM.BrowserHost` implémente le framing Native Messaging et relaie les liens vers BDM. Les scripts `windows/package-bdm.ps1`, `Install-BDM-BrowserHost.ps1` et `Uninstall-BDM-BrowserHost.ps1` produisent et enregistrent une installation de développement par utilisateur.

Les extensions Chrome/Edge nécessitent leurs vrais identifiants pour l’enregistrement Native Messaging. Firefox utilise l’identifiant de module déclaré dans l’extension, mais il n’y a pas encore d’extension XPI signée. Le CI couvre des transferts HTTP, FTP, Metalink et torrent par web seed; les connexions SFTP et le trafic BitTorrent pair-à-pair restent sans test de transfert dédié.

Exemple de publication après avoir fourni un build aria2 x64 vérifié :

```powershell
.\windows\package-bdm.ps1 -Configuration Release -Aria2RuntimeDirectory C:\build\aria2\bin
```

## Étapes restantes

1. Charger et tester l’extension dans un vrai Edge/Chrome, avec les permissions Native Messaging et les identifiants définitifs.
2. Vérifier visuellement les parcours WinUI et l’arrêt/rechargement de session.
3. Tester SFTP et le BitTorrent pair-à-pair avec un serveur SSH et des pairs contrôlés (les tests web seed ne valident pas le trafic pair-à-pair).
4. Compléter l’extension Firefox signée et créer/tester un installateur Windows signé.
