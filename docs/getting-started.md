# Getting started

You need Windows, Counter-Strike 2 and Blender 5.3 or newer.

## Install the program

1. Download `CS2WeaponStudio.exe` from the [latest release](https://github.com/lollpdesu/cs2-weapon-studio-blender/releases/latest).
2. Put it in a folder of its own, for example `Documents\CS2 Weapon Studio`. There is no installer. The program updates itself in this folder, so it has to be one you can write to.
3. Start it. The file isn't signed, so Windows can warn about an unknown publisher the first time. Click **More info > Run anyway**.

The program finds Counter-Strike 2 through Steam and reads its item list. If it doesn't find the game, click **Choose the Counter-Strike 2 folder** and pick the folder that contains `game`.

## Install the Blender add-on

1. Close Blender.
2. In the program, open **File > Settings** and click **Install Add-on** under **Updates**.
3. Open Blender and go to **Edit > Preferences > Add-ons**. Tick **CS2 Weapon Studio**.

At the bottom right of the program it now says *Blender 5.3.1 connected* (with your version). From here on the program keeps the add-on up to date.

If you have version 2 of the add-on, the button is called **Update Add-on**, and the add-on stays ticked.

## Send the first item

1. Click a category on the left, for example **Rifles**, then a skin.
2. Set wear and pattern in the editor at the top.
3. Click a sticker slot, then a sticker. Do the same for the charm.
4. Click **3D View** to see the result.
5. Click **Send to Blender**.

The item appears at Blender's 3D cursor in its real size. Switch the viewport to Material Preview or Rendered to see the skin.

## Use the add-on without the program

`cs2_weapon_studio.zip` in the same release is the add-on alone. In Blender, open **Edit > Preferences > Add-ons**, click the **⌄** menu in the top right, choose **Install from Disk…** and pick the zip. The add-on then has [a browser of its own](blender.md#the-cs2-studio-workspace) for items. Viewmodels and agents need the program.

Restart Blender before you install a newer zip. Windows keeps a file of the add-on (`pylib.pyd`) locked while it is loaded.
