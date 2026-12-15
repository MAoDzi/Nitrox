# Diagnostic Nitrox (branche coop-build)

Outils ajoutés pour comprendre les bugs de synchronisation. Rien de tout ça n'existe dans Nitrox officiel.

## Journal des échanges
Désactivé par défaut : une soirée de jeu en écrivait plusieurs gigaoctets (2,5 Go pour le serveur, 600 Mo par joueur). Pour
l'activer, lancer le jeu ou le serveur avec la variable d'environnement `NITROX_PACKET_TRACE=1` ; `second-client.sh` l'active
pour le jeu qu'il lance. Une fois activé, chaque jeu et chaque serveur écrivent tous les paquets envoyés et reçus dans le dossier
des journaux Nitrox :
`packets-client-…tsv` et `packets-server-…tsv`, une ligne par paquet (heure, sens, joueur, type, taille, contenu résumé).
Les changements de contrôle des créatures (`SimulationOwnershipChange`) y sont détaillés créature par créature.

Dossier des journaux :
- Mac : `~/Library/Application Support/Nitrox/logs`
- Windows : `%APPDATA%\Nitrox\logs`

## Photo de l'état du monde
Dans le chat du jeu, l'hôte (admin) tape `/snapshot`, ou `snapshot` dans la console du serveur. Le serveur et chaque joueur connecté
écrivent `snapshot-<id>-server.tsv` et `snapshot-<id>-client-<joueur>-<pid>.tsv`.

Comparer : `python3 diag/compare_snapshots.py` (dernière photo), `--id <id>` pour une photo précise, ou `--dir <dossier>` pour
des fichiers reçus d'un autre joueur (copier ses `snapshot-<id>-client-*.tsv` à côté de celui du serveur).

Le rapport couvre :
- les joueurs : position, visibilité du modèle, collisions ;
- par joueur, les objets détruits mais encore enregistrés, inconnus du serveur ou mal placés, et les verrous de simulation
  sur lesquels le joueur et le serveur ne sont pas d'accord ;
- entre joueurs, les créatures à des positions différentes. Un retard de moins de 8 m sur une créature qui nage et suit son
  contrôleur est normal et compté à part ;
- qui fait bouger les créatures : contrôleur dont la copie est en pause, copies qui nagent seules alors qu'un autre joueur les
  contrôle, créatures sans contrôleur.

Pour chaque objet, la photo d'un joueur note : `active` (tourne vraiment), `self` (son propre interrupteur), `rc` (suit les
mises à jour d'un autre joueur), `watched` (ce joueur envoie sa position), `lock` (ce joueur la simule), `swim`, `level`
(niveau de zone), `parent`.

## Deux joueurs sur le même Mac
`diag/second-client.sh --instantlaunch <nom>` lance un Subnautica en fenêtre 1280x720 qui rejoint seul le serveur local
(127.0.0.1:11000). Lancer le script deux fois avec deux noms, et `UNITY_LOG=<fichier>` pour séparer les journaux Unity.
Prérequis : serveur démarré (lanceur → Servers → Start), Nitrox installé dans le jeu (Play multiplayer une fois) et
`"IsMultipleGameInstancesAllowed": true` dans `nitrox.cfg`. Les réglages d'écran du jeu sont remis à la sortie.

Le serveur accepte aussi des commandes par un tuyau : lancé avec l'entrée redirigée, il exécute une commande par ligne
(`printf 'snapshot\n' > tuyau`), ce qui permet d'automatiser un test complet.

Variables d'environnement à passer au jeu (par exemple devant `diag/second-client.sh`) :
- `NITROX_FAKE_LATENCY_MS=120` retarde de 120 ms chaque paquet reçu, pour essayer la synchro comme sur Internet avec
  deux jeux sur la même machine ;
- `NITROX_FISH_CATCHUP=0` remet l'ancien suivi des poissons (ni rattrapage ni prédiction), pour comparer.
- `NITROX_FISH_PREDICT=0` garde le rattrapage mais coupe la prédiction partagée (voir plus bas).
- `NITROX_FISH_THRESHOLD=0.3` : écart (en mètres) entre le poisson et sa prédiction au-delà duquel le contrôleur envoie
  une correction.
- `NITROX_FISH_VELOCITY=0` laisse la copie démarrer chaque trajectoire à sa propre vitesse au lieu de celle du poisson
  d'origine (rattrapage seulement).

Toutes les 10 s, le journal du joueur (`game[<nom>]-<date>.log`) contient une ligne `[FishSync]` : mode, nombre de
nouvelles trajectoires reçues, écart entre sa copie et le poisson du contrôleur au même instant (moyenne, médiane,
90e centile, maximum), âge des mises à jour à leur arrivée, corrections reçues, et côté contrôleur le nombre de trajectoires
et de corrections envoyées. Les Crashfish rejoués écrivent une ligne `[CrashSync]`.

La commande serveur `tpp <joueur> <x> <y> <z>` téléporte un joueur depuis la console du serveur, pour amener les joueurs
de test près de ce qu'on veut observer. Les joueurs lancés avec `--instantlaunch` sautent l'intro (sinon ils restent assis
dans la capsule et la téléportation est annulée). Sous l'eau, ils se noient au bout d'environ 45 s et réapparaissent dans
la capsule.

Pour tester les Crashfish :
- `NITROX_CRASH_DEBUG=1` écrit toutes les 2 s, pour chaque Crashfish à moins de 20 m d'un joueur, une ligne `[CrashDebug]` :
  contrôleur, état, agressivité, cible, champ de vision, terrain entre elle et le joueur, joueurs attaquables ;
- `NITROX_CRASH_SEEK=1` (avec le précédent) déplace le joueur local, quand une Crashfish proche ne le voit pas, au point le
  plus proche où elle le voit, puis le fait nager en rond. Une Crashfish au repos a le centre légèrement enfoncé dans le sol,
  et la roche bloque presque toutes les directions de regard ; elle ne réagit pas non plus à une cible immobile.

### Prédiction partagée des poissons
Le contrôleur et les autres joueurs font tourner la même simulation simplifiée du poisson (`SwimPrediction` : la courbe de
la trajectoire, le point visé qu'elle recalcule au rythme du jeu, l'accélération de `Locomotion`, la gravité et le
freinage de l'eau), sur une horloge commune (`SyncClock`). Le contrôleur compare à chaque pas physique son vrai poisson à
cette prédiction et n'envoie une correction que si l'écart dépasse le seuil, ou si le poisson s'arrête ou se fige. Les
copies suivent la prédiction et effacent l'écart restant en 0,3 s.

## Corrections apportées grâce à ces outils
1. Le serveur retirait un verrou de simulation sans prévenir le joueur quand celui-ci quittait une zone et que personne ne
   reprenait la créature : le joueur gardait des verrous fantômes (87 dans le premier test). Le serveur envoie maintenant
   `DropSimulationOwnership`, comme il le fait déjà dans le cas voisin.
2. Une créature qui sortait directement de la zone chargée de son contrôleur était mise en pause chez lui sans que le serveur
   le sache : elle restait « contrôlée » par un joueur qui ne la faisait plus bouger. Le contrôleur envoie maintenant sa
   position réelle puis signale qu'il ne la voit plus, et le serveur la confie à un autre joueur ou la libère.
3. Un joueur qui recevait des créatures déjà contrôlées par un autre ne le savait pas : sa copie nageait avec sa propre IA
   jusqu'à la première mise à jour reçue. Le serveur joint maintenant le contrôleur aux créatures envoyées, et la copie suit
   ce contrôleur dès son apparition.
4. Les bancs de poissons (HoopfishSchool, BoomerangFishSchool…) ne figuraient pas dans la liste écrite à la main des
   créatures qui bougent : personne ne les contrôlait et chaque joueur les voyait ailleurs. Le serveur repère maintenant
   tout seul les objets qui bougent : ceux qui portent `SwimBehaviour`, `WalkBehaviour` ou `Locomotion` (57 sur 3336).
5. Les copies de poissons suivaient avec environ 1 m de retard (médiane). Avec la prédiction partagée, l'écart médian tombe
   à environ 0,12 m (90e centile environ 0,3 m) avec 120 ms de latence simulée.
6. Les Crashfish ne sortaient jamais de leur plante chez les autres joueurs : seul le contrôleur faisait tourner leur IA.
   Le contrôleur envoie maintenant leurs changements d'état (agité, en colère, attaque, gonflement) et leur explosion, que
   les copies rejouent (`CrashStateChanged`, avec la position de la Crashfish chez le contrôleur). Vérifié dans les deux
   sens (cible = contrôleur, cible = l'autre joueur) : attaque, poursuite, gonflement, explosion. La copie explose à
   l'endroit où l'originale a explosé et blesse le joueur local selon la formule du jeu (3,3 m : 80 → 63 PV).
   Leur position était aussi enregistrée deux fois décalée par le serveur après un redémarrage : elle est maintenant
   relative à leur plante, comme pour les autres objets rattachés. Le serveur convertit les anciennes sauvegardes au
   chargement, et le chargement d'une plante ne réécrit plus la position d'une Crashfish déjà placée (les nouvelles
   apparaissaient sinon à l'origine du monde). Vérifié : 20 Crashfish sur 20 à leur place chez le serveur, après son
   redémarrage et chez le joueur.
7. Une plante chargée avant sa Crashfish la croyait morte et en faisait pousser une deuxième 20 minutes plus tard (6 plantes
   en double dans la sauvegarde de test). La repousse en attente est maintenant annulée dès que sa Crashfish arrive, et une
   plante qui a déjà la sienne n'en fait plus pousser. Vérifié en avançant l'heure de 30 minutes : aucun nouveau doublon.
8. Un morceau de cuivre réapparaissait sans fin sur le sol de la base (ramassé 19 fois en une soirée). Il avait été rangé
   directement du monde dans un casier : le serveur notait l'objet du casier mais gardait l'ancien dans sa carte du monde, qui
   le renvoyait à chaque chargement de la zone. Un objet du monde qui revient sous une autre forme quitte maintenant sa case
   (`EntitySpawnedByClientProcessor`, test `EntitySpawnedByClientProcessorTest`).
9. Drones de la salle de scanner, introuvables par l'écran (« aucune caméra mobile trouvée ») :
   - l'écran ne cherche les drones qu'à l'entrée dans la base ; un joueur qui se connecte dans la base y arrive avant eux. Il
     cherche maintenant aussi quand on le regarde (`MapRoomScreen_OnHandHover_Patch`) ;
   - chaque joueur recréait à chaque connexion les deux drones accrochés d'une salle neuve, sans batterie (Nitrox bloque les
     batteries que le jeu ajoute seul) et visibles de lui seul. Seul le joueur qui construit la salle les reçoit maintenant,
     avec batterie, partagés (`MapRoomCameraDocking_Start_Patch`, `MapRoomDrones`) ;
   - piloter un drone le réserve comme un véhicule (verrou exclusif), ses déplacements sont transmis, et un autre joueur se
     voit refuser le même drone (`MapRoomScreen_OnHandClick_Patch`, `MapRoomScreen_CycleCamera_Patch`,
     `MapRoomCamera_FreeCamera_Patch`, `MapRoomCamera` ajouté aux objets qui bougent côté serveur) ;
   - la salle de scanner n'était plus retrouvée au chargement : sa case enregistrée datait d'avant un agrandissement de la
     base (1,0,3 au lieu de 10,0,7). La salle la plus proche sans identifiant est reprise (`InteriorPieceEntitySpawner`).
   Test : `NITROX_DRONE_TEST=pilot` / `watch` sur deux clients (`MapRoomDroneTest`).
10. Un objet à batterie posé dans le monde (drone, outil) enregistrait sa batterie comme une pièce de son modèle : introuvable
    au chargement suivant, l'objet revenait sans batterie (« Unable to find prefab for … Battery »). Elle est maintenant
    décrite comme batterie installée, et les anciennes sauvegardes sont réparées au chargement (`Items.GetPrefabChildren`,
    `PrefabChildEntitySpawner`). Le ramasser ne lui ajoute plus non plus une batterie neuve (`BatteryChildEntityHelper`).

## Mettre à jour le copain sous Windows
Après un commit et une compilation `win-x64` en Release :
`diag/windows-update/make-windows-zips.sh <zip complet que le copain a installé>`. Le script fabrique dans `dist/` le zip
complet et un zip de mise à jour qui ne contient que les fichiers modifiés, avec « Mettre a jour Nitrox.bat » : il retrouve
le dossier Nitrox, vérifie la version installée, copie les fichiers et supprime les anciens journaux réseau.

Pour tester un serveur à côté du vrai : `NITROX_INSTANT_LAUNCH_PORT=<port>` fait rejoindre ce port aux joueurs de test
lancés avec `--instantlaunch` (sauvegarde de test avec un autre `ServerPort`, `PortForward=False` et `LanDiscovery=False`).
