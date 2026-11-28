# Inside Wall Editor 1.0.0

[English](../../README.md) · [M’offrir un café](https://buymeacoffee.com/capitaine)

Ajoutez des cloisons dans l’éditeur intérieur de Big Ambitions, avec les éléments et comportements du jeu installé.

Les terrains vides T1 à T16 utilisent le mod pour retirer la structure d’origine. Sans le mod, la bibliothèque signale la dépendance manquante et le créateur ouvre la maison avec ses murs et ses escaliers d’origine. Pour retrouver la parcelle vide, activez le mod et rouvrez le blueprint original.

## Maisons et import de blueprints — 0.8.14

Les nouveaux murs extérieurs reprennent la finition de la façade dans leur propre orientation. À l’import, le point de livraison et l’emplacement du diable retrouvent leur position et leur rotation. La navigation des maisons reconstruites conserve le sol accessible de la parcelle jusqu’à la rue et laisse le passage libre sous le linteau des portes.

## Correctifs maisons et appartements — 0.8.13

Le retrait du plancher est bloqué sous un escalier construit, à son pied comme à l’étage. Repasser sur une trémie déjà ouverte conserve son identité et l’historique d’annulation. Les actions de murs, fenêtres et démolition restent liées à l’intérieur dans lequel elles ont été créées. Le nettoyage d’une maison revérifie la position du joueur lors du rétablissement. Si un meuble est devenu occupé, le mod refuse le rétablissement. Si la liste du mobilier désigne un autre objet, le mod refuse la vente ou son annulation avant de modifier le bâtiment.

## Planchers et premier étage — 0.8.12

Depuis un terrain Empty, ouvrir **Construction → Planchers**. Choisir **RDC** ou **Étage**, puis glisser un rectangle pour poser des dalles sur la grille de 1 m. La pose fonctionne même lorsqu’aucun plancher n’existe encore au niveau sélectionné. Les deux niveaux natifs du jeu sont pris en charge.

**Revêtement** ouvre l’outil Sol du jeu : les nouvelles dalles et les marches utilisent les matériaux natifs et leur sauvegarde. **Trémie** ouvre le plancher supérieur ; **Poser** rebouche une ouverture manuelle. Un escalier crée automatiquement sa trémie, qui suit sa géométrie et disparaît à sa suppression. Retirer le plancher est refusé sous les murs ou les meubles qu’il porte.

Chaque rectangle est une action Annuler/Rétablir. Les planchers et trémies sont enregistrés dans les sauvegardes au format 16 et les blueprints au format 12, avec lecture des anciens formats. Les bases Empty existantes restent utilisables sans réécriture. La piscine et les extérieurs fixes restent conservés.

## Portes de garage sur murs de 3,5 et 4,5 m — 0.8.11

La porte de garage de 6 m est disponible dans les bâtiments résidentiels, y compris les appartements. Elle remplace uniquement une façade constituée de modules extérieurs simples, avec 6 m consécutifs de même hauteur et sans mobilier ni autre obstacle. Le modèle vanilla est prévu pour 3,5 m ; sur un mur de 4,5 m, le module et son ouverture sont adaptés à la hauteur. Les modules d’origine, leurs peintures, Annuler/Rétablir et les blueprints restent pris en charge. La porte conserve le comportement livré par le jeu ; le mod ne lui ajoute pas de moteur.

## Bases vides T1–T16 — 0.8.10

Le nettoyage retire aussi les piliers natifs indépendants de T4, T6, T8, T10 et T11, avec leurs colliders. Ils sont restaurés par Annuler et restent masqués après sauvegarde/réimport. Les formats 15/11 sont inchangés. La piscine et les aménagements fixes hors de la maison restent conservés.

La série de blueprints distribuée sur le Workshop comprend les terrains `Empty_T1_Clean` à `Empty_T16_Clean`, générés depuis le catalogue et les layouts natifs du jeu. Chaque base conserve uniquement le diable et la livraison dans le mobilier, remet l'emprise de la maison en herbe et retire ses murs/planchers supérieurs. Les fichiers sont relus avec le désérialiseur natif et l'importeur du mod ; les miniatures utilisent leurs vrais meshes et textures dans un aperçu isolé. Le générateur refuse de remplacer un dossier existant. Ces bases nécessitent InsideWallEditor 0.8.10 ou ultérieur.

## Terrain vide et démolition complète 0.8.9

La sous-barre Démolir distingue maintenant cinq commandes : pinceau, cloisons intérieures, murs et mobilier de l'étage, **Raser l'étage** et **Vider le terrain**. Les deux dernières sont réservées aux maisons et demandent une confirmation obligatoire.

- **Raser l'étage** retire ses murs, ouvertures, structures, mobilier vendable et dalles supérieures. Au rez-de-chaussée, le sol de la maison est remis en herbe. Les autres niveaux sont conservés.
- **Vider le terrain** applique ce nettoyage à tous les niveaux. La piscine, les extérieurs fixes, le diable et la livraison restent en place. L'emprise de la maison devient une surface en herbe ; les dalles supérieures et leurs colliders sont masqués.
- Chaque commande constitue une action Annuler/Rétablir, avec restauration des revêtements et de la vente native des meubles. Les suppressions de dalles sont conservées dans les sauvegardes et blueprints, formats 15 et 11 ; les anciens formats restent lisibles.

Le classement des dalles utilise leur hauteur physique dans les maisons, car les dalles supérieures de T1 sont marquées niveau 0 dans les assets natifs. Les identifiants des surfaces dynamiques sont aussi libérés après destruction de leur objet Unity, pour éviter qu'une réouverture échoue sur une ancienne dalle réparée d'escalier.

## Démarrage du créateur 0.8.8

Le callback natif du créateur prépare désormais le runtime avant de charger le blueprint, sans attendre pendant 30 secondes une activation de scope qui peut ne pas arriver. L'activation normale réutilise ce même runtime. Sa fermeture est liée au créateur et au déchargement du mod ; rouvrir un blueprint démarre un espace de travail neuf.

« Tout détruire » reste limité à l'étage affiché, comme l'indique sa confirmation. La miniature native montre l'étage supérieur des maisons à deux niveaux : des murs encore présents à cet étage peuvent donc apparaître alors que le rez-de-chaussée a été vidé. La suppression enregistrée au rez-de-chaussée n'est pas annulée par cette image.

## Revue préventive 0.8.7

Dans une maison avec escalier ou palier ajouté, modifier les murs ou supprimer une cloison native recalcule désormais la navigation. Le cache tient aussi compte des dimensions et positions des structures, tout en conservant le résultat lorsque la géométrie est inchangée.

Le créateur de blueprints vérifie les limites du format à chaque modification, avant la reconstruction, comme en ville. Une construction dépassant ces limites est refusée au moment de l’action plutôt qu’à l’export final. Les blueprints sans structure du mod conservent leurs dépendances natives, y compris les dépendances locales inconnues.

Les formats de sauvegarde 14 et de blueprint 10 sont conservés. Les preuves automatisées et les limites de vérification sont consignées dans le plan du projet.

## Vue pendant la sauvegarde 0.8.6

La génération native de la vignette affiche tous les murs et passe à l’étage 1. Le mod conserve désormais la vue initiale et rétablit l’étage, la visibilité des murs et l’état du générateur après la capture, y compris si celle-ci échoue. La restauration est abandonnée si le bâtiment ou le runtime a changé entre-temps.

Le changement d’étage natif réactive tous les renderers du niveau, y compris les dalles entières masquées derrière nos fragments de sol. Ces sources restent désormais masquées lors des changements d’étage et après les captures, pour éviter que leur ancien revêtement recouvre la découpe peinte. Cette correction ne reconstruit pas les murs et ne change pas les données exportées.

Compilation et API contrôlées ; le rendu du cycle de sauvegarde reste à confirmer en jeu.

## Réouverture des blueprints 0.8.5

Le créateur du jeu commence à ouvrir le blueprint pendant l’initialisation de la scène, avant d’activer les mods de ce contexte. Cela pouvait produire « InsideWallEditor is not active » lors d’une réouverture. La passerelle est désormais chargée une seule fois dans le contexte persistant d’initialisation, et l’ouverture attend que le runtime du créateur soit prêt avant l’import. Une demande d’ouverture déjà en attente n’est pas doublée. Le signal est renouvelé à la fermeture du runtime afin de permettre plusieurs allers-retours menu/créateur dans la même session.

Les contextes ville et créateur gardent leurs runtimes séparés. La passerelle n’est plus installée et retirée par chacun, évitant qu’un ancien contexte retire les hooks du suivant. Les fichiers de blueprint existants restent inchangés ; aucun nouveau schéma n’est requis.

Compilation et API contrôlées ; réouverture en partie encore à confirmer.

## Protections préventives 0.8.4

- Les actions et callbacks tardifs vérifient le bâtiment et sa version avant de déplacer un objet, reconstruire les surfaces ou sérialiser la peinture. Un changement de bâtiment réattache aussi le runtime si le prefab est réutilisé.
- Une reconstruction dans la même frame ignore les anciennes surfaces du mod en attente de destruction Unity, pour éviter de les traiter comme des surfaces natives.
- La collecte d’un blueprint annule l’aperçu de placement non validé avant de lire les positions ; seule la pose confirmée est exportée.
- Les rambardes associées à un escalier vanilla sont filtrées aussi en hauteur pour ne pas retirer celles d’un autre escalier superposé.
- Les données sont validées avant normalisation : un record invalide entraîne une erreur et n’est plus retiré silencieusement lors de l’écriture.

Ces protections proviennent d’une revue de code ; les cas limites ne sont pas encore reproduits en partie.

## Déplacement natif et sauvegarde des blueprints 0.8.3

Le diable et la zone de livraison chargés avec le mobilier utilisent désormais **l’outil Main natif**, avec ses règles de placement et Annuler/Rétablir. Le bouton à quatre flèches puis Diable/Livraison sélectionne directement le bon objet. On peut aussi le sélectionner avec Main. Les contrôleurs chargés sont prioritaires sur les exemplaires du prefab ; les positions sont réappliquées après le chargement du mobilier et restent portables dans les blueprints. Le contenu de livraison est conservé.

Pour les blueprints structurels du mod, une sauvegarde réussie ne déclenche plus l’annulation visuelle de toutes les modifications avant de quitter le créateur. L’herbe trouvée dans le blueprint Empty_T1 était déjà enregistrée ; le retour au bois provenait de cette annulation native de l’aperçu. Les revêtements des dalles natives sont aussi repris explicitement lors d’un import de blueprint. L’avertissement Unity causé par la construction d’un objet Building avec `new` est supprimé.

Compilation et API contrôlées ; déplacement et réouverture du blueprint restent à vérifier en partie.

## Correctifs maisons et logistique 0.8.2

- **Diable / livraison** : le bouton à quatre flèches de la sous-barre Construction ouvre deux choix. Choisir le point à déplacer, viser une surface libre au rez-de-chaussée dans la propriété, **R** pour tourner, cliquer pour poser. Clic droit annule et rétablit la position de départ. Après la pose, recliquer sur le choix Diable ou Livraison pour recommencer. Les objets natifs sont déplacés avec leurs colliders, points d’accès et contenu existant ; les livraisons ne sont pas supprimées. Les positions suivent Annuler/Rétablir, sauvegardes et blueprints.
- **Escalier d’origine avec palier** : la corbeille reconnaît aussi ses marches, dalles de palier séparées et rambardes de trémie. La suppression enlève l’ensemble depuis son étage de départ. Les dalles surélevées du palier sont désactivées, puis les emprises manquantes aux niveaux concernés sont rebouchées avec des dalles natives peinturables. Annuler rétablit l’ensemble d’origine.
- **Ombres fantômes** : le modèle global de maison servant uniquement aux ombres est désactivé quand son architecture est modifiée. Les plans de toiture servant uniquement aux ombres sont désactivés aux étages sans murs restants. Les murs conservés gardent leurs propres ombres, et les cartes d’ombres HDRP sont rafraîchies après une modification.

Les protections des appartements restent en place. Le déplacement du diable concerne son point de prise/retour ; il ne téléporte pas un diable déjà utilisé ailleurs. Compilation et références API contrôlées ; ces parcours ne sont pas encore observés en partie pour cette version.

## Escaliers droits et rambardes 0.8.1

Dans **Structures → Escaliers**, choisir l’escalier avec palier existant ou un escalier droit de **1 m, 1,5 m, 2 m ou 3 m** de largeur utile. Le modèle droit reprend les marches, parois et rampe de collision du T6 vanilla : la longueur est conservée (environ 6 m), la largeur est ajustée transversalement et la hauteur rejoint le niveau supérieur existant. Les dimensions de contrôle incluent aussi les parois latérales.

Une autre sous-barre propose **bois à barreaux verticaux**, **métal à lisses horizontales** et **verre à poteaux métalliques**. Elle concerne les escaliers droits et les rambardes séparées de 2 m. Le modèle avec palier conserve ses rambardes vanilla. Les panneaux de verre inclinés conservent leurs montants verticaux. R tourne la structure de 90°.

La largeur, le modèle et le style sont conservés dans les sauvegardes, blueprints et actions Annuler/Rétablir. Les anciens escaliers et rambardes gardent leur modèle initial. Compilation/API contrôlées séparément du comportement en partie, qui reste à observer.

## Maisons : construction 0.8.0

La distinction utilise l’identité native de maison, pour **tous les modèles et toutes les variantes**, sans liste de numéros T autorisés. Les parties communes et périmètres des appartements restent protégés.

- **Mur extérieur épais** : quatrième choix du bouton Mur, avec le module de façade vanilla. La grille de 0,5 m et les diagonales restent disponibles. Le mur doit longer un sol existant.
- **Démolition** : les façades, fenêtres et portes d’origine deviennent supprimables dans les maisons. « Tout détruire » inclut leurs murs extérieurs, structures ajoutées et mobilier à l’étage courant ; le dialogue indique ce périmètre. Les autres étages sont conservés.
- **Portes** : encadrement vide double de 2 m et module de garage vanilla de 6 m. Le garage nécessite une maison et un mur extérieur de 3,5 m de haut.
- **Escaliers et structures** : nouveau bouton avec escalier vanilla complet, palier séparé de 2 × 2 m et rambarde droite de 2 m. **R** tourne de 90°. Pour le palier, **Page précédente / Page suivante** règle sa hauteur par pas de 25 cm, initialement 1,75 m.
- Un escalier exige un étage supérieur existant et une emprise libre. Le module avec palier occupe environ 6 × 8 m. Une trémie est découpée dans les dalles supérieures. Cette commande ne crée pas un étage supplémentaire.
- Les marches et le dessus des paliers acceptent les revêtements de sol via leurs surfaces natives. La corbeille supprime aussi les structures ajoutées. Toutes ces modifications suivent Annuler/Rétablir, sauvegardes et blueprints.

Ces nouveaux parcours n’ont pas encore été observés en session de jeu.

## Utilisation

Ouvrez l’éditeur intérieur, puis l’icône **Construction**. Une sous-barre reprend les dimensions, le fond gris semi-transparent et la sélection de la barre vanilla. Les outils sont représentés par des icônes ; leurs noms et consignes apparaissent dans les infobulles natives au survol. Recliquez sur Construction ou sélectionnez un outil natif pour revenir aux commandes habituelles.

- **Mur** : faites glisser sur la grille de **0,5 m**. Le tracé choisit un mur horizontal, vertical ou **diagonal à 45°** selon la direction du glissement. Un demi-segment droit mesure 0,5 m ; un pas diagonal de 0,5 × 0,5 m mesure environ 0,71 m. Maintenez **Maj** pour tracer les quatre côtés d’une pièce rectangulaire. Les segments déjà présents sont réutilisés, avec leurs ouvertures ; seules les portions manquantes sont ajoutées. Clic droit annule le tracé.
  - Choisissez **pleine hauteur**, **muret de 90 cm** ou **muret avec tablette** dans la sous-barre. La tablette fait 60 cm de profondeur et 6 cm d’épaisseur ; elle reste centrée comme dans l’aperçu. Utilisez **Floor tool** sur la tablette pour appliquer un revêtement de sol indépendamment du mur. Le demi-mur conserve l’échelle de texture du modèle pleine hauteur : il est découpé à 90 cm, sans compression verticale de son papier peint. Les deux murets suivent la même grille et les diagonales ; ils sont enregistrés, sélectionnés, démolis et annulés comme les autres murs. Ils ne reçoivent pas de porte ni de fenêtre.
- **Porte** : une seconde sous-barre présente les types. Choisissez-en un, puis cliquez une cloison intérieure simple vanilla ou ajoutée. Les ouvertures ajoutées peuvent ensuite être remplacées.
  - **Vide · 1 m** : encadrement intérieur sans battant.
  - **Battante · 1 m** : porte vanilla automatique ; recliquez avec ce type sélectionné pour inverser son sens.
  - **Double · 3 m** : module commercial vanilla avec deux battants fixes ouverts. Nécessite trois mètres de cloisons intérieures consécutives, vanilla ou ajoutées ; cliquez l’une d’elles. La largeur reste de 3 m et la hauteur du module est ajustée à celle des cloisons. Le passage et le mobilier sont contrôlés, sans refus supplémentaire lié aux volumes des battants fixes ; recliquez la double porte pour inverser son côté d’ouverture. Repasser à un type de 1 m rétablit les deux cloisons latérales.
- **Fenêtre** : choisissez un modèle dans la sous-barre puis cliquez un mur extérieur simple. Le modèle actuel reste disponible dans **Classique**. Les quatre choix supplémentaires reprennent les fenêtres vanilla : **six carreaux** (largeur 3 m, mur de 3,5 m), **baie double** (4 m, mur de 3,5 m), **pleine hauteur** (4 m, mur de 4,5 m), **baie à traverse** (4 m, mur de 3,5 m). Les dimensions de ces quatre modèles sont conservées ; une hauteur incompatible est signalée. Recliquez avec le même modèle pour l’inverser, ou choisissez un autre modèle pour remplacer une fenêtre ajoutée si l’espace est disponible. Démolir rebouche la fenêtre. Le modèle, Annuler/Rétablir et les blueprints conservent la modification.
- **Démolir** : la corbeille ouvre les commandes Pinceau, Cloisons intérieures, Murs et mobilier de l’étage, Raser l’étage et Vider le terrain. Le pinceau accepte le clic/glisser ; Maj sélectionne un pan sans tourner dans les angles. Les suppressions groupées demandent une confirmation native et forment chacune une action Annuler/Rétablir. Raser l’étage et Vider le terrain sont réservés aux maisons ; piscine, extérieurs fixes, diable et livraison restent en place. En ville, descendez au rez-de-chaussée avant de raser. Les protections des appartements et les règles natives de vente des meubles restent appliquées.
- Les portes et fenêtres acceptent aussi les murs diagonaux à 45°, avec les mêmes règles : portes sur cloisons intérieures, fenêtres sur murs extérieurs identifiés par le jeu, protections du hall conservées. Les largeurs sont mesurées le long du mur, sans étirer les ouvertures ; les portions restantes sont conservées. Deux demi-segments droits peuvent recevoir une porte de 1 m.
- Le bouton natif de visibilité conserve ses trois modes. Papier peint, objets muraux, Annuler, Rétablir et Appliquer utilisent les mécanismes de l’éditeur.
- **Peinture avec Maj** : maintenez Maj et cliquez pour peindre le pan de mur pointé en entier dans la pièce, jusqu’aux angles et cloisons qui le délimitent. Seule cette face du mur est concernée. Sur le sol, Maj + clic remplit toute la pièce délimitée par les murs actuels, même avec plusieurs anciens revêtements. Relâchez Maj pour reprendre le pinceau habituel. Les grands modules natifs qui traversent une nouvelle cloison ont des faces peignables séparées ; leurs coordonnées de texture et leurs éléments fixes de façade sont conservés.
- **Sol** : les nouvelles cloisons et leurs ouvertures délimitent les pièces pour le Floor tool natif. Le glissement reste dans la pièce de la première dalle cliquée, dans les deux directions. Après suppression d’une cloison vanilla, ses anciennes limites sont retirées du réseau des dalles ; le remplissage groupé peut couvrir toute la pièce réunifiée, même avec plusieurs anciens revêtements. La construction, la démolition et Annuler/Rétablir mettent à jour les liens ; quitter le bâtiment rétablit les liens d’origine. Les murs encore présents et le hall restent des limites. Les dalles natives de 1 m traversées par un mur sont découpées en surfaces et colliders distincts, y compris en diagonale et sur la grille de 0,5 m. Chaque portion garde sa peinture et ses coordonnées de texture ; son prix suit sa surface. Les portions se reconnectent après démolition, et les portions de même revêtement se réunissent à la reconstruction suivante. Les identifiants de peinture sont conservés pour Annuler/Rétablir et les sauvegardes.

L’outil ajoute des cloisons, portes et fenêtres. Les nouvelles fenêtres se posent uniquement sur les murs extérieurs identifiés par le jeu, y compris les sections extérieures déjà modifiées avec ce mod. Les anciennes fenêtres enregistrées restent chargées lorsqu’un module compatible existe.

La pose d’une ouverture vanilla remplace seulement les modules simples concernés ; les portions restantes sont reconstruites avec leurs peintures et leur caractère extérieur. Les UUID sources et les suppressions sont sauvegardés ensemble ; Annuler rétablit les modules originaux. Les murs de périmètre et du hall restent protégés contre les portes et la démolition ; les jonctions intérieures restent supprimables. Les murs extérieurs simples avec leur relief de façade de 0,375 m sont acceptés ; leur alignement utilise l’axe de construction natif, sans être décalé par ce relief. Les portions extérieures reconstruites conservent un modèle de façade et son orientation. La 0.5.7 reprend aussi les matériaux fixes de façade, absents du catalogue de peinture natif : brique extérieure et peinture intérieure restent distinctes. Les anciennes fenêtres sont reconstruites avec cette correction au chargement.

Le ciblage cherche la surface de mur la plus proche parmi les impacts et consulte sa géométrie de peinture native, même lorsque l’outil de peinture n’est pas sélectionné. Les colliders sans surface associée ne bloquent plus le clic. Clic et Ctrl + glisser utilisent ce même ciblage. Les battants natifs sans collider physique restent sélectionnables. La 0.5.4 ajoute une sélection des triangles du maillage sur les deux faces lorsque les colliders ne répondent pas.

Dans Construction, **Ctrl + clic/glisser** passe temporairement en démolition : les sections ajoutées et les modules d’origine survolés sont marqués en rouge et la modification est appliquée au relâchement de la souris. Une ouverture est rebouchée au premier geste ; un mur plein est retiré. Un clic droit annule le geste. Chaque tracé forme une seule action Annuler/Rétablir ; relâcher la souris sur l’interface annule le tracé. Ctrl prime sur Maj. Les touches gauche et droite fonctionnent.

La fusion réutilise les murs ajoutés et les modules vanilla droits qui couvrent complètement le segment sur le même alignement, au même étage et avec une hauteur suffisante. Les murs natifs conservent leurs instances, leur peinture et leurs portes. Un chevauchement incomplet ou décalé reste refusé. Chaque tracé est limité à 64 mètres de murs, périmètre compris.

La construction est gratuite. La peinture utilise les tarifs, gestes et actions réversibles du jeu. Les nouvelles surfaces sont ajoutées à son état initial de peinture sans remettre à zéro les prix de la session. Le système de visibilité reste celui du jeu.

Les bâtiments dont le plan contient des modifications d’Inside Wall Editor sont exclus du service de designer d’intérieur, pour les aménagements du jeu comme pour les blueprints. Un message explique cette restriction. Retirer toutes les cloisons et anciennes modifications de fenêtres, et annuler les suppressions de murs d’origine, rétablit l’accès au service. Une intervention commandée avant la modification est suspendue sans paiement ni remplacement du mobilier ; elle peut être annulée dans le menu habituel.

## Blueprints depuis le menu principal

La construction est intégrée au créateur de blueprints du menu principal, avec les mêmes outils, raccourcis et types de portes. Ce mode utilise un espace de travail temporaire indépendant des sauvegardes de ville. Changer de variante ou quitter le créateur réinitialise cet espace ; Annuler/Rétablir restent les actions de l’éditeur natif.

L’enregistrement local conserve les fichiers natifs `Metadata.json`, `Layout.json` et `Thumbnail.png` dans `%USERPROFILE%/AppData/LocalLow/Hovgaard Games/Big Ambitions/Blueprints/<nom>/`. Une section versionnée `InsideWallEditor` de `Layout.json` contient les cloisons, types de portes, anciennes fenêtres et UUID des murs d’origine supprimés. La peinture reste dans les données natives du layout ; les UUID des surfaces ajoutées sont convertis à l’export puis adaptés à l’adresse de destination à l’import. Aucune adresse de la partie ni donnée d’un autre bâtiment n’est exportée par cette section.

Le jeu téléverse le dossier du blueprint lorsqu’on utilise sa commande de publication Steam Workshop. Cette section voyage donc avec le plan, sans DLL ni modèle du jeu. **Enregistrer localement ne publie rien.** Le destinataire doit disposer d’Inside Wall Editor **0.5.8 ou plus récent pour les nouveaux modèles de fenêtres**, activé, et utiliser la même taille/variante de bâtiment. Un ancien blueprint enregistré sans cette section ne permet pas de retrouver les murs : le réenregistrer depuis l’intérieur modifié avec cette version.

En ModsLocal, le mod déclare un identifiant portable `InsideWallEditor`, reconnu dans la bibliothèque par le mod lui-même, au lieu de publier le chemin absolu que le jeu emploie comme identité des mods locaux. Si cette DLL est ultérieurement distribuée sur le Workshop, les nouveaux enregistrements utiliseront l’identifiant Steam fourni par le chargeur. Le mod lui-même doit être distribué séparément ; publier un blueprint ne le publie pas et ne l’installe pas automatiquement. Les dépendances inconnues provenant d’autres mods locaux restent signalées.

L’installation du blueprint par le service natif enregistre les structures dans les données de la ville et les reconstruit à l’entrée dans le bâtiment. La protection existante reste active pour une destination dont les murs ont déjà été modifiés : elle évite que le service écrase ces modifications.

Compilation et contrats d’API contrôlés pour la 0.5.8 ; parcours interactif créer → enregistrer → rouvrir → installer et téléchargement Workshop non vérifiés pour cette version.

## Réutilisation vanilla

Les cloisons et cadres sont des instances de modules natifs : maillages, matériaux, grilles, colliders et surfaces peinturables sont conservés. La porte battante utilise `DoorController` ; la double porte conserve ses battants fixes ouverts. Les cloisons, ouvertures et escaliers conservent leurs maillages natifs. Les paliers séparés et rambardes droites utilisent des volumes simples avec les matériaux du jeu. Le chargement des anciennes fenêtres conserve leurs modules et shaders natifs.

Depuis la 0.5.2, les angles en L entre murs droits utilisent un raccord en biseau. Les extrémités des deux maillages natifs sont ajustées sur un plan commun dans des copies temporaires ; les sous-maillages, UV, matériaux et UUID sont conservés. Les deux pièces croisées des anciennes versions ont été supprimées. Les contacts en T et en croix conservent leur mur traversant. Les copies sont libérées et les maillages d’origine restaurés lors d’Annuler, de la reconstruction et du changement de bâtiment.

Le code propre au mod gère le geste de construction, les identités des éléments ajoutés, leur sauvegarde, les actions réversibles et les obstacles de navigation nécessaires pour les ajouts dynamiques. Les passages supprimant un mur d’origine relient les zones de navigation précalculées lorsque du sol navigable existe des deux côtés et que le passage est libre. Annuler retire ces liens. Lorsqu’un escalier ou palier est ajouté dans une maison, le mod reconstruit uniquement la surface de navigation de cette maison à partir des colliders courants et des trémies. Les données natives d’origine sont restaurées au départ ; aucun asset du jeu n’est modifié.

La protection du service de designer utilise quatre interceptions Harmony, chargées et retirées avec le mod : sélection du bâtiment, confirmation, création de commande et intervention. Elle réutilise le fournisseur Harmony qui intercepte déjà la méthode concernée lorsqu’il existe, pour préserver les autres mods.

## Compatibilité des anciennes préversions

Les schémas 1 à 15 sont lus et migrés vers le schéma 16, qui conserve le module vanilla d’origine des sections remplacées et traite les murs anciens comme pleine hauteur. Les blueprints exportent le schéma 12 de leur extension ; les extensions 1 à 11 restent lisibles. Les UUID des murs d’origine supprimés sont enregistrés séparément, sans détruire les objets natifs ; Annuler les réactive à l’identique. Les portes existantes restent des portes battantes, avec leur orientation et leur identité. Le type de porte et son emprise sont sauvegardés et suivent Annuler/Rétablir. Les positions, identités de peinture et anciennes ouvertures sont conservées. Les nouveaux tracés suivent les intersections à demi-mètre des modules vanilla ; les murs déjà sauvegardés ne sont pas déplacés. Les anciennes fenêtres d’un mètre utilisent un module natif ajusté à leur ancien encombrement. Le bouton Fenêtre utilise les largeurs natives de 2 et 4 m et refuse les nouvelles poses intérieures depuis la 0.5.4. Les fenêtres intérieures enregistrées dans une ancienne version sont conservées et restent supprimables.

Les anciennes découpes de fenêtres sans module complet équivalent restent conservées dans les données et ne sont pas appliquées approximativement. Depuis la 0.5.3, les grands ensembles complexes sont à nouveau protégés. Les suppressions de ces ensembles enregistrées par la 0.5.2 sont conservées dans les données mais ignorées au chargement : le module natif est rétabli. Les portes restent supprimables.

## Reconstruction locale

Utilisez le [SDK officiel Big Ambitions](https://github.com/hovgaardgames/bigambitions) avec Unity 2022.3.62f2 et une installation Steam du jeu. Placez ce dépôt dans `Assets/Mods/InsideWallEditor` du projet SDK. À l’ouverture du SDK, suivez l’assistant pour importer les DLL du jeu. Ouvrez **Big Ambitions → Mod Builder**, sélectionnez **Inside Wall Editor**, puis **Build & Install** pour compiler et installer le mod localement.

La dépendance fournie, `Dependencies/InsideWallEditor.Harmony.dll`, est une adaptation de Harmony 2.4.2 sous licence MIT. Son SHA-256 pour la 1.0.0 est `c2ccb9c7c0669e990c6341bc4186f46dbb87a8b0ee36bedb101fd0935a56f431`. La recette de préparation est dans `tools~/prepare-harmony.ps1`. Les modèles, matériaux et composants natifs sont chargés depuis le jeu installé.

## Corrections 0.5.8

Le contrôle bloquant des volumes de battants fixes a été retiré ; les contrôles de passage, de mobilier et d’objets muraux restent actifs. Les suppressions et portes de périmètre autorisées à tort par les anciennes versions sont rétablies au chargement ; les fenêtres extérieures restent conservées. Reboucher une fenêtre de périmètre restaure les modules originaux quand ils ne portent plus de fenêtre. La copie de peinture utilise les directions mondiales déjà calculées par le jeu ; le matériau réel de la face extérieure est repris après la peinture sauvegardée pour conserver la brique de façade.
