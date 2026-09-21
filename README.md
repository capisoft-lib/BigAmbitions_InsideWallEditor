# Inside Wall Editor 0.2.2 preview

Inside Wall Editor adds a structural construction panel to the native Big Ambitions interior designer.

## Current test scope

- Build one-metre, grid-aligned interior partition walls by dragging on the floor.
- Replace a mod wall cell with a full-width open doorway or a fixed transparent window.
- Cut one or more transparent physical windows into compatible rectangular vanilla and InsideYourBoat walls.
- Demolish a door or window back to a solid wall on the first click, then remove that mod-owned wall on the second click.
- Keep every native/default exterior building wall protected from demolition.
- Paint generated wall sections with the vanilla wallpaper tool.
- Place vanilla wall-mounted objects on the generated wall grids.
- Use the native Apply, Discard, Undo and Redo controls.
- Persist structures per stable building address. InsideYourBoat virtual addresses keep every boat independent.

Construction is free in this preview. Vanilla wall assets are never destructively edited: a native wall with windows is hidden only at runtime and restored when its last added window is removed or the mod unloads.

## Controls

1. Enter an apartment, business or InsideYourBoat cabin and open the native interior designer.
2. Select the new **BUILD / CONSTRUIRE** button in the native toolbar.
3. Choose Wall, Door, Window or Demolish.
4. Wall: hold the normal left click, drag across the floor grid, then release.
5. Door: click a wall created by this mod. The result is an unobstructed opening with only a ceiling header.
6. Window: click a wall created by this mod, or a compatible rectangular vanilla/InsideYourBoat wall.
7. Demolish: the first click on a door or window restores a solid wall. A second click removes that wall only when it was built by this mod.
8. A window cut into a native/default wall is removed on the first click, restoring the original wall. That restored native wall cannot be demolished.
9. Right-click cancels the current wall preview.
10. Return to the hand tool, then use the native wallpaper tool to paint the new walls.

The construction panel is enlarged to 520×550, with larger labels and controls. Its background, buttons, hover/press states and selected-mode highlight are copied at runtime from the native interior-editor toolbar, so it follows the actual vanilla visual assets instead of approximating them with custom colors. While a wall gesture owns the left button, the native interior camera pan is suspended and restored immediately on release or cancellation.

Before the first click, a bright non-colliding post and floor cross follow the snapped grid intersection. The post stays on the chosen start point while the wall is dragged.

Native-wall windows temporarily replace the selected rectangular wall with paintable frame sections around clear, double-sided glass. The source renderer and collider are restored by Demolish, Undo, Discard or mod unload. On an InsideYourBoat exterior wall, the existing exterior water remains visible through the opening; interior windows show the room on the opposite side.

## Safety behavior

Placement is rejected through existing walls, furniture, missing floor cells and the interior bounds. Door/window conversion and closing an opening are rejected while furniture or wall-mounted items occupy the selected section. Demolition can remove only cells owned by InsideWallEditor; native/default and exterior building walls are never removable. Native windows require a rectangular wall at least 1.2 metres wide and 2.2–6 metres high, with a safe frame around every opening. Save schema 2 migrates schema 1 data, remains bounded and loads fail-closed.

Rejected wall commits now show the exact category in the panel and write one address-redacted diagnostic line to `Player.log`.

## Runtime proof still required

Build and isolated tests do not prove the real in-game UI, HDRP glass, door passage, NavMesh carving, save/reload or compatibility with a particular furnished layout. Test first on a copied save.
