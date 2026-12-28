# Items

- [The window](#the-window)
- [Find an item](#find-an-item)
- [Set it up](#set-it-up)
- [Stickers](#stickers)
- [Charms](#charms)
- [3D view](#3d-view)
- [Misc](#misc)
- [Inspect links](#inspect-links)
- [Steam inventories](#steam-inventories)
- [Send to Blender](#send-to-blender)
- [Export FBX](#export-fbx)

## The window

![The Items tab with an AK-47, its stickers and charm](images/items.png)

The tabs at the top are **Items**, [**Viewmodel** and **Agents**](viewmodels-and-agents.md). Each tab has the same parts:

- **Left:** categories, and a Steam inventory if you loaded one
- **Top:** the editor with the settings of the item, and tiles for its stickers and charm. The arrow next to the item's name folds the settings away.
- **Below:** either the list (**Browse**) or the item in 3D (**3D View**)
- **Bottom line:** messages on the left, the connection to Blender and the program's version on the right

Number fields work like Blender's: drag to change the value, or type it. The wear needs a double-click for typing. While typing, the up and down keys count, Shift makes the steps ten times larger, and Tab goes to the next field.

Ctrl+Z and Ctrl+Y undo and redo changes to the item.

## Find an item

![The list of rifles](images/browse.jpg)

Click a category, then a weapon under it. **Recent** has the last 30 items you used.

Typing in the search box filters the list. Every word has to match, in any order. Short names such as `ak47` work. If nothing matches in the category, a button searches all items. Esc clears the search.

**Rarity** shows one rarity only. **Sort** orders by rarity, name or newest.

**Perfect World** at the top right shows the versions for the Chinese release of the game in all lists, where an item has one. Skulls and similar designs are replaced there. **Version** in the editor does the same for one item.

## Set it up

| Setting | What it does |
|---|---|
| **Wear** | 0 is factory new, 1 is fully worn. The buttons FN, MW, FT, WW and BS jump to the five exteriors. |
| **Keep in float range** | On: the wear stays within what the skin can have in the game. Off: any wear from 0 to 1. |
| **Pattern** | The pattern number, 0 to 1000. **Random** picks one. |
| **StatTrak™** | Adds the counter with the number of kills. |
| **Name tag** | Adds the tag with your text, up to 20 characters. |
| **Model** | **Original** is the model the game uses for this skin. **CS2** and **Legacy** force the new or the old one. |
| **Armature** | Also imports the weapon's bones, to pose the bolt, the magazine or a knife's handles. |
| **Version** | **Perfect World** version of this item, if it has one. |
| **Bake size** | Gloves only: the size of their textures, 512, 1024 or 2048 pixels. |
| **Wet** | Rain drops and wet surfaces, as in the game. |
| **Frost** | Frost as on the game's frozen maps. Above 1 it gets thicker. |

Settings an item can't have in the game are hidden.

## Stickers

![Choosing a sticker for slot 3](images/stickers.jpg)

1. Click a slot tile. The list shows stickers, sorted by tournament and collection on the left.
2. Click a sticker. The next empty slot is chosen by itself.
3. **Back to the item** or Esc returns to the item.

A click on a filled tile changes the sticker. While the 3D view is open, it selects the sticker there instead. The **×** removes it. **Scrape** sets how far it is scraped off.

**Extra Sticker** adds more stickers than the weapon has slots. The dropdown sets the slot it starts on. The game allows 5 stickers on a weapon, and the program tells you when you go over that.

To move a sticker, use the [3D view](#3d-view).

## Charms

Click the **Charm** tile and pick one. **Pattern** (0 to 100000) changes the colours of many charms.

- **Sticker slab:** after you pick this charm, the sticker list opens. The sticker you click goes into the slab.
- **8 Ball IGL:** shows **A**, **B** or **MID**. Pick the answer beside the 3D view, or shake the ball: turn the view quickly to and fro, or drag the charm.

## 3D view

Open it with **3D View** or F3.

| Mouse and keys | What happens |
|---|---|
| Drag | Turns the item |
| Wheel | Zooms |
| Shift + right drag | Moves the view |
| Click a sticker or the charm | Selects it |
| Drag a sticker | Moves it |
| Drag a corner dot | Turns the sticker. With Ctrl in steps of 15° |
| Shift + wheel | Turns the selected sticker by 1°, with Ctrl by 15° |
| Arrow keys | Move the selected sticker or charm. With Shift in finer steps |
| Click a free slot | Adds a sticker there |
| Drag the charm | Hangs it somewhere else, within the areas the game allows |
| Delete | Removes the selected sticker or charm |
| . (full stop) | Zooms to the selected sticker or charm |
| Home | Back to the first view |
| Esc | Deselects, then goes back to the list |

The panel on the right has the same settings as numbers: position, **Rotation** and **Scrape** of a sticker, **Along the gun** and **Height** of the charm. **Reset** puts a sticker or the charm back to its default place.

**Lit** shows the item in studio light. **Base Color**, **Roughness**, **Metalness** and **Normal** show the single textures. **Left**, **Right**, **Top** and **Reset** turn the view.

**Show free slots** outlines the empty slots. **Glitter** appears if the skin, a sticker or the charm has glitter flakes: **Big** is the size when you inspect the item in the game, **Small** the size in first person.

The charm swings when you turn the item.

## Misc

**Misc** has four groups.

**Equipment:** grenades, C4, healthshot, defuse kit, multimeter and sticker backing.

- The **C4** takes stickers, a charm and a name tag. **Display** sets how many digits of the code 7355608 are typed.
- The **multimeter** has the two wires in the colours you choose under **Wires**.
- The **sticker backing** is the square card behind a sticker in the game's inspect screen. Click its tile to change the sticker.

**Chickens:** the map chickens, Catalana, Silkie, Polish, eggs and chicks.

![A Silkie with glasses](images/chicken.png)

- **Look** is a number: build and colours follow from it.
- **Age** is a young or a grown-up chicken.
- **Hat** has the ten hats and glasses from the game's photo booth.
- The bar below plays their animations with sounds. It works like the [clip sequence](viewmodels-and-agents.md#the-clip-sequence) of a viewmodel.

**Tournaments:** the trophies of all Majors, for champion, finalist, semifinalist and quarterfinalist. On trophies with text you can change every line. **Reset text** brings back the original.

![A trophy with its text fields](images/trophy.png)

**Medals and Coins:** tournament coins, service medals, Premier medals, operation coins, pins, map coins and badges.

## Inspect links

- **Open one:** press Ctrl+V, or paste it into the search box. The item opens with its skin, wear, pattern, stickers, charm, StatTrak and name tag.
- **Make one:** Ctrl+C copies a link for the item you built. Paste it into the CS2 console to see it in the game.

Both forms work: `steam://run/730//+csgo_econ_action_preview%20…` and `csgo_econ_action_preview 00180920F405…`. Older links with `S…A…D…` hold no item data and can't be opened.

## Steam inventories

![An inventory with items ticked for the import](images/inventory.png)

1. Copy the link of a public inventory, for example `steamcommunity.com/id/name/inventory`.
2. Choose **Edit > Paste Inventory Link**, or press Ctrl+V.
3. Click an item to open it with its real wear, pattern, stickers and charm.

The box above the list searches the inventory, also by sticker, charm and name tag. The round arrow reads it again.

**Import several at once:** click **Select**, tick the items and click **Import**. Ctrl+A ticks all of them. Blender places them side by side on a wall that starts at the 3D cursor, in the collection *CS2 Inventory*. Numpad 3 looks at it from the front. **Import the armatures** gives each weapon its bones. **Stop** ends the import after the current item.

A private inventory can't be read. Its owner can open it in Steam under **Edit Profile > Privacy Settings**.

## Send to Blender

Click **Send to Blender** or press Ctrl+Enter. The button works while Blender is connected. The item goes to the 3D cursor, in a collection with its name.

What you can change afterwards is described under [Blender](blender.md).

## Export FBX

![The export settings](images/export.png)

**Export FBX…** saves a gun, a knife or gloves for programs other than Blender.

| Setting | Choices |
|---|---|
| **Save as** | One **ZIP**, or a **Folder** with the files |
| **Textures** | 1K, 2K or 4K |
| **Normal map** | **OpenGL** for Blender, Unity, Maya and Substance. **DirectX** for Unreal Engine and 3ds Max |
| **With the stickers** | The stickers become part of the textures |
| **Folder** | Where it is saved. An existing file is never overwritten |

You get the model as `.fbx` and its textures as PNG: base colour, roughness, metalness, normal and AO. FBX has no place for AO, so you connect that one yourself.

Not in the export: the StatTrak counter, name tag, charm, armature and animations, and effects that depend on the view (pearlescence, glitter, holograms).

On some old models both sides share one part of the texture. The file then has a second material ending in `_NoStickers`, so a sticker doesn't show up on the other side too.
