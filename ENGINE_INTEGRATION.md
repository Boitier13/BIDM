# BDM — conception de l’intégration aria2

> Ce document décrit l’intégration prévue et son statut. `Aria2DownloadService`, le superviseur et le client RPC sont maintenant raccordés dans le code, mais leur compilation et leur exécution avec un build aria2 de Windows restent à valider ; ne pas interpréter le code présent comme un transfert déjà testé.

## 1. Décision d’architecture

- **Ne pas modifier le moteur aria2 pour y déplacer la logique UI.** Construire et embarquer `aria2c.exe` comme moteur séparé, avec les fonctionnalités BitTorrent, Metalink, FTP, SFTP et HTTP(S) activées.
- La fenêtre WinUI parle à une couche applicative BDM (`IDownloadService`) ; elle ne construit pas de requêtes JSON-RPC et ne connaît ni les GID ni les champs de réponse aria2.
- `Aria2DownloadService` traduit commandes, options et snapshots entre le modèle UI BDM et l’API aria2. Son code est présent dans `windows/BIDM.Desktop/Aria2DownloadService.cs` et c’est le service par défaut, mais il reste à le valider sur un moteur Windows contrôlé.
- `Aria2ProcessHost` est l’unique propriétaire du processus et de sa configuration de session. Il démarre, surveille, arrête proprement et redémarre le moteur.
- Les pages WinUI consomment un modèle stable : tâche, état, progression, source, destination, message d’erreur et commandes autorisées. Un faux service de démonstration reste disponible pour les tests visuels sans réseau.

```text
Pages WinUI
    │ IDownloadService
    ▼
Aria2DownloadService ───── Aria2RpcClient (HTTP JSON-RPC; WebSocket à venir)
    │                                      │ loopback seulement
    │                                      ▼
    └────────────────────────────── Aria2ProcessHost ── aria2c.exe

BDM Settings / Session Store ── %LOCALAPPDATA%\BDM\
Extension Web ── hôte/canal local préparatoire, non validé ── interface BDM (pas RPC aria2 directe)
```

## 2. Responsabilités à séparer

### `IDownloadService`

Commandes attendues par l’interface :

- `GetSnapshotAsync()` : état global, tâches actives, file d’attente et résultats retenus ;
- `AddUriAsync(uri, options)` et ajout de plusieurs URI comme tâches distinctes ;
- `AddTorrentAsync(bytes, selectedFiles, options)` ;
- `AddMetalinkAsync(bytes, options)` ;
- `PauseAsync(gid)`, `ResumeAsync(gid)`, `PauseAllAsync()` ;
- `RemoveAsync(gid)` (retire le résultat/la tâche, sans effacer automatiquement le fichier local) ;
- `RetryAsync(gid)` lorsque le résultat est réessayable ;
- `MoveInQueueAsync(gid, newIndex)` ;
- `SetGlobalOptionsAsync(options)` et `SetDownloadOptionsAsync(gid, options)` ;
- événements BDM pour snapshot modifié, moteur indisponible, erreur et fin de téléchargement.

Les données de l’interface ne doivent pas devenir des alias des réponses JSON brutes. Le service transforme les valeurs de vitesse/tailles (chaînes numériques côté aria2), filtre les champs absents et produit un message utilisateur français sans jeter le message technique utile.

### `Aria2ProcessHost`

- **Implémentation préliminaire dans `windows/BIDM.Desktop/Aria2ProcessHost.cs`, maintenant appelée par le service par défaut mais non compilée ni validée sur Windows.** Le binaire `aria2c.exe` et ses DLL doivent être fournis dans `aria2/` ; le démarrage échoue explicitement s’ils manquent.
- Le code génère un secret aléatoire par démarrage, le garde dans un fichier de configuration temporaire sous `%LOCALAPPDATA%\BDM\runtime`, puis tente de supprimer ce fichier à l’arrêt. Les permissions héritées du profil Windows doivent être vérifiées dans le paquet installé.
- Prend un verrou exclusif de profil, écoute RPC sur loopback uniquement, réserve un port éphémère, draine sans conserver stdout/stderr et attend une réponse `getVersion` avec délai borné.
- Démarrer le processus sans shell, dans le dossier moteur de BDM, sans dépendre du dossier courant.
- Attendre une réponse RPC valide à `aria2.getVersion` avec délai borné avant d’afficher « Prêt ».
- Surveiller la sortie et le code de sortie du processus ; exposer l’état de connexion au futur service et préserver la session restaurable. Le prototype actuel vide les flux de sortie sans les journaliser et ne publie pas encore d’événement UI.
- À la fermeture complète : arrêter l’ajout de nouvelles tâches, appeler `aria2.saveSession`, attendre la réponse, demander un arrêt propre, puis terminer le processus si nécessaire avec délai borné.
- Ne pas arrêter le moteur si l’utilisateur a choisi explicitement de continuer dans la zone de notification.
- Ne pas lancer deux moteurs BDM en concurrence pour la même session sans verrou de profil.

### `Aria2RpcClient`

- **Client HTTP implémenté dans `windows/BIDM.Desktop/Aria2RpcClient.cs` et utilisé par `Aria2DownloadService`, sans test réel contre aria2.** Couverture actuelle : `getVersion`, listes active/waiting/stopped, ajout URI/torrent/Metalink, pause/reprise, suppression, changement de position/options globales/par tâche et `saveSession`. Le WebSocket reste à faire.
- Transport limité à `127.0.0.1`, secret dans le paramètre `token:` du JSON-RPC (pas dans l’URL), proxy/cookies/redirections désactivés, tailles de réponses bornées, options de tâche sur liste blanche et corps/messages d’erreur jamais journalisés. Les fichiers torrent/Metalink sont limités à 16 Mio côté client; leur Base64 peut atteindre 22 369 624 octets pour un document de 16 Mio. La configuration du processus fixe `rpc-max-request-size=24M` (24 Mio, 25 165 824 octets), laissant environ 2,67 Mio pour l’enveloppe JSON/options. Cette marge et la prise en charge de l’option par le runtime aria2 embarqué restent à confirmer sur Windows.
- JSON-RPC 2.0 sur HTTP pour les commandes et snapshots ; batch/multicall quand plusieurs lectures indépendantes peuvent être regroupées.
- WebSocket pour les notifications `aria2.onDownloadStart`, `onDownloadPause`, `onDownloadStop`, `onDownloadComplete` et `onDownloadError`.
- Après reconnexion WebSocket ou réponse manquante, demander un nouveau snapshot complet ; une notification n’est pas un journal durable.
- Les changements de progression sont rafraîchis à intervalle réglable pendant qu’il y a des tâches actives ; l’intervalle est suspendu lorsque l’application est au repos.
- Un seul propriétaire du client et de sa connexion ; les appels concurrents sont corrélés par `id`, temporisés et annulables à la fermeture.

## 3. Table de correspondance des opérations aria2

| Fonction BDM | Méthodes aria2 | Notes d’intégration |
|---|---|---|
| Ajouter un lien | `aria2.addUri` | Un URI par tâche par défaut. Des miroirs ne sont groupés qu’à la demande explicite. |
| Ajouter torrent/magnet | `aria2.addTorrent` ou `aria2.addUri` pour magnet | Le corps `.torrent` est transmis en Base64 via JSON-RPC ; vérifier la réponse et le GID. |
| Ajouter Metalink | `aria2.addMetalink` | Le contenu Metalink est transmis comme données du document ; afficher les métadonnées réellement retournées. |
| Lire les actifs | `aria2.tellActive` | Demander seulement les champs affichés et les champs nécessaires aux détails. |
| Lire l’attente | `aria2.tellWaiting(offset,num,keys)` | La file d’attente UI est reconstruite à partir de l’ordre moteur, pauses comprises. |
| Lire les résultats | `aria2.tellStopped(offset,num,keys)` | Respecter la rétention configurée ; distinguer « terminé », « erreur » et « supprimé ». |
| Pause/reprise | `aria2.pause`, `aria2.unpause`, `pauseAll`, `unpauseAll` | Les états transitoires de l’UI ne deviennent définitifs qu’après confirmation ou nouveau snapshot. |
| Réordonner | `aria2.changePosition` | Mettre à jour l’ordre visuel après l’accusé de réception, ou restaurer l’ordre après erreur. |
| Détails/options | `aria2.tellStatus`, `getOption`, `changeOption` | Les options exposées dans l’interface restent une sélection maîtrisée. |
| Statut global | `aria2.getGlobalStat` | Débit global, nombres actif/en attente/terminé ; ne pas calculer les compteurs à partir d’une page tronquée. |
| Sauvegarder | `aria2.saveSession` | À la fermeture propre et après les changements critiques de file. |

## 4. Sécurité locale

1. Écoute RPC strictement sur loopback (`--rpc-listen-all=false`) ; aucun accès LAN par défaut.
2. Secret RPC cryptographiquement aléatoire, créé pour le profil local et protégé par les ACL de l’utilisateur Windows.
3. Ne pas activer `--rpc-allow-origin-all`. Le navigateur ne se connecte pas directement au RPC aria2 ; l’extension passe par le canal local BDM, avec permissions d’origine minimales.
4. Le secret ne passe pas en argument de processus : `Aria2ProcessHost` l’écrit dans un fichier de configuration temporaire sous le profil BDM, puis tente de le supprimer après arrêt. Les ACL Windows héritées doivent encore être vérifiées dans une publication réelle.
5. Choisir un port local disponible, le vérifier depuis l’application et confirmer l’identité du moteur par secret/session ; ne jamais envoyer de jeton dans une URL ou dans les logs.
6. Redacter credentials, query strings sensibles, cookies, en-têtes Authorization et secret RPC dans les journaux et diagnostics.
7. Limiter la taille des requêtes et appliquer des délais ; rejeter les réponses RPC mal formées sans supprimer la file sauvegardée.

## 5. Persistance et reprise

Emplacement de base : `%LOCALAPPDATA%\BDM\`. Le stockage versionné des préférences non secrètes est implémenté dans `windows/BIDM.Desktop/SettingsStore.cs`. `DownloadSessionStore.cs` demeure réservé au service de démonstration : ses seules métadonnées UI ne permettent pas de reprendre des octets téléchargés. `Aria2ProcessHost` configure `session\aria2.session` comme entrée et sortie de session, demande une sauvegarde périodique et `Aria2DownloadService` appelle `aria2.saveSession` après les commandes critiques et à la fermeture. Cette persistance aria2 est codée mais pas encore testée au redémarrage Windows. Sous-dossiers :

- `config\settings.json` : préférences non secrètes, versionnées et migrables ;
- `session\ui-session.json` : instantané de démo seulement ;
- `session\aria2.session` : liste de session aria2, maintenant configurée par le superviseur mais à valider ;
- `logs\` : emplacement prévu, journaux expurgés non encore implémentés ;
- `runtime\` : configuration RPC temporaire et verrou de profil.

Les fichiers de contrôle `.aria2` restent gérés par aria2 à côté des fichiers partiels ; BDM ne les déplace ni ne les supprime. Une session sauvegardée ne garantit pas qu’un serveur accepte la reprise : aria2 reste l’autorité sur les tâches et les tailles reçues. Le GID est le lien d’exécution courant ; au démarrage BDM recharge le snapshot aria2, sans persister ni supposer que les GID de l’ancienne exécution restent valides. Les options par tâche ne sont pas encore relues par `getOption` après redémarrage.

Les préférences BDM utilisent un remplacement atomique. Les tests doivent confirmer la restauration aria2 et les limites de reprise avant toute promesse utilisateur.

## 6. Erreurs et états de liaison

- **Démarrage** : `Initialisation` → `Connexion au moteur` → `Prêt`; toute attente est limitée et expliquée.
- **Perte RPC** : garder les dernières informations avec étiquette « Données non actualisées », désactiver les actions moteur et tenter une reconnexion temporisée.
- **Erreur par tâche** : garder le GID, le code/message aria2, le fichier partiel et la commande suivante possible ; ne pas convertir une erreur en simple texte « échec ».
- **Arrêt inattendu** : enregistrer le code de sortie et les dernières lignes expurgées ; ne pas faire de boucle de redémarrage sans limite.
- **Échec d’arrêt propre** : informer l’utilisateur et conserver la session ; un arrêt forcé reste un dernier recours explicitement journalisé.

## 7. Validation Windows et build aria2

Le workflow `.github/workflows/windows-bdm.yml` et le script `windows/verify-bidm.ps1` restaurent et compilent le projet WinUI 3 ainsi que l’hôte Native Messaging sur `windows-latest`. Ils vérifient la présence de `BDM.exe` et `BDM.BrowserHost.exe`, mais ne lancent ni l’interface, ni les navigateurs, ni `aria2c.exe`, ni transfert. Ils n’ont pas encore été exécutés depuis ce conteneur Linux. Les scripts `windows/package-bdm.ps1` et `Install-BDM-BrowserHost.ps1` préparent un déploiement local de développement, pas un installateur certifié.

Le build du moteur doit ensuite être testé sur Windows 10 et Windows 11 ; sa sortie `aria2.getVersion` ne suffit pas à prouver les protocoles. Prévoir des tests locaux indépendants pour :

- HTTP/HTTPS avec serveur de test prenant en charge ou refusant les plages `Range` ;
- FTP anonyme et avec identifiants de test ;
- SFTP avec authentification de test ;
- torrent local contrôlé et magnet de test ;
- Metalink v3/v4 avec métadonnées et checksum contrôlés ;
- arrêt/reprise, réouverture de session, disque insuffisant, chemin Unicode/RTL et noms longs.

Ne pas exposer ces tests à des trackers, fichiers ou serveurs tiers par défaut. Ne pas utiliser de données utilisateur réelles.

## 8. Ordre des prochains lots

1. Les écrans natifs, `IDownloadService`, `DemoDownloadService` et une première intégration `Aria2DownloadService`/RPC sont en place ; le service aria2 est désormais le défaut de l’application, sans validation de compilation ni exécution.
2. Compiler BDM et l’hôte navigateur sur Windows ; corriger les erreurs, puis démarrer le build aria2 contrôlé fourni dans `aria2/`.
3. Tester les transferts directs, les options globales/par tâche, BitTorrent, Metalink, pause, reprise et réouverture de session avec des services de test locaux.
4. Le pont Native Messaging Chrome/Edge/Firefox est raccordé au service aria2 (`BrowserMessageServer`, hôte et scripts Windows) ; tester de bout en bout et vérifier le fail-open. L’extension Firefox n’est pas empaquetée en XPI signé.
5. Terminer les notifications WebSocket, l’application des préférences Windows restantes et l’installateur complet après les validations précédentes.
