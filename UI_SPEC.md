# BDM (Boitier Download Manager) — spécification fonctionnelle de l’interface Windows

> **Avant-projet, à valider avant le développement.** Cette spécification transforme la capture de référence en écrans, états et comportements. Les valeurs de dimensions et les décisions techniques qui suivent sont des propositions de départ, pas des implémentations existantes.

## 1. Principes d’expérience

1. **Répondre d’abord à « que télécharge BDM et dans quel état ? »** Le statut et l’action principale sont visibles sans ouvrir les détails.
2. **Ne pas perdre la file.** Une fermeture, une erreur ou une perte réseau ne doit pas entraîner une purge silencieuse des tâches ou des fichiers partiels.
3. **Une action destructive est explicite.** Retirer une tâche n’efface pas automatiquement le fichier téléchargé ; supprimer un fichier est une commande distincte avec confirmation.
4. **Même vocabulaire partout.** L’état affiché, les filtres et les commandes correspondent à l’état réellement retourné par aria2.
5. **Densité comparable à la maquette**, avec une liste visible au premier plan, mais commandes plus faciles à comprendre, lisibles au clavier et adaptées aux fenêtres redimensionnées.
6. **Français intégral.** Libellés, erreurs applicatives, menus, dialogues, notifications, configuration initiale et installateur sont en français. Les URL, chemins et termes techniques nécessaires restent inchangés.

## 2. Identité visuelle et fenêtre

- Application de bureau Windows, barre de titre intégrée au cadre de fenêtre Windows.
- Direction : Windows Fluent, thème sombre bleu nuit inspiré de la nouvelle référence, panneaux bleu profond à bleu électrique, textes clairs, bordures lumineuses discrètes, états de survol/focus visibles et rayons doux.
- Identité visuelle BDM (Boitier Download Manager), distincte de l’image de référence : logo et palette BDM, sans reprendre le logo de l’exemple.
- Police principale : **Nunito**, embarquée dans le paquet pour éviter une substitution imprévisible.
- Thèmes : sombre, clair et système ; le thème sombre inspiré de la dernière capture est le choix initial et la référence principale de validation.
- Fenêtre initiale proposée : environ 1 150 × 760 px ; minimum proposé : 900 × 600 px. Les valeurs finales doivent être éprouvées sur les tailles d’écran Windows ciblées.
- La barre de commandes peut se replier en menus lorsque la fenêtre devient trop étroite. La table ne doit jamais masquer silencieusement ses actions ; basculer vers un panneau de détails ou un menu d’actions si nécessaire.
- Icônes cohérentes, accompagnées d’un nom accessible et d’une infobulle. La couleur n’est jamais l’unique indication d’un état.

## 3. Structure persistante de la fenêtre principale

### Barre de marque et d’état

En haut, à l’image de la capture :

- Logo et nom **BDM** à gauche.
- Indicateurs compacts : nombre d’actifs, nombre en pause et état du moteur. Les valeurs sont calculées depuis la session, pas simulées.
- Sélecteur de thème à droite : « Système », « Clair », « Sombre ».
- Indicateur du moteur : « Prêt », « Démarrage… », « Reconnexion… » ou « Indisponible ». N’afficher « Prêt » qu’après une réponse valide du moteur.

### Barre de commandes

Commandes, dans cet ordre de priorité visuelle :

1. **+ Ajouter** — ouvre le dialogue d’ajout direct.
2. **Accueil** — vue de tous les téléchargements.
3. **Gestionnaire de file** — vue des tâches en attente et réglage de leur ordre.
4. **Torrent / fichiers** — ajoute un magnet, un fichier `.torrent` ou Metalink ; ce bouton est disponible dès le MVP.
5. **Tout mettre en pause** — suspend les téléchargements actifs ; ne les supprime pas.
6. Menu **Nettoyer** — « Retirer les terminés », « Retirer les erreurs » et « Vider les résultats ». L’action ne supprime jamais les fichiers de sortie.
7. **Paramètres**.

Si une commande ne peut pas s’appliquer (par exemple, aucune tâche active), elle est désactivée et son infobulle explique pourquoi.

### Bandeau d’état global

En cas d’erreur d’intégration, afficher un bandeau non modal sous la barre de commandes : moteur en démarrage, perdu, indisponible ou échec de récupération de session. Fournir une action utile (« Réessayer », « Voir les détails »), sans effacer le contenu déjà chargé de la file.

## 4. Écran Accueil — liste des téléchargements

### En-tête de vue

- Titre : **Téléchargements** (ou « Accueil » si la navigation doit reprendre exactement la maquette ; décision de libellé à valider).
- Sous-texte bref : fonction de l’écran, sans texte décoratif redondant.
- Filtres en segments : **Tous**, **Actifs**, **En attente**, **En pause**, **Terminés**, **Erreurs**. Afficher un compteur lorsqu’il est utile ; les filtres sont exclusifs.
- Champ de recherche par nom ou URL, avec bouton d’effacement. La recherche filtre sans modifier l’ordre de la file.
- Tri : ordre de file (par défaut), nom, taille, progression, vitesse, date d’ajout et état. Le tri d’affichage ne réordonne pas la file ; seul le Gestionnaire de file change l’ordre réel.

### Tableau / liste

Colonnes de référence, proches de la capture :

| Colonne | Contenu et comportement |
|---|---|
| Nom | Icône du type/protocole, nom du fichier, domaine ou source secondaire si l’espace le permet. Ellipse du texte long ; le nom complet est accessible au focus et dans les détails. |
| Taille | Taille totale ; si inconnue, « Inconnue » jusqu’à ce que le moteur la fournisse. |
| Progression | Barre, pourcentage et volume reçu / total. Pour un total inconnu, progression indéterminée, sans pourcentage inventé. |
| Vitesse | Débit instantané ; « — » si inactif, « 0 o/s » si actif mais momentanément sans données. |
| Temps restant | Estimation si fiable ; « Calcul… », « Inconnu » ou « — » plutôt qu’une valeur trompeuse. |
| État | Libellé explicite et indicateur secondaire non uniquement coloré. |
| Actions | Icônes contextuelles, nom accessible, infobulle et menu supplémentaire si la fenêtre est étroite. |

Chaque ligne est sélectionnable. Un clic sur la zone principale ouvre le panneau de détails ; les boutons d’action ne déclenchent pas cette ouverture. Double-clic sur un téléchargement terminé ouvre le fichier ; sur une tâche active, ouvre les détails.

### Actions par ligne

- **Pause / Reprendre** : bascule selon l’état et montre immédiatement un état transitoire jusqu’à confirmation du moteur.
- **Limite de débit** : ouvre un petit contrôle par téléchargement ; « Sans limite » est disponible. Une limite globale reste dans les paramètres.
- **Détails** : ouvre le panneau de détails.
- **Ouvrir le dossier** : ouvre le dossier de destination lorsqu’il existe.
- **Retirer** : retire la tâche ou son résultat de BDM, sans supprimer le fichier. Si la tâche est active, confirmation indiquant que le téléchargement sera interrompu ; le fichier partiel est conservé par défaut pour permettre une reprise.
- Pour une tâche terminée, action principale « Ouvrir le fichier » au lieu de « Pause ».
- Pour une erreur, « Réessayer » lorsque le moteur le permet ; conserver aussi « Détails » et « Retirer ».

### Panneau de détails

Ouverture depuis la ligne, sans quitter la liste ; panneau latéral redimensionnable ou dialogue selon la largeur disponible. Affiche :

- nom et URL/source, en masquant les identifiants sensibles ;
- protocole, chemin de destination, taille et progression détaillée ;
- vitesse, temps écoulé et estimation restante si disponibles ;
- état et dernière erreur technique avec explication lisible ;
- date d’ajout et GID aria2 dans les détails avancés ;
- options effectives utiles (limite, connexions, sources alternatives), sans exposer tous les paramètres internes par défaut.

Ne jamais inclure un jeton RPC, mot de passe ou en-tête d’authentification dans les journaux UI, notifications ou presse-papiers par défaut.

### États de l’écran Accueil

- **Premier lancement vide** : illustration légère ou icône BDM, explication et boutons « Ajouter un téléchargement » et « Importer un fichier ».
- **Filtre vide** : préciser que rien ne correspond au filtre et proposer « Afficher tous ».
- **Recherche vide** : « Aucun téléchargement ne correspond » et effacement de la recherche.
- **Chargement initial** : squelette sobre, puis résultat ; ne pas fabriquer de lignes d’exemple.
- **Moteur indisponible** : conserver les lignes connues, désactiver les actions qui exigent le moteur et proposer une reconnexion.
- **Liste normale** : lignes et données strictement issues de l’application et d’aria2.

## 5. Dialogue « Ajouter un téléchargement »

Dialogue modal simple, centré, fermable par Échap sauf pendant une validation critique. Onglets ou choix de mode : **Lien**, **Fichier**, et **Depuis le navigateur** (si le lancement provient de l’extension).

### Mode Lien

- Champ URL avec collage direct et validation du schéma pris en charge : HTTP(S), FTP, SFTP et lien magnet.
- Chaque URL collée sur une nouvelle ligne crée une tâche distincte par défaut. Un contrôle avancé « Ajouter comme sources de remplacement d’un même fichier » évite de confondre plusieurs fichiers avec plusieurs miroirs.
- Aperçu nom de fichier lorsque connu ; nom modifiable.
- Dossier de destination proposé par défaut, modifiable via sélecteur Windows.
- Section « Options » repliée au départ : limite de débit par tâche, nombre de connexions et identifiants lorsque le protocole les exige.
- Boutons : **Ajouter**, **Ajouter en pause** (optionnel), **Annuler**. Désactiver Ajouter si l’URL est vide/invalide et expliquer le problème.

### Mode Fichier

- Sélection via le sélecteur Windows de `.torrent` et fichiers Metalink pris en charge.
- Le contenu est pré-analysé avant ajout si aria2 fournit les métadonnées : nom, taille, fichiers contenus, destination.
- Pour un torrent multi-fichiers, proposer une sélection initiale de tous les fichiers, avec cases à cocher et taille totale sélectionnée. La sélection peut être modifiée avant démarrage.
- Si la sélection ou l’analyse échoue, conserver le dialogue et afficher le message utile ; ne pas ajouter silencieusement une tâche partielle.

### Mode FTP/SFTP

- Demander les informations d’authentification uniquement si nécessaires ; mot de passe masqué.
- SFTP : proposer une clé privée et/ou les options réellement supportées par le build. Ne pas présenter une méthode que l’exécutable fourni ne prend pas en charge.
- Avertir avant d’enregistrer des identifiants. Stockage persistant, si activé, dans le coffre d’identifiants Windows ; sinon conservation limitée à la session. Jamais de secret en clair dans les préférences ordinaires ou les logs.

## 6. Écran Gestionnaire de file

But : distinguer l’ordre de démarrage de l’ordre d’affichage de la liste.

- Liste des tâches en attente, en pause incluses, avec poignée de glissement et commandes « Monter / Descendre » accessibles au clavier.
- Le réordonnancement change l’ordre réel transmis à aria2, pas seulement le tri visuel.
- Réglage du nombre maximal de téléchargements simultanés (valeur de départ proposée : 3, à confirmer par test). Indiquer que le nombre de connexions dans une tâche est un réglage différent.
- Actions : démarrer les tâches en attente, suspendre les actives, réordonner, retirer une tâche.
- Les tâches terminées/erreur ne figurent pas dans la file d’attente ; elles restent consultables sur Accueil.
- État vide : expliquer que les téléchargements actifs ne sont pas des éléments en attente.

## 7. Ajout Torrent / Metalink

L’entrée « Torrent / fichiers » ouvre le même flux d’ajout que « Fichier », avec un choix explicite : fichier `.torrent`, fichier Metalink ou lien magnet.

- Un magnet peut d’abord apparaître comme « Récupération des métadonnées » ; cette attente est visible et annulable.
- Si le torrent contient plusieurs fichiers, l’utilisateur peut sélectionner ce qu’il souhaite télécharger avant le démarrage lorsque le moteur l’autorise.
- Montrer taille globale, taille sélectionnée et état des métadonnées lorsqu’ils sont connus.
- Les réglages avancés BitTorrent (trackers, ratio, partage, pairs) sont hors panneau principal du MVP ; ils ne sont pas simulés.
- Pour Metalink, afficher les informations que le parseur fournit et les sources alternatives ; pas de métadonnées supposées.

## 8. Paramètres

Fenêtre organisée en sections simples, navigation latérale si nécessaire :

1. **Général** — langue (français pour la première version), lancement avec Windows (facultatif), comportement à la fermeture, notifications.
2. **Téléchargements** — dossier par défaut, action sur doublon, limite globale de débit, nombre maximal de tâches simultanées, reprise automatique.
3. **Navigateur** — état de connexion Edge/Chrome/Firefox, activation de chaque extension, interception automatique activable, types/extensions de fichiers et sites exclus, bouton d’installation/aide.
4. **Apparence** — système/clair/sombre ; taille d’affichage standard ou confortable.
5. **Moteur** — version et état aria2, fonctions de protocole effectivement présentes dans le build, emplacement des fichiers de session et journaux expurgés de secrets, bouton diagnostic/copie.
6. **À propos** — version BDM, version aria2, licences et crédits.

Une modification est enregistrée explicitement ou à la sortie du champ avec indication « Enregistré ». Les réglages qui nécessitent un redémarrage du moteur l’indiquent avant confirmation.

## 9. États et transitions d’un téléchargement

Les libellés applicatifs sont mappés depuis les états aria2 et les informations disponibles ; la couche UI ne déduit pas un succès à partir d’une simple fin de connexion.

| État affiché | Signification | Actions primaires |
|---|---|---|
| En attente | Inscrit dans la file, pas encore actif. | Démarrer maintenant, déplacer, retirer. |
| Démarrage… | Commande de démarrage envoyée ; résultat non encore confirmé. | Annuler l’action si possible ; afficher une attente, pas une progression fictive. |
| En cours | aria2 signale un transfert actif. | Pause, détails, limite, retirer. |
| En pause | Suspendu, tâche et fichiers partiels conservés. | Reprendre, déplacer dans la file, retirer. |
| Erreur | aria2 a signalé une erreur. | Détails, réessayer si possible, retirer. Conserver l’explication et le résultat. |
| Terminé | aria2 signale la fin réussie. | Ouvrir fichier/dossier, afficher les détails, retirer le résultat. |
| Retrait en cours | Suppression de la tâche demandée, réponse pas encore confirmée. | Empêcher les commandes concurrentes sur la même ligne. |
| Métadonnées | Magnet ou ressource dont les informations sont en cours de résolution. | Annuler, détails. |

Règles :

- Pour une tâche HTTP/FTP/SFTP interrompue, l’application demande au moteur une reprise et indique si la ressource/serveur ne permet pas de continuer ; ne pas garantir la reprise universelle.
- À la reprise, vérifier que le fichier partiel et les informations de contrôle existent encore. Si le serveur ou l’URL ne permet plus la reprise, proposer de recommencer sans écraser un fichier existant sans consentement.
- Les actions qui échouent reviennent à l’état connu, affichent un message et restent réessayables ; ne pas laisser une ligne bloquée indéfiniment en état transitoire.
- Les erreurs « accès refusé », « espace insuffisant », « source introuvable », « connexion expirée », « reprise non prise en charge » et « moteur indisponible » disposent de messages explicatifs et d’une action suivante quand elle est connue.

## 10. Nettoyage et suppression

- **Retirer les terminés / erreurs** retire les résultats de la liste mais ne supprime aucun fichier.
- **Vider les résultats** demande confirmation et indique le nombre d’éléments concernés ; actifs et éléments en attente sont exclus.
- **Retirer une tâche active** indique que le transfert sera arrêté et que le fichier partiel sera conservé par défaut.
- Toute suppression de fichier de sortie est une action distincte, nomme le chemin concerné, demande confirmation et n’est jamais déclenchée par « Tout nettoyer ».
- Une erreur de suppression (fichier verrouillé ou accès refusé) ne doit pas supprimer le résultat historique ; afficher l’échec précisément.

## 11. Fermeture, redémarrage et notifications

### Fermeture

Au premier usage, proposer deux choix clairs :

- **Continuer dans la zone de notification** : fermer la fenêtre masque l’UI mais laisse le moteur fonctionner ; menu de l’icône : ouvrir BDM, pause/reprise globale, quitter.
- **Quitter complètement** : sauvegarder la session via aria2, demander l’arrêt propre, conserver les fichiers partiels et fermer le moteur.

Le comportement est réglable. Si le démarrage en zone de notification est activé, un choix explicite « Quitter BDM » est toujours disponible. Aucun kill brutal du moteur n’est le chemin nominal.

### Restauration

Au lancement, démarrer aria2 avec la session et le dossier de contrôle BDM, réconcilier les GID sauvegardés avec les tâches moteur, puis afficher l’état réel. Les tâches inconnues/illisibles sont montrées dans un état de récupération avec options de réparation ; ne jamais les effacer silencieusement.

### Notifications

Notifications Windows opt-in pour fin et erreur. Elles affichent le nom du fichier, évitent les URL contenant des secrets et ouvrent la ligne correspondante au clic.

## 12. Extension navigateur — contrat visible côté utilisateur

- Installation et état de chaque navigateur dans Paramètres > Navigateur.
- Commande du menu contextuel « Télécharger avec BDM » pour un lien ou un fichier.
- Envoi depuis l’icône de l’extension, avec état « BDM connecté / non connecté », puis confirmation de l’URL et de la destination si nécessaire.
- Interception automatique séparée, désactivée par défaut ; réglages par type de fichier, domaine, exclusions et confirmation.
- Résultat de l’envoi : accepté dans la file, déjà présent, BDM fermé ou erreur de connexion, avec action claire.
- L’extension ne lit pas les pages pour collecter des données en arrière-plan sans action ou préférence explicite.
- Les URLs/entêtes sensibles sont masqués dans les diagnostics. L’échange avec l’application passe par un canal local authentifié et documenté ; pas de secret statique partagé entre tous les utilisateurs.

## 13. Architecture technique proposée pour respecter « application Windows installable »

- Interface native Windows recommandée : **WinUI 3/XAML**, pour une fenêtre de bureau, les commandes système, les dialogues Windows et une esthétique Fluent sans livrer un simple site web.
- Un service applicatif BDM supervise `aria2c.exe` en tant que processus séparé. Le moteur reste aria2, avec l’ensemble de son code et les fonctionnalités nécessaires activées au build.
- Communication au moteur via JSON-RPC sur loopback uniquement, avec secret aléatoire de session, port local choisi sans hypothèse fixe, WebSocket pour les notifications quand disponible et réconciliation à la reconnexion.
- Un adaptateur traduit le modèle aria2 vers un modèle métier BDM stable ; les vues ne parlent pas directement au RPC. Il isole les particularités du moteur et permet d’ajouter ultérieurement des fonctions.
- Le fichier de session, les paramètres, les journaux expurgés et les fichiers de contrôle résident dans `%LOCALAPPDATA%` ou `%APPDATA%` selon leur nature ; les téléchargements restent dans le dossier choisi par l’utilisateur.
- L’extension utilise un hôte local/mécanisme d’interopérabilité maîtrisé, distinct du RPC public du moteur. Pas de port ouvert au réseau local.
- Packaging Windows installable avec désinstallation propre, raccourcis optionnels, associations explicites de `.torrent`/Metalink et de `magnet:` après consentement, vérification des versions et des licences. Le choix final MSIX/MSI/EXE et le mode de distribution seront faits après un prototype d’installation et le test des règles d’association Windows.
- **Nunito** est empaquetée et sa licence est incluse dans les crédits.

## 14. Accessibilité et validation visuelle

- Navigation clavier complète, ordre de focus prévisible, raccourcis visibles dans les menus et focus non masqué.
- Contraste texte/état conforme aux pratiques Windows ; prise en compte des paramètres d’accessibilité de taille de texte.
- Nom accessible pour chaque icône, progression exposée aux technologies d’assistance, annonce des changements d’état sans répétition excessive.
- Tester clair/sombre, fenêtre étroite, titres longs, noms Unicode et RTL (noms de fichiers arabes notamment), absence de taille connue et gros volumes de tâches.
- Revue de maquette avec une liste fictive fidèle à la capture, puis tests fonctionnels avec le moteur réel et des téléchargements locaux contrôlés.

## 15. Décisions restant à valider avant réalisation

1. Comportement initial à la fermeture : continuer dans la zone de notification ou quitter avec sauvegarde ? Proposition : demander une fois, puis mémoriser.
2. Valeur initiale du nombre simultané : proposition de 3 ; à valider après essai avec le moteur.
3. Interception extension activée initialement : proposition **désactivée**, l’envoi explicite restant disponible, afin d’éviter une surprise et de laisser la décision à l’utilisateur.
4. Taille minimale de fenêtre et comportement de la commande « Tout mettre en pause » : propositions décrites ci-dessus.
5. Mode de distribution initial et version minimale de Windows 10 à annoncer, à fixer après essais d’installation.
