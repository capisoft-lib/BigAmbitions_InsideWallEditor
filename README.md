# Inside Wall Editor 1.0.3 · access and construction preview

[Français](releases~/1.0.0/README.fr.md) · [Subscribe on Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3847394987) · [Buy me a coffee](https://buymeacoffee.com/capitaine)

Inside Wall Editor adds a **Construction** toolbar to the Interior Designer and Blueprint Creator in *Big Ambitions*. Use it to divide an apartment into rooms or rebuild a Hamptons house from the ground floor up.

![A rebuilt T1 house with a staircase and an open upper floor](releases~/1.0.0/gallery/02-two-storey-house.jpg)

## Build your first room

1. Subscribe on Steam Workshop, enable **Inside Wall Editor** in the game, then open the Interior Designer or the Blueprint Creator.
2. Select **Construction**. Drag to draw a wall, or hold **Shift** and drag to outline a rectangular room. Walls snap to a 0.5 m grid and support 45° diagonals.
3. Choose a doorway and click a compatible wall to place it. Use the game’s paint tool to finish each side. Construction is free. Painting uses the game’s usual prices.
4. To share your layout, save the blueprint under a new name. Other players need the mod enabled and a building of the same size and variant.

## Check a route

Select **Routes** or press **N** in Construction, then point to the floor. Green arrows lead to a usable exit or stair landing. Red crosses mark detected obstructions. Red hatching marks areas without a route. A detached house blueprint uses the edge of its plot as the destination.

Drag a wall to see its length, or hold **Shift** to see a room's dimensions. A red section indicates where placement fails. You can finish an empty room and add its door next. The editor checks for a blocked last exit and for people who would be trapped. It repeats these checks on Undo and Redo. Route previews use half-metre samples and depend on the available floor and navigation data. Verify tight passages after furnishing.

**Trajets** — Dans Construction, appuyez sur **N** et survolez le sol. Les flèches vertes mènent à la sortie ou à l’escalier. Les croix rouges indiquent les obstacles détectés et les hachures signalent une zone sans accès. Sur le plan d’une maison sans portail, le trajet se termine en bordure de parcelle. Une pièce vide peut être fermée avant d’y ajouter une porte. Vérifiez les passages étroits après avoir posé les meubles.

## Shops

Open **Construction → Door → Move Door**. Click the leaf or frame of an interior door, then a clear partition of the same height on the same floor. Keep both approaches clear of furniture. The editor checks the doorway and fills in the old opening. Right-click to cancel, or use the designer’s Undo to reverse the entire move. To remove an original toilet door and its frame together, use the demolition tool.

Use **Window → Move Window** for windows placed with the mod. Pick the window, then a plain exterior wall of the same height. Street entrances, shopfront assemblies and exit zones stay in place.

**Magasins** — Dans **Construction → Porte → Déplacer la porte**, cliquez sur le battant ou le cadre, puis sur une cloison libre de même hauteur au même étage. L’ancienne ouverture se referme. Le clic droit annule la sélection. L’outil de démolition retire aussi le battant des toilettes. Pour les fenêtres posées avec le mod, utilisez **Fenêtre → Déplacer la fenêtre** et choisissez un mur extérieur compatible. Les entrées sur rue et les vitrines intégrées restent fixes.

## Apartments and houses

In an **apartment**, you can add full-height partitions, half walls and countertops, fit doors, and change windows on compatible exterior walls. Hold **Ctrl** and drag to demolish wall sections. Apartment boundaries and shared hallways stay protected.

To move a window you placed with the mod, select **Move Window** in the Window toolbar. Click the window, then a compatible exterior wall of the same height. The old opening closes automatically.

In a **Hamptons house**, you can move exterior walls, lay floor tiles on the ground and upper levels, and connect them with a staircase. Use the game's **Floor** tool to apply a finish to the new tiles on either level. Placing stairs cuts an opening in the floor above. You can also place landings and railings, move the delivery zone, and reposition the hand truck pickup point. The street view still shows the original house exterior.

You can hang ceiling lights on the ground floor under the upper-floor tiles you build, including in a garden extension. Move the light before removing its support or cutting a stairwell there.

If a piece of furniture blocks a doorway, move it away before retrying Undo or Redo. Loading another structural blueprint in the same room starts a new edit history. A rejected blueprint leaves the current history available.

The sixteen **empty plot blueprints**, `Empty_T1_Clean` through `Empty_T16_Clean`, are available separately on the Workshop. With the mod enabled, each opens as a cleared plot with its pool and fixed outdoor features where present. If you open one without the mod, the game warns you about the missing dependency. Continuing loads the original house. Enable the mod and reopen the original blueprint to get the empty plot back.

## Build from source

1. Open the [official Big Ambitions modding SDK](https://github.com/hovgaardgames/bigambitions) with Unity **2022.3.62f2**. Follow its setup prompts to import the game assemblies from your Steam installation.
2. Clone this repository into `Assets/Mods/InsideWallEditor` inside the SDK project.
3. In Unity, open **Big Ambitions → Mod Builder**, select **Inside Wall Editor**, then choose **Build & Install**.

The mod loads building models and materials from the installed game. Its bundled Harmony 2.4.2 dependency is covered by the [Harmony MIT license](Harmony.LICENSE).

Compatible with Big Ambitions build **3682**. From an edited Hamptons villa, click the street once to walk through the gate to the selected spot. The in-game interface supports English and French.
