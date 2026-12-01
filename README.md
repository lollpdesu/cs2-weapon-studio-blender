# CS2 Weapon Studio for Blender

A Blender add-on for building Counter-Strike 2 items from your own game install: weapons and knives with their skins, gloves, stickers and charms. Pick finishes from the game's inventory icons, or paste an inspect link and get the item as it is in the game, with its wear, pattern, stickers and charm.

It combines the [CS2 Weapon Importer](https://github.com/lollpdesu/cs2-weapon-importer-blender) and the [CS2 Weapon Sticker Shader](https://github.com/lollpdesu/cs2-weapon-sticker-blender) and adds skins, gloves and charms. All three add-ons can be installed at the same time.

## Install

Download `cs2_weapon_studio.zip` from the [latest release](https://github.com/lollpdesu/cs2-weapon-studio-blender/releases/latest). In Blender 5.3 or newer, open **Edit > Preferences > Add-ons**, click the **⌄** menu in the top right, choose **Install from Disk…** and pick the zip.

Restart Blender before installing an update. Windows keeps the add-on's helper library (`pylib.pyd`) locked while it is loaded.

The add-on finds the CS2 folder through Steam. If that fails, set it in the add-on preferences: it is the folder that contains `game/csgo/pak01_dir.vpk`.

Textures are packed into the .blend, so a saved file also shows them on other computers and without the add-on. **Pack Textures** in the add-on preferences turns that off. Files are then smaller and link to the textures in the add-on's folder, which Blender deletes when the add-on is uninstalled.

Tested on Windows with Blender 5.3. The helper library is included for Linux and macOS, but those platforms are untested.

To build the zip yourself: `blender --command extension build --source-dir cs2_weapon_studio`.

## The workspace

Open **3D Viewport > Sidebar (N) > CS2 Studio** and click **Open CS2 Studio**. This adds a workspace tab named *CS2 Studio* and switches to it. Skins are on the left, the 3D view in Material Preview is in the middle, and stickers and charms are on the right. Each side has a bar at the top, a list of categories and a grid of cards, and only the part under the mouse scrolls.

The areas are laid out for the size of the Blender window and its resolution scale. Inside the workspace the sidebar button is called **Reset Layout** and lays them out again.

The workspace is saved with your .blend like any other tab. Delete the tab to remove it.

## Skins

The left rail lists the weapon categories, each weapon, the knives and the gloves. Cards show the game's inventory icons with the rarity colour. Knives and gloves are *Rare Special*. The bar above them filters by rarity, sorts by name or rarity and searches by name, including short forms such as *ak47* or *m4a1s*. The Zeus x27 is listed under Pistols. A globe on a card means the finish has a Perfect World version.

Click a card to import that weapon with its finish at the 3D cursor. The **New Imports** box sets what the next import gets:

* **StatTrak** with its kill count, and **Name Tag** with its text.
* The armature button adds the weapon's skeleton, so the bolt, magazine or a butterfly knife's handles can be posed.
* **Model**: *Original* uses the model the game uses for that finish, the legacy model for legacy finishes and the CS2 model otherwise. *Legacy* and *CS2* force one of them.
* **Perfect World** imports the Chinese version of finishes that have one.
* **Wear**, with buttons for the five exteriors, and **Pattern**.

The **Selected Weapon** box shows the selected item and changes it after the import: wear, pattern and its Perfect World switch, which is greyed out when the finish has no Perfect World version. **StatTrak** and **Name Tag** put the part on the weapon or take it off, with the kill count and the text next to them. Wear stays inside the skin's float range from the game files. The lock button lifts that limit.

The kill count, wear and pattern of a weapon and the pattern of a charm can be keyframed: hover over the field and press I. The keyframes are stored on the weapon. Gloves can't, because their finish is baked.

With **Replace** on, clicking a card of the selected weapon's type puts that finish on the selected weapon. It keeps its place, animation, wear, pattern, stickers, charm, StatTrak and name tag. If the finish uses the other model (CS2 or legacy), the model is swapped and everything attached to it moves to the matching place. Cards of other types import as usual.

Skins are rebuilt as shader nodes from the game's composite materials, so wear and pattern changes show at once. The supported paint styles are solid colour, hydrographic, spray paint, anodized, anodized multicolour, anodized airbrushed, custom paint job, patina and gunsmith, including halftone and case hardening.

## Stickers and charms

The right side switches between **Stickers** and **Charms**. Stickers can be filtered by finish (Paper, Glitter, Embroidered, Foil, Holo, Lenticular, Gold) and by capsule or collection in the rail. Both lists sort by name or rarity.

The tiles at the top are the selected weapon's sticker slots, 4 to 6 depending on the weapon, plus one for the charm. Click a tile, then a sticker card. A sticker on an occupied tile replaces the old one and keeps its position, rotation and scrape. **Scrape** sets the wear of the sticker on the active tile, and the bin removes it. Slot positions come from the weapon model in your game files and match the game's slots for the CS2 and legacy models.

Charms hang from the weapon's charm attachment. With the Charm tile active, the bar shows the charm's **Pattern**, which changes its look the way the game's pattern does, and **Physics**, which lets it swing when the weapon is animated. On charms with liquid inside, **Slosh** sets how strongly the liquid moves with it. Sticker slabs are charms too: hang one, then click a sticker card with the Charm tile active to put that sticker in the slab.

Sticker materials use the shader from the [CS2 Weapon Sticker Shader](https://github.com/lollpdesu/cs2-weapon-sticker-blender) add-on; its README describes the node inputs. A sticker's material only holds the nodes that sticker uses, 130 to 243 of the shader's 318, so inputs for other effects are missing. In this add-on the weapon's normal map shows through the stickers at full strength (**Normal Strength** 1.0).

## Gloves

The **Gloves** category lists all 94 glove finishes of the 8 glove types. Gloves import with both hands, their armature and the finish.

Glove finishes are baked into textures instead of being built as nodes. CS2 does the same: it renders the glove shader into textures once and puts those on the model. The add-on runs a port of that shader on the CPU. Each hand has its own textures, because the pattern places the finish differently on the left and the right hand. An import waits for the bake. Changing wear, pattern or resolution afterwards bakes both hands again in the background, and the **Selected Weapon** box shows *Baking...* until they are done.

The resolution is 512, 1024 (the default) or 2048 pixels. In the Gloves category, **New Imports** has it in place of **Model**; the **Selected Weapon** box and the sidebar panel change it on imported gloves. Both hands take about 2 seconds at 512, 4 at 1024 and 12 at 2048, where Blender uses around 2 GB of memory.

## Inspect links

Paste a link into the **Inspect Link** box at the bottom of the left rail, or into the CS2 Studio sidebar panel, and click **Import**. Both forms work:

* `steam://run/730//+csgo_econ_action_preview%20…`, copied from the game or the Steam inventory.
* `csgo_econ_action_preview 00180920F405…`, from the game console.

The link is decoded offline. The import builds the weapon, knife or gloves with the finish, wear, pattern, StatTrak count and name tag, then places every sticker in its slot with its custom position, rotation and scrape, and hangs the charm with its pattern. Stickers stacked on one slot each get their own tile. The **Stickers** and **Charm** buttons under the link choose whether those are added, the armature button adds the skeleton, and the dropdown picks the model as in **New Imports**. **Perfect World** imports the whole item in its Chinese version, and **Glove Resolution** (**Gloves** in the sidebar) sets the bake size of gloves.

Older links of the form `…S76561…A…D…` only point to an item on Valve's servers and hold no item data, so they can't be imported.

## Perfect World

Some finishes and stickers have a Perfect World version, made for the Chinese release of the game, where skulls and similar designs are replaced. The add-on reads these from `game/csgo_lv/pak01_dir.vpk` and uses their own materials, so the result matches the Chinese client. **Perfect World** in the **New Imports** box turns it on for items imported from the cards, for the previews and for stickers. The globe button in the sticker bar is the same switch. Inspect links use the button in their own box. Each imported weapon also has its own switch in the **Selected Weapon** box.

## Sidebar panel

**3D Viewport > Sidebar (N) > CS2 Studio** also works without the workspace. It has **Spawn Weapon**, a popup that imports a weapon with its default materials, the inspect link box, and the wear, pattern, StatTrak, name tag and charm settings of the selected item.

## Differences from the game

* **Lighting** is Blender's. Materials feed a Principled BSDF, and holo and foil stickers depend on the lights and HDRI in your scene.
* **Gloves** are baked at 1024 pixels unless you change it. The game's glove materials ask for 2048.
* The **Zeus x27** charge meter always shows 100%.
* The R8's **speedloader** and the loose **shells** of the Nova and the XM1014 are left out. The game only uses them in the reload animations.
* The **Butane Buddy** shows what is behind its glass, where the game shows a reflection map, and its bubbles have more contrast. EEVEE needs **Raytracing** for the view through the glass.
* **Charm physics** is a simple chain that swings with the weapon's motion. It doesn't collide with the weapon.

## Credits

* Reading the game files uses part of **[SourceIO](https://github.com/REDxEYE/SourceIO)** by REDxEYE (MIT License, see `cs2_weapon_studio/sourceio/LICENSE`): its native helper library (VPK reader, BCn texture decoding, LZ4/Zstd, meshoptimizer decoding) and its binary KeyValues3 reader.
* File layouts and shader expression functions follow **[ValveResourceFormat / Source 2 Viewer](https://github.com/ValveResourceFormat/ValveResourceFormat)** (MIT License).
* The sticker slot order follows the community guides by **pinkxzy** on Steam ([CS2](https://steamcommunity.com/sharedfiles/filedetails/?id=3168600963), [legacy](https://steamcommunity.com/sharedfiles/filedetails/?id=2590458348)).
* Not affiliated with or endorsed by Valve. Counter-Strike and CS2 are trademarks of Valve Corporation. The add-on reads your own game install and contains no game files.

## License

MIT, see [LICENSE](LICENSE). The bundled SourceIO subset in `cs2_weapon_studio/sourceio/` is MIT licensed by REDxEYE, see its own LICENSE file.
