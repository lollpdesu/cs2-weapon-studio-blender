# Version history

Changes in each version of CS2 Weapon Studio, newest first.

## 3.0.0 (2026-12-28)

Viewmodels and agents are put together in the new desktop program now. **Viewmodel mode** and the **Agents** tab are gone from Blender; an imported viewmodel is still changed there.

**New**
- The desktop program for Windows: every item with search and filters, a live 3D view, and one click to send it to Blender. It installs and updates the add-on and itself.
- 3D view with stickers and charms you can drag, charm physics, wet and frost, views of the base colour, roughness, metalness and normals, and the game's bloom and colours.
- Viewmodel tab with a clip sequencer, weapon sounds, muzzle flash, casings and tracers.
- Agents tab: 79 agents with patches, gloves and a weapon, all third-person animations and a T-Pose.
- An imported viewmodel brings its agent along. The viewmodel camera sees the arms and the weapon, every other camera sees the agent, and both can be saved as separate pictures.
- Steam inventories: paste the link of a public one, pick items and import them all at once.
- **Misc**: grenades, C4, healthshot, defuse kit and multimeter, Major trophies, 534 coins, medals and pins, chickens, and the sticker backing.
- **Export FBX** saves a gun, a knife or gloves with textures for other programs.
- The Zeus x27 takes stickers.
- Textures can be saved to a folder, and **Repair Textures** loads missing ones again from the game files.
- **CS2 Look** adds the game's bloom and colours in Blender's compositor.
- **Glitter** switches between the game's two flake sizes.
- The 8 Ball IGL charm shows its answer, which can be keyframed.

**Changed**
- Charms hang where the game puts them, move with the part they hang on and rest on the weapon's surface. The physics is new and uses the charm's game file.
- Identical charms are listed once.

**Fixed**
- Frost grew over nearly the whole weapon, because one of its textures was black.
- Tint colours of agents' sleeves and some materials were too bright.
- Stickers: wear follows the weapon's edges and gaps as in the game, holograms turn at the game's angle, and the soft shadow around a sticker was missing.
- 13 charms had no glitter.
- Weapon metal and plastic reflected too much head-on.
- The Perfect World switch was missing on 9 skins, 2 gloves and 18 stickers, among them Glock-18 | Nuclear Garden and AWP | Acheron.

Items in older projects keep their look until they are imported again.

## 2.2.2 (2026-12-16)

**Fixed**
- The skin browser listed 19 gun skins that don't exist in the game, such as AWP | Full Stop, Glock-18 | Case Hardened and Nova | Silver. The game has inventory pictures for them, but no collection or drop list contains them. A gun skin is now listed only when the game has it in a collection or a drop list. Compared with csgoskins.gg, every weapon now has the same skins.
- The plain Emerald finish of the CZ75-Auto, Dual Berettas and SCAR-20 was called "Emerald (Emerald)".

## 2.2.1 (2026-12-15)

**Fixed**
- A charm imported after deleting another one could start with its bones bent toward where the old weapon was, because the new charm took over the old one's swing. Charms now start at rest and never carry over the swing of a charm that had the same name.

**Changed**
- [NOTICE](NOTICE) adds a third term under section 7 of the GPL: a modified version, or any work with code from this add-on, has to say "Based on CS2 Weapon Studio by Lollp" with a link to this repository, in its README and in its release notes.

## 2.2.0 (2026-12-15)

**Changed**
- The license is GPL-3.0-or-later. [NOTICE](NOTICE) adds two terms: a modified version may not use the name "CS2 Weapon Studio", and it has to carry its own name and add-on id.
- Versions 1.0.0 to 2.1.1 were released under the MIT License. Their releases were taken down and the commit history was reset when the license changed. Copies downloaded before the switch stay under MIT.

The code is the same as 2.1.1.

## 2.1.1 (2026-12-13)

**Changed**
- The **Butane Buddy** glass is raytraced: a thin glass wall above the liquid, and below it a body of liquid that bends the light by the game's refraction value. Cycles traces the front and the back of the glass, so liquid at the back shows through. The colours, bubbles, water line and the liquid's shine come from the game's shader, and shadows let tinted light through.
- The glass keeps the game's roughness, so the view through it is blurred. EEVEE needs **Raytracing** and shows the front of the glass only. A charm hung with an older version keeps its old glass until it is hung again.

**Fixed**
- With **Wet** or **Frost** on, the add-on set the materials up again about once a second, which restarted a viewport in Rendered mode. They now settle right after a change.
- **Frost** on two weapons with different skins used one weapon's colour detail for both. Each material keeps its own now.
- Adding stickers to a frosted weapon no longer starts a colour bake of its sticker gaps, and the colour bake leaves the stickers out, as the game's frost does.

## 2.1.0 (2026-12-13)

**New**
- **Wet** and **Frost** put CS2's rain and frost on weapons, knives, gloves, arms and sleeves. Both are ported from the game's shaders and use its droplet and frost textures. They sit in the **Selected Weapon** box and the sidebar panel, where they can be keyframed, and under **New Imports** and in the **View** step of Viewmodel mode for the next imports. See [Weather](https://github.com/lollpdesu/cs2-weapon-studio-blender#weather).
- Wet darkens rough parts and cloth and makes smooth parts glossy. The game's raindrops form and dry on surfaces that don't face down, and **Animate** runs them with the timeline.
- Frost settles on exposed parts and on detail in the colour, such as seams and scratches, and leaves bare skin clear. At 1 it matches a frozen map in the game. On a skin, the first use takes a few seconds to bake the skin's colour.
- **Sequence** next to **Clip**, in the Agents tab and in the **Animation** step of Viewmodel mode, plays a list of clips one after another, with repeat, speed, blend, hold and cut settings per entry. See [Sequences](https://github.com/lollpdesu/cs2-weapon-studio-blender#viewmodels).
- **Tweak Layer** adds keys of your own on top of a sequence. Each key stores only your change, so the game's motion goes on underneath.
- The wear rows of **New Imports** and of the **Gloves** and **Weapon** steps of Viewmodel mode have a lock button like the **Selected Weapon** box. Closed, the slider stops at the skin's float range. Open, the item is imported at the wear set there.

**Changed**
- With a viewmodel selected, the **Animation** step shows its **Clip** and **Sequence** controls under **Import Viewmodel**.

**Fixed**
- Clips were keyed with Bezier curves between the game's samples. They are linear now, as the game plays them.
- Switching clips left bones that the new clip doesn't move in the old clip's pose. They stand at rest now.

## 2.0.0 (2026-12-13)

The item list is built again on the first start, because it now includes the agents.

**New**
- Viewmodels: an agent's arms and sleeves, the gloves and a weapon or knife in first person, on one armature with every first-person clip of that weapon as an action. Arms, skeleton and clips are read from your game files. The [README](https://github.com/lollpdesu/cs2-weapon-studio-blender#viewmodels) describes every setting.
- **Viewmodel Mode** at the top of the left side: set the view, pick the agent, the gloves (a skin, an inspect link or the agent's own) and the weapon or knife (a skin with your stickers and charm, or an inspect link), choose the clip and the FPS, then click **Import Viewmodel**.
- **Agents** tab on the right side with all 79 agents. **Add Arms** puts a weapon from the scene in first person, **Change to** swaps the agent, **Wear** swaps the gloves and **Clip** switches the animation.
- View settings as in CS2: paste `viewmodel_fov`, `viewmodel_offset_x/y/z` and the hand commands, or use the sliders, which have the game's limits (FOV 60 to 68). **Left** mirrors the viewmodel like the game.
- The camera sees the scene at CS2's world FOV of 90 and draws the viewmodel at `viewmodel_fov`. Moving or flying the camera takes the viewmodel along.
- **Viewmodel** buttons in **New Imports** and in the Inspect Link boxes import weapons straight into first person.

**Changed**
- Clicking a skin card picks the finish. The **Import** button under the **Selected Weapon** box imports it, or reads **Apply to** with **Replace** on.

## 1.2.1 (2026-12-01)

**New**
- The Butane Buddy's liquid has bubbles. They rise against gravity and grow when the liquid is shaken.
- **Slosh** slider for liquid charms, next to **Physics**.

**Changed**
- The Butane Buddy's glass, liquid and metal are rebuilt from the game's shader. The glass is see-through and brighter, and the metal has its roughness from the texture. EEVEE needs **Raytracing** for the view through the glass, and the material takes about twice as long to render in Cycles.
- The liquid swings back and forth after the gun stops, for about 2.5 seconds, with waves on its surface.
- Keyframes of the charm pattern and the StatTrak count are stored on the gun. 1.2.0 stored them on the charm and the StatTrak module, where the timeline hides them while only the gun is selected. Those keyframes still work.

**Fixed**
- Charms floated in front of the Desert Eagle (5.5 mm, 8.3 mm on the legacy model), the G3SG1 and the legacy MAC-10.
- Removing or replacing a Butane Buddy failed with an error.
- Rendering with keyframes could print an error when the interface and the render worked on the same values.

Charms that are already in a file keep their place and look. Add them again to get the changes.

## 1.2.0 (2026-12-01)

**New**
- **Replace** puts a finish on the selected weapon or gloves. Place, animation, wear, pattern, stickers, charm, StatTrak and name tag stay, also when the finish needs the other model (CS2 or legacy).
- **StatTrak** and **Name Tag** buttons add the part to an imported weapon or take it off.
- Keyframes on the StatTrak count, wear, pattern and charm pattern: press I over the field. Gloves take none, because they are baked.
- The Zeus x27, with its 7 skins and 5 sticker slots.
- Textures are packed into the .blend. **Pack Textures** in the preferences turns that off.
- **Reset Layout** lays out the workspace again for the window.
- The browser's link box has an armature button.

**Changed**
- Rarity colours are the game's own. Industrial and Mil-Spec, and Contraband and Rare Special, no longer look the same.
- Glove baking is about five times faster. Both hands take 2 seconds at 512, 4 at 1024 and 12 at 2048, and 2048 needs around 2 GB of memory. Changes to imported gloves bake in the background.
- Importing a skin for the first time, placing a sticker and opening the browser take less time.
- Sticker materials only contain the nodes their sticker uses. Inputs for other effects are gone, and paper stickers render about twice as fast.
- The R8's speedloader and the shells of the XM1014 and Nova are no longer imported, and neither are their bones.
- Perfect World and the glove resolution can't be keyframed.
- A charm no longer hangs on a knife.
- Imported Souvenir items have Souvenir in their name.

**Fixed: skins and models**
- 398 cards were one rarity tier too low: all skins of the AK-47, AWP, M4A4, M4A1-S, USP-S, P2000, Glock-18 and Desert Eagle.
- 24 older finishes had wrong part colours, such as Shadow Daggers | Ultraviolet, AK-47 | Safety Net and CZ75-Auto | Crimson Web.
- Vanilla Glock-18, AUG, AWP, G3SG1, SCAR-20, M249, Negev and Shadow Daggers came in as bare metal.
- 15 finishes for the legacy SSG 08 were painted onto its scope.
- The legacy AUG's scope had the rifle's texture.
- One setting of P250 | Cyber Shell and UMP-45 | Roadblock was ignored.
- A stray triangle above the legacy M249 made its bounding box 49 cm tall. It is 27.5 cm now.
- A duplicated weapon shared wear, pattern, kills, stickers and gloves with the original.

**Fixed: gloves**
- The pattern didn't move on the 22 newer finishes, such as Sport Gloves | Occult, and had the wrong size.
- Sport Gloves | Violet Beadwork (right hand), Hand Wraps | Overprint and Sport Gloves | Slingshot placed their pattern wrongly.
- Undo moved the slider back but kept the worn look.
- Gloves with wear 0 imported at 0.10. They use 0.06 now.
- Gloves without a finish were named "| -".

**Fixed: stickers and charms**
- Stickers on the Nova and the legacy Sawed-Off landed in the wrong place or vanished.
- Stickers on the legacy SSG 08 could end up on the scope. The legacy R8, M249 and Negev only showed them on one of their two materials.
- A sticker could go onto the wrong material, and the next one then deleted it.
- The sticker slab's text uses the game's font, size and position.
- 104 stickers were listed as Paper, many of them Champion autographs in Gold, Holo, Glitter or Foil.
- A sticker on a knife gave a Python error, and a charm on gloves left two stray objects. Both show a message now.
- Charms were up to 6 cm off in motion blur.

**Fixed: browser and files**
- The workspace opened blank in windows narrower than 2560 px or with a resolution scale above 1.
- The sidebars showed Blender's Text tab when the window was minimized right after **Open CS2 Studio**.
- Searching for `ak47`, `m4a1s`, `usps`, `ssg08` or `mac10` found nothing, and 51 of the 68 sticker collections couldn't be found by name.
- Sorting stickers and charms by rarity did nothing.
- Weapons, skins and charms lost their textures when the add-on was uninstalled, and saved files contained the Windows user name in texture paths.
- A keyframed StatTrak count didn't reach the display. Keyframed wear and pattern changed materials from background threads, where Blender can crash.
- The add-on kept a CS2 game file open, which could block Steam updates.
- Importing in Edit Mode left the previous object in it.
- Some spellings of inspect links were rejected.
- The sticker slab failed in a very deep Blender folder.

Items saved with 1.1.0 keep their old look until you import them again. Gloves also update when you change wear or pattern, the legacy SSG 08's scope when you use **Replace** with the same finish, and a slab when you put its sticker in again.

## 1.1.0 (2026-11-30)

**New**
- Each glove hand has its own pattern. 1.0.0 put the same textures on both hands. The right hand uses the pattern number plus one, checked against renders of Specialist Gloves | Crimson Kimono with patterns 17 and 885.
- Glove resolution of 512, 1024 or 2048 pixels, for new imports, inspect links and imported gloves. Both hands take about 5, 18 and 80 seconds. Blender doesn't respond during a bake and uses around 6 GB of memory at 2048.
- **Perfect World** button for inspect links. Links no longer follow the button in **New Imports**.

**Changed**
- Knives are listed as Rare Special, apart from the default CT and T knives.
- The worn edges of the older glove finishes look the same at every resolution.

**Fixed**
- Importing the normal and the Perfect World version of a sticker into one file could give both the same image.
- Changing a charm's pattern now reads the version it was imported in, normal or Perfect World.

Gloves saved with 1.0.0 keep one texture for both hands. Import them again to get separate ones.

## 1.0.0 (2026-11-29)

The add-on reads everything from your Counter-Strike 2 install and contains no game files. It can be installed next to the CS2 Weapon Importer and the CS2 Weapon Sticker Shader.

- **Open CS2 Studio** in **Sidebar (N) > CS2 Studio** adds a workspace with skin cards on the left and sticker and charm cards on the right, using the game's inventory icons.
- Guns and knives import with their skin, rebuilt as shader nodes from the game's composite materials. Wear and pattern can be changed after the import, and wear stays inside the skin's float range unless you open its lock.
- The model choice follows the game for each finish, or forces the CS2 or legacy model.
- Stickers go into the weapon's own slots, 4 to 6 per weapon. A sticker on an occupied slot replaces the old one in the same place, and each slot has a scrape slider.
- Charms hang from the weapon with their pattern and optional swing physics. Sticker slabs take any sticker.
- All 94 glove finishes import with both hands and an armature. Their textures are baked from a port of the game's glove shader and baked again when wear or pattern changes.
- Inspect links, from Steam or the console, import the whole item: finish, wear, pattern, StatTrak, name tag, stickers with custom placement and scrape, and the charm.
- **Perfect World** switches skins and stickers to their Chinese versions where the game has one.
