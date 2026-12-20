# BDM (Boitier Download Manager) — périmètre produit validé

Ce document reprend les décisions précisées par le commanditaire. Il sert de référence avant le développement de l’interface et de l’intégration navigateur.

## Vision

Créer une véritable application de bureau installable pour Windows, en français, avec une interface inspirée par la capture fournie et une identité propre à BDM. aria2 reste intégralement le moteur de téléchargement. L’interface et les services BDM l’encadrent sans réécrire ni remplacer sa logique de transfert.

## Plateforme et langues

- Cibles de la première version : Windows 10 et Windows 11 uniquement.
- Le multiplateforme n’est pas une priorité de cette version.
- Interface de première livraison entièrement en français.
- Police principale : Nunito ; style visuel Windows Fluent, surfaces et contrôles arrondis, états et contrastes lisibles.

## Protocoles et ordre de livraison

Le produit complet vise HTTP, HTTPS, FTP, SFTP, BitTorrent (`.torrent` et magnet) et Metalink. Le déploiement suit le chronogramme par étapes :

- **MVP** : téléchargements directs HTTP(S), FTP et SFTP avec aria2, puis intégration Edge.
- **Étape suivante** : Chrome/Firefox, BitTorrent (fichiers `.torrent` et magnet), Metalink et options avancées.

La construction Windows d’aria2 devra activer et vérifier les capacités du protocole avant leur annonce. BDM ne promettra pas la reprise lorsqu’un serveur ne la permet pas ou qu’un lien/session temporaire a expiré.

## MVP — gestionnaire de téléchargements

- Ajouter manuellement une ou plusieurs URL directes prises en charge ; les flux torrent/Metalink arrivent à l’étape suivante.
- Recevoir un téléchargement de l’extension navigateur.
- Afficher nom, taille, progression, débit, temps restant et état réel.
- Mettre en pause, reprendre, réessayer une erreur, retirer un élément et ouvrir le fichier ou son dossier quand ces actions sont pertinentes.
- Rechercher, filtrer et trier les téléchargements.
- Conserver la file, les préférences et les résultats utiles après fermeture et redémarrage.
- Gérer une file d’attente avec limite de téléchargements simultanés et ordre modifiable.
- Fournir des réglages simples : destination, limite de débit, téléchargements simultanés, comportement à la fermeture et thème.
- Expliquer les erreurs en français, sans cacher l’information technique utile.

## Extension navigateur

- Edge est le premier navigateur d’intégration.
- Chrome et Firefox demeurent dans le périmètre produit ; l’extension devra partager autant que possible une base WebExtension commune et être validée sur chaque navigateur.
- L’envoi explicite à BDM est toujours disponible. L’interception automatique est facultative et configurable.
- Les permissions sont limitées aux fonctions activées par l’utilisateur ; aucune collecte ni exportation des mots de passe du navigateur.

## Interface

L’organisation générale de la capture est conservée : marque et état en haut, barre de commandes, navigation entre téléchargements, espace principal avec recherche et filtres, liste dense mais aérée et actions par élément. La maquette est une référence de structure et d’esprit, pas une exigence de copier les détails pixel par pixel.

Une spécification détaillée des écrans, états et interactions figure dans `UI_SPEC.md`.

## Architecture et sécurité

- Garder aria2 comme moteur complet et distinct, en activant les protocoles requis au build Windows.
- Créer une couche applicative BDM pour le cycle de vie du moteur, le modèle de données UI, la configuration, la persistance, les messages d’erreur et la communication avec l’extension.
- Concevoir les interfaces internes de manière à permettre des fonctionnalités futures sans coupler l’UI directement aux détails d’aria2.
- Utiliser le RPC local d’aria2 pour piloter et observer le moteur ; le garder sur loopback, protéger les requêtes par un secret géré par l’application et ne pas activer une origine RPC ouverte à tous.
- Écrire les données applicatives dans l’espace utilisateur Windows, indépendamment des fichiers téléchargés.
- Installer et mettre à jour l’application comme un logiciel Windows de bureau, pas comme un site web.

## Hors périmètre explicitement

La première version n’inclut pas macOS/Linux/mobile, la synchronisation cloud, un compte utilisateur, l’extraction vidéo, le contournement du DRM ou des protections de sites, ni la collecte de mots de passe du navigateur. Ces exclusions ne retirent aucun des protocoles obligatoires listés plus haut.

## Conditions de validation

1. Un paquet Windows installable lance une application de bureau BDM, et pas seulement un site ou une page web autonome.
2. Les builds Windows activent et réussissent des tests couvrant BitTorrent, Metalink, FTP, SFTP et HTTP(S).
3. La file et les téléchargements repris après redémarrage sont conservés conformément aux limites du serveur et du protocole.
4. L’interface est entièrement en français, emploie Nunito et respecte l’organisation visuelle convenue.
5. L’extension Edge peut transmettre un téléchargement à l’application ; Chrome et Firefox sont testés avant d’être annoncés compatibles.
6. Les échanges avec aria2 restent locaux et authentifiés par l’application.
7. La distribution respecte les obligations de licence de tous les composants, dont aria2 sous GPL-2.0-or-later.
