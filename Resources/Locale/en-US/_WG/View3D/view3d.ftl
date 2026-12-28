ui-options-wg-view3d = 3D View

cmd-wg_view3d_picktest-desc = Checks that the game can click everything the 3D view draws.
cmd-wg_view3d_picktest-help = Usage: wg_view3d_picktest to check everything on screen, or wg_view3d_picktest <x> <y> to list what is under one pixel of the game view.
cmd-wg_view3d_picktest-off = The 3D view is not on.
cmd-wg_view3d_picktest-game = A click there goes to { $name } ({ $entity }). Everything drawn under that pixel, nearest first:
cmd-wg_view3d_picktest-game-none = A click there goes to nothing. Everything drawn under that pixel, nearest first:
cmd-wg_view3d_picktest-unclickable = { $name } ({ $entity }) is drawn but cannot be clicked. It has no Clickable component.
cmd-wg_view3d_picktest-nothing = Nothing stands under that pixel. The mouse is on the floor there.
cmd-wg_view3d_picktest-at = { $place }. { $name } ({ $entity }), { $kind }
cmd-wg_view3d_picktest-covered = { $name } ({ $entity }) could not be picked. { $blocker } was in front of it at every point tried.
cmd-wg_view3d_picktest-hollow = { $name } ({ $entity }) could not be picked. None of the points tried on it is solid.
cmd-wg_view3d_picktest-summary = { $drawn } things drawn, { $missed } could not be picked.

cmd-wg_view3d_placetest-desc = Starts placing an object the way the entity spawner does, to check the placement ghost in the 3D view.
cmd-wg_view3d_placetest-help = Usage: wg_view3d_placetest <object id> to start placing, or wg_view3d_placetest alone to stop.
cmd-wg_view3d_placetest-hint = object id
cmd-wg_view3d_placetest-started = Placing { $id }. Move the mouse over the game view. Run wg_view3d_placetest alone to stop.
cmd-wg_view3d_placetest-stopped = Stopped placing.
