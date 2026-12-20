# BDM — Boitier Download Manager — prototype Windows natif

Projet WinUI 3/XAML ciblant Windows 10/11. `MainWindow` consomme `IDownloadService`; `Aria2DownloadService` est maintenant l’implémentation par défaut et traduit les commandes/snapshots vers le processus aria2 supervisé et son RPC loopback authentifié. L’ajout HTTP(S), FTP/SFTP, magnet, fichiers `.torrent`, Metalink, pause/reprise, réordonnancement, suppression, limites de débit et simultanéité ont un chemin d’exécution vers aria2. `DemoDownloadService` reste disponible pour les tests visuels injectés, mais n’est plus le service par défaut.

L’application et l’hôte navigateur compilent sur le runner Windows. Le workflow exécute aussi des contrôles fonctionnels du stockage des préférences, des options de téléchargement, du client JSON-RPC contre un faux serveur local et du pont Named Pipe. **Ces contrôles ne remplacent pas un test avec aria2 réel ni le lancement interactif de WinUI.** Le binaire Windows aria2 et ses DLL doivent encore être fournis dans `aria2/` à côté de `BDM.exe`; sans eux l’application indique le moteur indisponible et n’accepte pas les demandes du navigateur. aria2 interprète les fichiers torrent/Metalink et gère la reprise selon les protocoles activés dans son build. Les capacités du binaire fourni restent à vérifier.

La session aria2 est sauvegardée dans `%LOCALAPPDATA%\BDM\session\aria2.session`; les préférences non secrètes restent dans `%LOCALAPPDATA%\BDM\config\settings.json`. L’ancien instantané de démonstration `ui-session.json` n’est pas la source de vérité du service aria2. Les secrets RPC sont temporaires et absents du fichier de préférences.

## Prérequis de développement

- Windows 10/11 x64.
- .NET 8 SDK et Visual Studio avec les outils de développement WinUI / Windows App SDK.
- La restauration NuGet doit pouvoir accéder à `Microsoft.WindowsAppSDK`.

## Validation de compilation sur Windows

Avec le SDK .NET 8 et une machine Windows 10/11 x64 :

```powershell
.\windows\verify-bidm.ps1 -Configuration Release
```

Le workflow `.github/workflows/windows-bdm.yml` exécute la même restauration et compilation sur `windows-latest`, puis lance les contrôles du cœur applicatif :

```powershell
dotnet run --project windows/BIDM.FunctionalChecks/BIDM.FunctionalChecks.csproj --configuration Release
```

Ils valident les contrats locaux simulés, pas le lancement interactif ni les transferts avec un vrai moteur aria2.

## Lancement interactif sur Windows

```powershell
dotnet run --project windows/BIDM.Desktop/BIDM.Desktop.csproj -r win-x64
```

La compilation et l’exécution de WinUI 3 sont spécifiques à Windows ; elles ne peuvent pas être vérifiées depuis le conteneur Linux utilisé ici.

## Extension et hôte natif Windows (préparatoire, non validé)

`BrowserMessageServer` démarre après l’initialisation du moteur. Le named pipe versionné est limité à l’utilisateur Windows courant ; les liens navigateur sont transmis à `Aria2DownloadService`, et restent refusés si aria2 n’est pas prêt. `windows/BIDM.BrowserHost` implémente le framing Native Messaging. Les scripts `windows/package-bdm.ps1`, `Install-BDM-BrowserHost.ps1` et `Uninstall-BDM-BrowserHost.ps1` préparent une installation de développement par utilisateur.

Le pont, le service aria2 et les options RPC ne sont pas encore compilés ni testés sur Windows. `package-bdm.ps1` exige un dossier `-Aria2RuntimeDirectory` contenant `aria2c.exe` et ses DLL. Les extensions Chrome/Edge nécessitent leurs vrais identifiants ; Firefox n’a pas encore d’extension XPI signée. Il faut tester l’envoi navigateur, les transferts et les formats avec un build aria2 dont les capacités sont vérifiées.

Exemple de publication après avoir fourni un build aria2 x64 contrôlé :

```powershell
.\windows\package-bdm.ps1 -Configuration Release -Aria2RuntimeDirectory C:\build\aria2\bin
```

## Étapes suivantes

1. Compiler BDM et l’hôte avec `windows/verify-bidm.ps1`, puis corriger les éventuelles erreurs de compilation WinUI/C#.
2. Publier avec un build aria2 Windows vérifié, installer le pont, et tester dans Chrome, Edge et Firefox.
3. Valider HTTP(S), FTP, SFTP, BitTorrent, Metalink, options de tâche, reprise, arrêt propre et rechargement de session sur Windows.
4. Compléter le paquet Firefox signé et créer/tester un installateur Windows complet.
5. Ne déclarer l’étape terminée qu’après ces tests de bout en bout.
