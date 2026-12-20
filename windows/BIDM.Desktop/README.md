# BDM — Boitier Download Manager — prototype Windows natif

Projet WinUI 3/XAML ciblant Windows 10/11. `MainWindow` consomme `IDownloadService`; `Aria2DownloadService` est l’implémentation par défaut et pilote aria2 via son processus supervisé et son RPC loopback authentifié. Le moteur expose les transferts HTTP(S), FTP/SFTP, magnet, torrent et Metalink, ainsi que pause/reprise, réordonnancement, suppression, limites de débit et simultanéité. `DemoDownloadService` reste disponible pour les tests visuels injectés, mais n’est plus le service par défaut.

Le workflow Windows compile et publie BDM, l’hôte Native Messaging, les extensions Chrome/Edge/Firefox et un runtime aria2 épinglé par version et SHA-256. Il vérifie les capacités d’aria2 et exécute des transferts réels HTTP, FTP, SFTP, Metalink, torrent par web seed et BitTorrent pair-à-pair avec tracker et pair contrôlés. Un torrent multi-fichiers de test vérifie également la sélection aria2 d’un seul fichier, son contenu exact et l’absence du contenu de l’autre fichier. Les options BitTorrent exposées dans l’interface règlent le nombre maximal de pairs et le ratio d’arrêt du partage.

Le workflow lance Chrome for Testing et Edge réels avec l’extension décompressée, enregistre temporairement l’hôte Native Messaging, démarre la vraie fenêtre WinUI BDM dans un dossier isolé, puis envoie un lien navigateur jusqu’à aria2. Le test Chrome a réussi dans le run [50674806091](https://github.com/Boitier13/BIDM/actions/runs/50674806091) et le transfert Edge ainsi que la validation visuelle dans le run [50668392555](https://github.com/Boitier13/BIDM/actions/runs/50668392555). Les profils navigateur et les inscriptions temporaires sont supprimés/restaurés après les tests; cela ne constitue pas encore une installation utilisateur permanente/signée. Firefox est validé par le bridge Native Messaging empaqueté, mais son extension XPI réelle/signée n’est pas encore installée dans un navigateur de test.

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

Le workflow `.github/workflows/windows-bdm.yml` exécute la compilation, vérifie les extensions et les capacités aria2, crée le paquet, puis lance les contrôles fonctionnels. Les transferts locaux couvrent HTTP, FTP, SFTP, Metalink, torrent web-seed et torrent pair-à-pair avec tracker contrôlé; les fichiers téléchargés sont vérifiés. Le scénario torrent multi-fichiers sélectionne le deuxième fichier via `select-file` et contrôle son contenu ainsi que le fichier non sélectionné. Le parcours UIA ouvre également un vrai fichier torrent local dans la fenêtre WinUI, vérifie que les deux fichiers sont sélectionnés par défaut, en décoche un, contrôle le résumé mis à jour, puis annule l’import; les captures du dialogue sont publiées avec les artefacts du workflow. Les tests vérifient aussi pause/reprise, retrait et effacement de l’historique. Les tests de navigateur lancent Chrome for Testing et Edge avec des profils isolés et leurs extensions, transmettent une URL HTTP locale par Native Messaging à la vraie fenêtre BDM, puis contrôlent le transfert. Un test séparé conserve le répondant simulé pour isoler le protocole du named pipe.

Pour lancer seulement les contrôles cœur et aria2 avec un runtime local :

```powershell
dotnet run --project windows/BIDM.FunctionalChecks/BIDM.FunctionalChecks.csproj --configuration Release --runtime win-x64 -- --aria2-path C:\chemin\aria2\aria2c.exe
```

## Lancement interactif sur Windows

```powershell
dotnet run --project windows/BIDM.Desktop/BIDM.Desktop.csproj -r win-x64
```

Le contrôle fonctionnel régulier démarre maintenant la vraie fenêtre WinUI et le véritable Edge avec l’extension décompressée, puis vérifie le transfert jusqu’au fichier dans le dossier configuré. Le diagnostic optionnel (workflow dispatch `live_desktop_smoke` ou commit contenant `[live-winui]`) ajoute un scénario séparé qui exerce le worker d’extension avec une API simulée. Les anciens échecs WinUI des runs [50610839166](https://github.com/Boitier13/BIDM/actions/runs/50610839166) et [50611170713](https://github.com/Boitier13/BIDM/actions/runs/50611170713) sont historiques; le dernier run réussi valide le lancement et le transfert via Edge réel et BDM vivant.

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

1. Compléter la validation visuelle WinUI des dialogues Torrent, notamment la sélection de fichiers, les états vides et les erreurs.
2. Installer et tester une vraie extension Firefox (XPI signé) avec Native Messaging; le bridge empaqueté seul ne valide pas encore l’expérience Firefox réelle.
3. Définir les identifiants de production et transformer l’inscription temporaire du Native Messaging en installation permanente.
4. Créer et tester un installateur Windows signé; le workflow ne publie pour l’instant qu’une archive non installable.
