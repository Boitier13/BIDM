# Extension BDM — Chrome, Edge, Firefox (prototype de l’étape 2)

Une base WebExtension partagée fournit :

- envoi explicite de la page par le bouton de l’extension ;
- envoi d’un lien par le menu contextuel ;
- préférence d’interception automatique **désactivée par défaut**, permission `downloads` demandée seulement lors de son activation, liste d’extensions et domaines exclus ;
- interception « fail-open » : si BDM ou l’hôte natif ne répond pas, le téléchargement d’origine du navigateur n’est pas annulé ;
- filtres de schémas avant transmission : HTTP, HTTPS, FTP, SFTP et magnet.

## Préparer les extensions non empaquetées

Avec Node.js :

```sh
node browser-extension/build.mjs
# contrôle syntaxique + construction + validation des trois manifests
cd browser-extension && npm run check
```

Le script prépare `packages/chrome`, `packages/edge` et `packages/firefox`. Ces dossiers de sortie sont ignorés par Git.

- Chrome : ouvrir `chrome://extensions`, activer le mode développeur et charger `packages/chrome`.
- Edge : ouvrir `edge://extensions`, activer le mode développeur et charger `packages/edge`.
- Firefox : ouvrir `about:debugging#/runtime/this-firefox` et charger temporairement `packages/firefox/manifest.json`.

## Hôte Windows préparatoire

`windows/BIDM.BrowserHost` lit le framing Native Messaging, valide les requêtes et relaie vers le canal nommé par utilisateur `BDM.BrowserBridge.v1`. `windows/BIDM.Desktop/BrowserMessageServer.cs` applique une seconde validation et transmet les liens au service aria2 de BDM. L’hôte peut lancer l’application si nécessaire. Le canal est limité à l’identité Windows courante ; les demandes sont rejetées si le moteur ne répond pas.

Sur Windows, `windows/package-bdm.ps1` publie BDM, l’hôte autonome et les trois extensions, à condition de lui fournir un build aria2 x64 vérifié (`-Aria2RuntimeDirectory`, contenant `aria2c.exe` et ses DLL). Depuis le dossier `app` publié, enregistrez le pont par utilisateur :

```powershell
.\Install-BDM-BrowserHost.ps1
```

Cette première exécution copie l’application dans `%LOCALAPPDATA%\Programs\BDM` et enregistre Firefox. Chargez ensuite les extensions Chrome/Edge depuis leurs dossiers définitifs sous `extensions`, récupérez leurs identifiants dans les pages d’extensions, puis exécutez depuis le dossier installé :

```powershell
.\Install-BDM-BrowserHost.ps1 -ChromeExtensionId <ID_CHROME> -EdgeExtensionId <ID_EDGE>
```

Ces identifiants limitent `allowed_origins` aux extensions concernées. Firefox déclare l’identifiant `bdm@boitier13`, mais son chargement temporaire de développement et l’installation permanente nécessitent encore une validation et un paquet signé. Quittez puis relancez les navigateurs après l’enregistrement. `Uninstall-BDM-BrowserHost.ps1` retire les clés et manifests Native Messaging sans supprimer l’application.

**Limites et validation requise :** le pont et le service aria2 sont raccordés dans le code, mais pas encore compilés/exécutés sur Windows ni testés dans un navigateur. Sans un runtime aria2 validé, BDM refuse la demande et l’extension laisse le téléchargement navigateur inchangé. Firefox utilise encore une extension temporaire de développement ; un paquet signé et son installation permanente restent à faire. L’interception automatique reste désactivée par défaut ; son comportement fail-open n’a pas été testé dans les navigateurs.

Aucun mot de passe de navigateur n’est lu. La permission optionnelle `downloads` n’est pas demandée pour le seul envoi explicite.
