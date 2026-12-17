# CS2 Weapon Studio for Blender

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/lollpdesu)

The add-on is free. If you want to support it, you can buy me a coffee on Ko-fi.

A Blender add-on for building Counter-Strike 2 items from your own game install: weapons and knives with their skins, gloves, stickers and charms, and first-person viewmodels with an agent's arms and the game's animations. Pick finishes from the game's inventory icons, or paste an inspect link and get the item as it is in the game, with its wear, pattern, stickers and charm.

It combines the [CS2 Weapon Importer](https://github.com/lollpdesu/cs2-weapon-importer-blender) and the [CS2 Weapon Sticker Shader](https://github.com/lollpdesu/cs2-weapon-sticker-blender) and adds skins, gloves, charms and viewmodels. All three add-ons can be installed at the same time.

## Install

Download `cs2_weapon_studio.zip` from the [latest release](https://github.com/lollpdesu/cs2-weapon-studio-blender/releases/latest). In Blender 5.3 or newer, open **Edit > Preferences > Add-ons**, click the **⌄** menu in the top right, choose **Install from Disk…** and pick the zip.

Restart Blender before installing an update. Windows keeps the add-on's helper library (`pylib.pyd`) locked while it is loaded.

The add-on finds the CS2 folder through Steam. If that fails, set it in the add-on preferences: it is the folder that contains `game/csgo/pak01_dir.vpk`.

Textures are packed into the .blend, so a saved file also shows them on other computers and without the add-on. **Pack Textures** in the add-on preferences turns that off. Files are then smaller and link to the textures in the add-on's folder, which Blender deletes when the add-on is uninstalled.

Tested on Windows with Blender 5.3. The helper library is included for Linux and macOS, but those platforms are untested.

To build the zip yourself: `blender --command extension build --source-dir cs2_weapon_studio`.

## The workspace

Open **3D Viewport > Sidebar (N) > CS2 Studio** and click **Open CS2 Studio**. This adds a workspace tab named *CS2 Studio* and switches to it. Skins are on the left, the 3D view in Material Preview is in the middle, and stickers, charms and agents are on the right. Each side has a bar at the top, a list of categories and a grid of cards, and only the part under the mouse scrolls.

The areas are laid out for the size of the Blender window and its resolution scale. Inside the workspace the sidebar button is called **Reset Layout** and lays them out again.

The workspace is saved with your .blend like any other tab. Delete the tab to remove it.

## Skins

The left rail lists the weapon categories, each weapon, the knives and the gloves. Cards show the game's inventory icons with the rarity colour. Knives and gloves are *Rare Special*. The bar above them filters by rarity, sorts by name or rarity and searches by name, including short forms such as *ak47* or *m4a1s*. The Zeus x27 is listed under Pistols. A globe on a card means the finish has a Perfect World version.

Click a card to pick that finish. The row under the **Selected Weapon** box then shows the picked finish with an **Import** button, which imports the weapon with that finish at the 3D cursor. The **New Imports** box sets what the next import gets:

* **StatTrak** with its kill count, and **Name Tag** with its text.
* The armature button adds the weapon's skeleton, so the bolt, magazine or a butterfly knife's handles can be posed.
* **Model**: *Original* uses the model the game uses for that finish, the legacy model for legacy finishes and the CS2 model otherwise. *Legacy* and *CS2* force one of them.
* **Perfect World** imports the Chinese version of finishes that have one.
* **Viewmodel** imports the weapon in first person, held by the agent picked under **Agents**. See [Viewmodels](#viewmodels).
* **Wear**, with buttons for the five exteriors, and **Pattern**.

The **Selected Weapon** box shows the selected item and changes it after the import: wear, pattern and its Perfect World switch, which is greyed out when the finish has no Perfect World version. **StatTrak** and **Name Tag** put the part on the weapon or take it off, with the kill count and the text next to them. Wear stays inside the skin's float range from the game files. The lock button lifts that limit. The wear row of **New Imports** and the **Gloves** and **Weapon** steps of Viewmodel mode have the same lock. Closed, the slider stops at the picked skin's float range. Open, the item is imported at the wear set there and keeps its lock open.

The kill count, wear and pattern of a weapon and the pattern of a charm can be keyframed: hover over the field and press I. The keyframes are stored on the weapon. Gloves can't, because their finish is baked.

With **Replace** on and a picked finish of the selected weapon's type, the button reads **Apply to** and the weapon's name and puts that finish on the selected weapon. It keeps its place, animation, wear, pattern, stickers, charm, StatTrak and name tag. If the finish uses the other model (CS2 or legacy), the model is swapped and everything attached to it moves to the matching place. Finishes of other types import as usual.

Skins are rebuilt as shader nodes from the game's composite materials, so wear and pattern changes show at once. The supported paint styles are solid colour, hydrographic, spray paint, anodized, anodized multicolour, anodized airbrushed, custom paint job, patina and gunsmith, including halftone and case hardening.

## Stickers and charms

The right side switches between **Stickers**, **Charms** and **Agents**. Stickers can be filtered by finish (Paper, Glitter, Embroidered, Foil, Holo, Lenticular, Gold) and by capsule or collection in the rail. All three lists sort by name or rarity.

The tiles at the top are the selected weapon's sticker slots, 4 to 6 depending on the weapon, plus one for the charm. Click a tile, then a sticker card. A sticker on an occupied tile replaces the old one and keeps its position, rotation and scrape. **Scrape** sets the wear of the sticker on the active tile, and the bin removes it. Slot positions come from the weapon model in your game files and match the game's slots for the CS2 and legacy models.

Charms hang from the weapon's charm attachment. With the Charm tile active, the bar shows the charm's **Pattern**, which changes its look the way the game's pattern does, and **Physics**, which lets it swing when the weapon is animated. On charms with liquid inside, **Slosh** sets how strongly the liquid moves with it. Sticker slabs are charms too: hang one, then click a sticker card with the Charm tile active to put that sticker in the slab.

Sticker materials use the shader from the [CS2 Weapon Sticker Shader](https://github.com/lollpdesu/cs2-weapon-sticker-blender) add-on; its README describes the node inputs. A sticker's material only holds the nodes that sticker uses, 130 to 243 of the shader's 318, so inputs for other effects are missing. In this add-on the weapon's normal map shows through the stickers at full strength (**Normal Strength** 1.0).

## Gloves

The **Gloves** category lists all 94 glove finishes of the 8 glove types. Gloves import with both hands, their armature and the finish.

Glove finishes are baked into textures instead of being built as nodes. CS2 does the same: it renders the glove shader into textures once and puts those on the model. The add-on runs a port of that shader on the CPU. Each hand has its own textures, because the pattern places the finish differently on the left and the right hand. An import waits for the bake. Changing wear, pattern or resolution afterwards bakes both hands again in the background, and the **Selected Weapon** box shows *Baking...* until they are done.

The resolution is 512, 1024 (the default) or 2048 pixels. In the Gloves category, **New Imports** has it in place of **Model**; the **Selected Weapon** box and the sidebar panel change it on imported gloves. Both hands take about 2 seconds at 512, 4 at 1024 and 12 at 2048, where Blender uses around 2 GB of memory.

With a viewmodel selected and gloves picked, the row with the **Import** button also has **Wear in Viewmodel**, which imports the gloves and puts them on that viewmodel.

## Inspect links

Paste a link into the **Inspect Link** box at the bottom of the left rail, or into the CS2 Studio sidebar panel, and click **Import**. Both forms work:

* `steam://run/730//+csgo_econ_action_preview%20…`, copied from the game or the Steam inventory.
* `csgo_econ_action_preview 00180920F405…`, from the game console.

The link is decoded offline. The import builds the weapon, knife or gloves with the finish, wear, pattern, StatTrak count and name tag, then places every sticker in its slot with its custom position, rotation and scrape, and hangs the charm with its pattern. Stickers stacked on one slot each get their own tile. The **Stickers** and **Charm** buttons under the link choose whether those are added, the armature button adds the skeleton, and the dropdown picks the model as in **New Imports**. **Perfect World** imports the whole item in its Chinese version, and **Glove Resolution** (**Gloves** in the sidebar) sets the bake size of gloves.

The person button next to the armature button is **Viewmodel**. A weapon or knife link then comes in first person, held by the agent picked under **Agents**. A glove link becomes the gloves for viewmodels, and the selected viewmodel puts them on.

Older links of the form `…S76561…A…D…` only point to an item on Valve's servers and hold no item data, so they can't be imported.

## Viewmodels

A viewmodel is the game's first-person view: the agent's arms and sleeves, the gloves and the weapon or knife, on one armature that carries every first-person animation of that weapon, with a camera placed like the game's view. The arms, sleeves, skeleton and animations are read from your game files.

There are two ways to make one. **Viewmodel mode** puts a whole combo together step by step and imports it in one go. The **Agents** tab adds arms to a weapon in the scene and changes the agent, the gloves and the clip of an existing viewmodel.

### Viewmodel mode

Click **Viewmodel Mode** in the bar at the top of the left side. The left side then shows the steps **View**, **Agent**, **Gloves**, **Weapon** and **Animation** as tabs, with a summary of the combo under them. Each summary line starts with its step's button, so you can jump back to any step. Nothing is created until you click **Import Viewmodel** at the bottom, so the steps can be done in any order. Click **Viewmodel Mode** again to get the normal browser back.

**View** sets where the viewmodel sits, like the game's viewmodel settings.

* Paste console commands into the field and click **Apply**, for example `viewmodel_fov 68; viewmodel_offset_x 2.5; viewmodel_offset_y 0; viewmodel_offset_z -1.5`. The field reads `viewmodel_fov`, `viewmodel_offset_x`, `viewmodel_offset_y`, `viewmodel_offset_z`, `cl_prefer_lefthanded`, `switchhandsleft`, `switchhandsright` and `switchhands`. Values may be in quotes, and commands may be separated by `;` or line breaks, so a whole config file can be pasted. Other commands are skipped.
* Or set the values by hand: **Right** and **Left** for the hand, and a slider for each value. The sliders have the game's limits: FOV 60 to 68, X -2 to 2.5, Y and Z -2 to 2. Pasted values outside them are clamped as the game clamps them, and the status bar names those values.
* **CS2 Defaults** sets the game's default view: FOV 68, X 2.5, Y 0, Z -1.5, right hand.
* **Camera** decides whether the import adds a camera.

**Agent** shows the 79 agents as cards with their inventory icons. The rail groups them by faction, with the default agents under *Default CT* and *Default T*. If no agent is picked, the import uses the default CT agent.

**Gloves** has three choices:

* **Agent's Own**: the gloves the agent wears in the game.
* **Skin**: pick a glove card, then set its wear, pattern and bake **Resolution**.
* **Inspect Link**: paste a glove link. Once the link is read, the line under the field names the gloves with their wear and pattern, or says that it is not a glove link.

Under gloves from a skin or a link, the forearms get the agent's skin tone.

**Weapon** takes a weapon or a knife:

* **Skin**: pick a card. The rail, rarity filter and search work as in the normal browser. Set **Wear**, **Pattern**, **StatTrak** with its kill count, **Name Tag** with its text, and the **Model** for weapons that have a CS2 and a legacy model. The right side then shows the combo's sticker slots, 4 to 6 depending on the weapon, and a charm slot. Click a slot, then a sticker card. Each click fills the active slot and moves on to the next empty one. Each sticker has its own **Scrape**. With the charm slot active, a charm card goes into it, and its **Pattern** shows under the slots. A sticker slab takes the sticker clicked next. The bin empties the active slot. Knives have no slots, and picking another weapon empties them.
* **Inspect Link**: paste a weapon or knife link. Its stickers come with their custom positions, and its charm with its pattern.

**Animation** lists the weapon's clips as buttons. The one you pick plays after the import; without a pick it is *Inspect 1*. Every clip of the weapon is imported either way. **FPS** sets the frame rate the clips are keyed at: 24, 25, 30, 50, 60, 120, 144 or 240. The game's clips are made at 30. The import sets the scene to the chosen rate. The keys stay on their frames, so a clip plays too fast or too slow if the scene's frame rate is changed afterwards. Import again for another rate.

**Sequence** above the clip buttons builds a list of clips instead of one. While it is on, each clip button adds its clip after the selected entry, and picking another weapon starts the list again with that weapon's first clip. The list and the entry settings work as in [Sequences](#sequences), and the import plays the list.

**Import Viewmodel** creates the gloves, the weapon with its stickers and charm, the arms, the clips and the camera, and makes that camera the scene camera.

While a viewmodel is selected, the **Animation** step also shows its **Clip** and **Sequence** under **Import Viewmodel**, the same controls as in the Agents tab, with the Tweak Layer.

### Agents tab

The **Agents** tab on the right side lists the same agent cards. Clicking a card only picks the agent. The box above the cards works on the selected viewmodel, or on the selected weapon if it has none yet:

* **Add Arms** puts the selected weapon in first person with the picked agent and the gloves set in this box. The weapon needs its armature: import it with the armature button or with **Viewmodel** on. Without one the button reads **Needs Armature**.
* **Agent** shows the agent of the selected viewmodel. **Change to** followed by the picked agent's name gives the viewmodel that agent's arms and sleeves.
* **Gloves** takes gloves that are already in the scene. **Wear** puts them on the selected viewmodel. With the field empty, the button reads **Wear Agent's** and goes back to the agent's own gloves.
* **Clip** switches the clip the viewmodel plays. **Sequence** next to it plays a list of clips instead, see [Sequences](#sequences).
* The console field, the hand buttons and the sliders work as in the View step, and on a selected viewmodel they change it at once. **Camera** decides whether new viewmodels get a camera.
* The bin deletes the viewmodel's rig, arms, sleeves, camera and clips. The weapon and gloves stay and go back to where they stood before.

Changing the agent or the gloves builds the arms again and keeps the clip, the sequence with its tweak keys, the frame, the view settings and the camera, including keyframes on the camera.

### What an import creates

For an AK-47 the import adds these objects:

* *AK-47 Viewmodel Camera*.
* *AK-47 Viewmodel Space*, an empty under the camera that draws the viewmodel at its FOV and mirrors it for the left hand.
* *AK-47 Viewmodel Rig*, the armature: the agent's skeleton with the weapon's animated bones (bolt, magazine, trigger and so on) under its weapon bone `wpn`.
* *AK-47 Viewmodel Sleeves*, and either *AK-47 Viewmodel Arms* (the agent's own gloves and skin) or *AK-47 Viewmodel Forearms* (the skin under imported gloves). Agents without sleeves have bare arms and no sleeve object.

The weapon keeps its own armature, mesh, StatTrak module, name tag and charm. Its armature hangs on the rig, and its bones copy the rig's bones of the same name through **Copy Transforms** constraints named *CS2 Viewmodel*. Imported gloves are driven the same way. Skins, stickers, wear and pattern can still be changed afterwards, and charms swing with the animation.

### Clips

Each clip is an action named after the weapon and the clip, such as *AK-47 Inspect 1* or *AK-47 Reload*. The AK-47 has 11, the Karambit 13 and the R8 Revolver 18, among them draw, idle, inspects, reloads and shots, silencer on and off for the M4A1-S and USP-S, and the light and heavy attacks and backstabs of knives. Every action has a fake user and its own frame range, so all clips stay in the file and can be put on the NLA by hand. Keys are linear between the game's samples, as the game plays them.

**Clip** in the Agents tab switches the rig's action and sets the scene's frame range to that clip. Outside Viewmodel mode the clips are keyed at the scene's frame rate at the time of the import.

The clips are decoded from the game's animation files frame by frame, with the weapon's own bones (bolt, magazine, slide) animated by the same clip. The forearm twist bones follow the hand's roll like the game's twist constraints.

### Sequences

**Sequence** next to **Clip**, in the Agents tab or the **Animation** step of Viewmodel Mode, plays a list of clips one after another. The list starts with the clip that was playing.

* **+** adds a clip after the selected entry, **-** removes the entry, and the arrows move it up or down.
* The selected entry has its clip, **Repeat** (how many times it plays in a row), **Speed**, **Blend In** (seconds it fades in over the entry before it), **Hold** (seconds it stays on its last frame), and **Cut Start** and **Cut End** (frames cut off the clip).
* Blends are linear, like the game's. The game's own transitions take between 0 and 0.3 seconds, and most of them cut straight over. New entries start with 0.1. A blend gets shorter when the clips next to it are too short for it. Parts that one of the two clips hides, such as on the R8, switch halfway through the blend.
* Some idle clips are a single pose two frames long. Give them a **Hold** to keep them on screen.

The sequence is baked into one action, *AK-47 Sequence*, on an NLA track named *CS2 Sequence*, and the scene's frame range is set to its length. It is baked again whenever the list changes, so change the list and leave that action alone.

**Tweak Layer** puts your own keys on top of the sequence:

* **Pose Mode** selects the rig in Pose Mode. Move or rotate bones and key them with **I**. The keys go into the action *AK-47 Tweak*, which plays over the sequence in Combine mode, so each key stores only your change and the game's motion goes on underneath. The weapon follows the rig, so rotating the bone `wpn` turns the weapon on its own, without the hands.
* A key holds until the next key. **Key Original** keys the selected bones, or every bone when none is selected, back to the sequence's own pose at the current frame. Put one before and one after a change to make it start and end there.
* **Strength** fades the whole layer. At 0 the sequence plays alone.
* The bin deletes every tweak key.

Turning **Sequence** off goes back to a single clip. The list and the tweak keys stay on the rig for when it is turned on again.

### Camera and FOV

CS2 draws the world with a fixed FOV of 90 (the cheat-protected `default_fov`) and the viewmodel on its own at `viewmodel_fov`. Both are measured horizontally on a 4:3 screen, and wider screens keep the vertical angle. The camera is set up the same way: its vertical angle is 73.74°, which is 90 at 4:3 and 106.26° wide at 16:9, so it stays right at any output resolution. Blender's camera panel shows the vertical angle.

The *Viewmodel Space* empty stretches the viewmodel sideways and upwards in the camera's view, by 1.48 at FOV 68 and 1.73 at 60, and leaves the depth as it is. Through the 90° camera that gives the same picture as the game's viewmodel at `viewmodel_fov`. The offsets move the viewmodel in front of the camera in inches: X to the right, Y forward, Z up. The left hand mirrors the whole viewmodel, weapon included, as the game does.

The viewmodel hangs under the camera, so moving, flying or animating the camera takes the arms and weapon along. To fly through a scene, look through the camera, turn on **Lock Camera to View** in the sidebar's **View** tab and use **View > Navigation > Fly** or **Walk**.

Without a camera, the arms stand at the 3D cursor and the FOV and offsets have no effect. **Left** still mirrors them.

## Perfect World

Some finishes and stickers have a Perfect World version, made for the Chinese release of the game, where skulls and similar designs are replaced. The add-on reads these from `game/csgo_lv/pak01_dir.vpk` and uses their own materials, so the result matches the Chinese client. **Perfect World** in the **New Imports** box turns it on for items imported from the cards, for the previews and for stickers. The globe button in the sticker bar is the same switch. Inspect links use the button in their own box. Each imported weapon also has its own switch in the **Selected Weapon** box.

## Sidebar panel

**3D Viewport > Sidebar (N) > CS2 Studio** also works without the workspace. It has **Spawn Weapon**, a popup that imports a weapon with its default materials, the inspect link box, and the weather, wear, pattern, StatTrak, name tag and charm settings of the selected item.

## Weather

The game draws rain and frost on weapons, knives, gloves and agents' arms when a map sets them. **Wet** and **Frost** put the same effects on an imported item:

* **Wet** darkens rough parts and cloth, makes smooth parts glossy and puts the game's raindrops on surfaces that don't face down. The texture under each drop shifts like under a lens. Each drop appears and dries again within a 10 second cycle. **Drops** moves them along that cycle, and **Animate** runs them with the timeline.
* **Frost** covers weapons, gloves and sleeves in white frost with the game's crystal texture. It settles on exposed parts and where the colour has detail, such as seams, edges and scratches, and bare skin stays clear. At 1 it matches the game on a frozen map, and up to 2 adds more. Gloves and arms take no frost while they are wet.

The settings are on the selected item in the **Selected Weapon** box and in the sidebar panel. On a viewmodel the weapon's settings apply to the arms, sleeves and gloves too, keyframes included. **Wet** and **Frost** under the wear row of **New Imports**, and in the **View** step of Viewmodel mode, are used for the next imports.

Each material gets the node group *CS2 Weather* in front of its Principled BSDF and *CS2 Weather UV* on its texture coordinates, with the game's droplet and frost textures. The textures are placed in the game's UV space and scaled per triangle the way the game measures it. For a skin, turning on **Frost** bakes the skin's colour once, which takes a few seconds, and again after its wear or pattern changes. The groups stay in place after a new skin, a glove bake, new stickers or a new agent. At 0 they leave the material as it was.

## Differences from the game

* **Lighting** is Blender's. Materials feed a Principled BSDF, and holo and foil stickers depend on the lights and HDRI in your scene. The game's cloth shading on agents' sleeves uses Blender's sheen.
* **Gloves** are baked at 1024 pixels unless you change it. The game's glove materials ask for 2048.
* The **Zeus x27** charge meter always shows 100%.
* The R8's **speedloader** and the loose **shells** of the Nova and the XM1014 are left out. The game only uses them in the reload animations.
* The **Butane Buddy** shows what is behind its glass, where the game shows a reflection map, and its bubbles have more contrast. Cycles traces the light through the front and the back of the glass: a thin wall above the liquid, and below it a body of liquid that bends the light. The glass is as rough as the game's, so the view through it is blurred. EEVEE needs **Raytracing** for it and shows only the front, so liquid at the back doesn't show through the empty glass above it. A charm hung with an older version keeps its old glass until it is hung again.
* **Charm physics** is a simple chain that swings with the weapon's motion. It doesn't collide with the weapon.
* The game draws the **viewmodel** over everything else. In Blender it can pass through objects close to the camera.
* The game adds bob and sway from moving and turning, and a view kick when shooting, on top of the clips. Viewmodels here have the clips only, without their sounds and without the HUD.
* The game sets the **frost** amount itself on maps with frost, lets it grow in and melts it near heat. **Frost** is the settled state, fitted to the game's albedo, roughness and lit views of a frozen map. The frost's bluish shading and sun glow belong to the game's lighting and are left out, and Blender's sheen stands in for the game's cloth shading.
* The agents' **upper-arm twist bones** follow the upper arm without twisting. The forearm twist is copied from the game.

## Roadmap

Planned features are listed in [ROADMAP.md](ROADMAP.md).

## Credits

* Reading the game files uses part of **[SourceIO](https://github.com/REDxEYE/SourceIO)** by REDxEYE (MIT License, see `cs2_weapon_studio/sourceio/LICENSE`): its native helper library (VPK reader, BCn texture decoding, LZ4/Zstd, meshoptimizer decoding) and its binary KeyValues3 reader.
* File layouts, shader expression functions and the decoding of animation clips follow **[ValveResourceFormat / Source 2 Viewer](https://github.com/ValveResourceFormat/ValveResourceFormat)** (MIT License).
* The sticker slot order follows the community guides by **pinkxzy** on Steam ([CS2](https://steamcommunity.com/sharedfiles/filedetails/?id=3168600963), [legacy](https://steamcommunity.com/sharedfiles/filedetails/?id=2590458348)).
* Not affiliated with or endorsed by Valve. Counter-Strike and CS2 are trademarks of Valve Corporation. The add-on reads your own game install and contains no game files.

## License

GPL-3.0-or-later, see [LICENSE](LICENSE). [NOTICE](NOTICE) adds terms under section 7 of the GPL: a modified version may not use the name "CS2 Weapon Studio" and has to carry its own name and add-on id. A modified version, or any work with code from this add-on, also has to say "Based on CS2 Weapon Studio by Lollp" with a link to this repository, in its README and in its release notes. The bundled SourceIO subset in `cs2_weapon_studio/sourceio/` is MIT licensed by REDxEYE, see its own LICENSE file.

Versions 1.0.0 to 2.1.1 were released under the MIT License. On 2026-12-15 the add-on switched to GPL-3.0-or-later. The releases of those versions were taken down and the commit history was reset. 2.2.0 has the same code as 2.1.1 under the new license. Copies of the old versions downloaded before the switch stay under MIT. [HISTORY.md](HISTORY.md) lists the changes of every version, the old ones included.
