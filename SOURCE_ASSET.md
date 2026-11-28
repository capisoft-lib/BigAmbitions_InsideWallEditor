# Architecture native — provenance 0.3.1

Audit reproductible : `tools~/audit-vanilla.py`. Il parcourt les 17 scènes listées par BuildSettings et les 65 bundles du groupe buildingstructures, dont 56 préfabriqués de bâtiments. Les scènes sont inventoriées par hiérarchie ; les composants, colliders, paramètres de hauteur et matériaux des structures sont inspectés en détail. Aucun mesh, shader ou texture n’est exporté dans le mod.

| Usage | Source native | Mesh / composant |
| --- | --- | --- |
| Cloison 3,5 m | BuildingStructureT1 | SM_Partition_1x3.5 |
| Cloison 4,5 m | BuildingStructureA1 | SM_Partition_1x4.5 |
| Encadrements intérieurs | T1 / A1 | SM_Partition_Door_1x3.5 / 1x4.5 |
| Battant et déclencheur | T1/FirstFloor/PerimeterWalls/Outside Door Frame 1x3.5/OutsideDoor | DoorController + InsideDoor |
| Fenêtre de 2 m | T1 | SM_Perimeter_Window_2x3,5 |
| Fenêtre de 4 m, hauteur 3,5 m | T1 | SM_Perimeter_BigWindow_V1_4x3,5 |
| Fenêtre de 4 m, hauteur 4,5 m | N1 | SM_Partition_LuxuriouWindow_NewYork Windows_4x4.5 |

Chargement via `BuildingManager.BuildingSizeResolver.LoadBuildingAsync`. Le résolveur natif possède et met en cache les handles ; le mod ne les libère pas à sa place.

`WallsVisibilityHelper.ToggleWalls` fixe `_WallsVisibility` à 1, 0,5 ou 0. Le shader natif combine ce réglage avec la caméra, `_heightLevel`, `_CurrentLevelHeight`, `_HeightCut_Min_Max`, `_IsExteriorWall` et les paramètres de porte. `InteriorElement` initialise les matériaux et les deux faces peinturables ; `DoorController` gère l’animation, l’occupation du déclencheur et `_isDoorOpen`. Le mod conserve ces responsabilités natives.

Les structures à deux étages utilisent en plus `MultipleHeightsBuildingController` et `GlobalEvents.onCurrentHeightChanged` : seuls les ajouts du mod sont activés selon l’étage, sans modifier le réglage global des murs. Les colliders de peinture, les colliders physiques et les grilles de mobilier sont distincts et doivent rester ceux du module.

Les `WallGrid` ajoutées sont inscrites dans `BuildingGrid.wallGrids` ou `BuildingGridWithDifferentHeights.wallGridsByHeight`, puis retirées par identité à la destruction. Les outils natifs pilotent ensuite leur affichage. Les baies sans grille native restent sans grille ; aucun accrochage artificiel n’est autorisé sur le verre.

Attention aux noms des meshes : `SM_Perimeter_4x3.5` fait en réalité environ 6 m de large avec une origine décentrée dans le bâtiment T1 (ensemble de garage). Il ne peut pas être remplacé par une fenêtre de 4 m. L’audit des 56 bâtiments n’a trouvé aucun mur plein individuel compatible avec un échange direct ; en 0.3.1, ces modules ne servaient donc qu’aux anciennes constructions. Depuis 0.5.4, les nouvelles fenêtres remplacent plusieurs sections droites compatibles, avec restauration des portions restantes.

Le banc `tools~/validate-native.ps1` importe des copies des DLL du jeu afin que Unity désérialise aussi les classes imbriquées de peinture. Il retire uniquement les attributs de démarrage global de ces copies pour isoler les composants du démarrage Steam/saisons/sauvegarde. Les méthodes natives, les bundles, le DLL du mod et les fichiers du jeu installé ne sont pas modifiés. Ce banc ne remplace pas une validation en partie réelle.

## Types de portes — 0.4.0

L'interface charge son style depuis la section native du bouton `ToolName.Wall` : fond `Background` avec ses marges, sprite de sélection, séparateurs, dimensions et état du bouton. Elle conserve l'échelle du canvas en ancrant les sous-barres au bouton ajouté. Les pictogrammes sont des traits UGUI ; les infobulles sont des `BasicTooltip` du jeu. Les sprites du jeu ne sont pas livrés dans le mod. `tools~/capture-toolbar-style.py` extrait trois styles et les icônes sources uniquement sous le répertoire temporaire système pour rendre le banc de validation avec les vrais sprites ; ces exports ne doivent jamais être empaquetés.

- Encadrement vide de 1 m : mêmes `SM_Partition_Door_1x3.5` / `SM_Partition_Door_1x4.5`, sans `DoorController` ni battant.
- Porte battante de 1 m : assemblage existant, animé par le contrôleur natif.
- Double porte ouverte de 3 m : `BuildingStructureC1/PartitionWalls/Inside Double Door`, mesh `SM_Partition_DoubleDoor_3x4.5` et battants `SM_Doubledoor270A/B`. Ce module n'a pas de `DoorController` : ses battants restent ouverts comme dans le jeu. Depuis la 0.4.1, sa hauteur est ajustée à celle du mur en utilisant la hauteur réelle du donneur (4,5 m) ; les colliders, battants et contrôles de dégagement suivent cette même échelle.

La double porte remplace trois cellules ajoutées consécutives, en privilégiant le centrage sur la section sélectionnée, puis l'un des deux placements latéraux si nécessaire. Les ouvertures voisines et les murs du bâtiment ne sont pas absorbés. Repasser à un type simple rétablit les deux cellules latérales ; Démolir rétablit les trois cellules pleines. Les objets muraux, le mobilier et les murs traversant l'ouverture bloquent la modification.

Les portes d'entrée de façade, d'ascenseur et de camion ne sont pas des variantes de l'encadrement intérieur de 1 m. Aucune façade n'est retaillée pour les adapter. Le catalogue frais des modèles animés et matériaux figure dans `native-door-catalog.json` des preuves 0.4.0.

Maj trace un périmètre rectangulaire sur la grille. La fusion conserve les cellules existantes (y compris les anciennes coordonnées entières et les ouvertures larges) et les modules natifs droits couvrant les portions concernées ; les originaux ne sont pas redimensionnés. Les contrôles de recouvrement utilisent l'axe, l'étage, la hauteur native et la couverture complète du segment. Seules les portions manquantes entrent dans la nouvelle action réversible. Ctrl sélectionne les sections ajoutées traversées par le pointeur, avec un aperçu rouge et une validation unique au relâchement. La touche est lue via le système d'entrée Unity déjà utilisé par le jeu ; aucune combinaison globale n'est interceptée hors de Construction.

Le banc `validate-native.ps1 -ConstructionInputOnly` permet de recontrôler la fusion avec les vrais modules et les sous-barres sans refaire l'audit complet des bâtiments. Ses preuves sont rangées séparément dans `v0.4.0-construction-input`.

## Corrections 0.4.1

`NativePaintBaseline` complète uniquement les entrées absentes de `InteriorElementTool.OriginalInteriorElementsData` après l’ajout de surfaces. Les entrées existantes gardent leur prix initial de session. Le pinceau natif peut terminer son action et persister les matériaux.

`NativeWallRemoval` désactive les modules pleins d’origine sans détruire leurs composants ni modifier les assets. Le schéma 6 conserve leurs UUID ; les actions natives d’annulation restaurent les instances. Les assemblages complexes (notamment le garage T1 dont la largeur ne correspond pas au nom) et les entrées sont exclus. Les passages entre sols navigables existants utilisent des liens réversibles qui ne traversent pas un autre mur physique.

`validate-native.ps1 -RepairOnly` exerce le pinceau natif complet, la sérialisation des matériaux, les trois hauteurs de double porte et la suppression/restauration avec passage sur le NavMesh.

## Modèles de fenêtres sélectionnables — 0.5.8

| Choix | Donneur | Mesh natif | Largeur / hauteur du mur |
| --- | --- | --- | --- |
| Six carreaux | T1 | SM_Perimeter_Window_4x3.5 | 3 / 3,5 m (le nom annonce à tort 4 m) |
| Baie double | T1 | SM_Perimeter_BigWindow_V1_4x3,5 | 4 / 3,5 m |
| Pleine hauteur | N1 | SM_Perimeter_LuxuriouWindow_4x4.5 | 4 / 4,5 m |
| Baie à traverse | T10 | SM_Perimeter_BigWindow_V2_4x3,5 | 4 / 3,5 m |

Le choix Classique conserve la sélection antérieure (cintrée basse ou quadrillée haute). La façade du modèle N1 occupe le sous-maillage 0, l’intérieur peignable le sous-maillage 2 ; le transfert de finition distingue ces indices du verre (3) et du cadre (4). Les variantes explicites gardent leurs dimensions natives et ne peuvent être posées sur une hauteur de mur incompatible. Chaque variante a son identité de peinture, pour éviter de réappliquer les indices d’un autre mesh lors d’un changement de modèle.

## Demi-segments et diagonales — 0.6.0

Les nouveaux tracés utilisent une grille de 0,5 m et quatre orientations canoniques (X, Z, X+Z, X−Z). Les modules Partition natifs sont ajustés en longueur, puis orientés ; épaisseur, sous-maillages, peinture et composants natifs sont conservés. Un pas diagonal mesure √0,5 m, soit environ 0,707 m. Les jonctions à deux branches utilisent également leur bissectrice pour les angles de 45° et 135°.

Le champ `half` et les axes 2/3 sont sauvegardés au schéma 9 ; les anciennes longueurs et identités ne changent pas. Les clés d’occupation décrivent des demi-pas, y compris pour les anciens murs de 1 m. Les ouvertures droites consomment les demi-segments nécessaires sans réduire leurs dimensions natives. Les ouvertures sur diagonale sont refusées explicitement.
