# Settings and help

- [Program settings](#program-settings)
- [Menus](#menus)
- [Shortcuts](#shortcuts)
- [Problems and solutions](#problems-and-solutions)

## Program settings

**File > Settings**

| Setting | What it does |
|---|---|
| **Counter-Strike 2** | The game's folder. **Find Automatically** asks Steam again |
| **UI scale** | The size of text and buttons, 70 to 200 % |
| **Frame rate** | How often the 3D view draws. **Monitor** follows your screen, a lower rate saves power |
| **Port** | The connection to Blender, 47615 unless you change it in the add-on too |
| **Textures** | See below |
| **Open the last item again** | Starts with the item you had open |
| **Update the program and the Blender add-on automatically** | Asks GitHub for a new version at every start and every 12 hours. **Check Now** asks right away |

The new version of the program is put in place when you close it. The add-on is only installed while Blender is closed.

### Textures

| Choice | What it means |
|---|---|
| **In the .blend** | Everything is in one file. It gets large |
| **In the .blend and a folder** | The same, plus copies in a folder. You can delete the copies at any time |
| **Only in a folder** | The .blend stays small and links to the folder. If you move or delete it, use **Repair Textures** in Blender |

The folder gets one subfolder per day, for example `2026-12-28`. **Ask every week whether to keep them** reminds you to clean up. **File > Saved Textures** shows all days with their size. **Delete Selected** moves days to the recycle bin.

## Menus

- **File:** choose or find the game, **Export FBX**, **Saved Textures**, **Settings**
- **Edit:** undo and redo, search, inspect and inventory links, **Send to Blender**, **Close Item**, **Log**
- **View:** the three tabs, **3D View**, **Fold the Editor**, **Inventory**, **Perfect World Versions**
- **Help:** **What's New**, **Project Page**, **Licenses**, **About CS2 Weapon Studio**

## Shortcuts

| Keys | What happens |
|---|---|
| Ctrl+Enter | Send to Blender |
| Ctrl+F | Search |
| Ctrl+V | Open an inspect link or an inventory link |
| Ctrl+C | Copy the item's inspect link |
| Ctrl+Z, Ctrl+Y | Undo, redo |
| F3 | 3D view on or off |
| Esc | Clear the search, or go one step back |
| Space | Play or stop the animation |
| F | Firing effects on or off (Viewmodel) |
| M | Sound on or off |
| Delete | Remove the selected sticker, charm or clip |

The mouse in the 3D view is described under [Items](items.md#3d-view).

## Problems and solutions

**The program says "Blender not connected".**
Check that Blender is open and the add-on is ticked under **Edit > Preferences > Add-ons**. In its preferences, **Link to the Desktop Program** has to be on, and the port has to match the program's. Blender has to be 5.3 or newer.

**The program says "Blender is busy".**
Blender is importing, rendering or showing a dialog. It answers when it is done.

**The program doesn't find Counter-Strike 2.**
Use **File > Choose Counter-Strike 2 Folder** and pick the folder that contains `game`.

**Send to Blender reports that the add-on is another version.**
Close Blender, then click **Update Add-on** or **Install Again** in **File > Settings**.

**The item is grey in Blender.**
The viewport is in Solid mode. Switch to Material Preview or Rendered.

**Everything disappears in Material Preview after a viewmodel import.**
A bug in 3.0.0. Click the small arrow next to the shading buttons at the top right of the viewport and set **Compositor** to **Disabled**. Renders are not affected.

**Something is pink.**
Its textures are missing. Click **Repair Textures** in the sidebar.

**The charm doesn't swing.**
Turn on **Physics**, then play the timeline from the first frame.

**The animation is too fast or too slow.**
Clips are made for the frame rate you chose under **FPS**. Set the scene to the same rate, or send the item again.

**The molotov or the Butane Buddy looks wrong in EEVEE.**
Their glass needs **Render Properties > Raytracing**.

**The wear stops before 1.**
The skin can't be more worn in the game. Turn off **Keep in float range**, or click the lock in Blender.

**The inventory can't be read.**
It has to be public. If Steam asks for a pause, the program tries again by itself.

**Installing the add-on's zip fails.**
Restart Blender first. The old version keeps a file locked.

**Something else is wrong.**
Open **Edit > Log**, tick **Only problems** and copy the text into an [issue on GitHub](https://github.com/lollpdesu/cs2-weapon-studio-blender/issues). Say what you clicked before it happened. Your user name, Steam links and inspect links are taken out of the log.
