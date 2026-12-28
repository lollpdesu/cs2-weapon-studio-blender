# CS2 Weapon Studio

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/lollpdesu)

It is free. If you want to support it, you can buy me a coffee on Ko-fi.

A Windows program and a Blender add-on for Counter-Strike 2 items. You put an item together in the program, see it in a live 3D view and send it to Blender with one click. Models, skins, sounds and animations are read from your own CS2 install.

![The Items tab with an AK-47, its stickers and charm](docs/images/items.png)

Every feature is explained in the [documentation](docs/README.md).

## Install

You need Windows, Counter-Strike 2 and Blender 5.3 or newer.

1. Download `CS2WeaponStudio.exe` from the [latest release](https://github.com/lollpdesu/cs2-weapon-studio-blender/releases/latest) and put it in a folder of its own. There is no installer.
2. Start it. The file isn't signed, so Windows can show a warning about an unknown publisher the first time. **More info > Run anyway** starts it.
3. Close Blender and click **File > Settings > Install Add-on**.
4. Open Blender and switch the add-on on under **Edit > Preferences > Add-ons > CS2 Weapon Studio**. The program then shows *Blender 5.3.1 connected* (with your version) at the bottom right.

If you already have version 2 of the add-on, the button is called **Update Add-on**, and step 4 is not needed.

The program finds the CS2 folder through Steam. If that fails, set it with **File > Choose Counter-Strike 2 Folder**.

### The add-on on its own

`cs2_weapon_studio.zip` in the same release is the add-on without the program. In Blender, open **Edit > Preferences > Add-ons**, click the **⌄** menu in the top right, choose **Install from Disk…** and pick the zip. Restart Blender before installing an update, because Windows keeps the helper library (`pylib.pyd`) locked while it is loaded.

The add-on has its own browser for weapons, gloves, stickers, charms and the Misc items, and imports inspect links. Viewmodels and agents need the program.

### Updates and internet

The program asks GitHub for a newer version at every start and every 12 hours. It downloads the update, checks its checksum and swaps the file when you close it. The matching add-on is part of the program and is installed while Blender is closed. **File > Settings > Updates** turns this off.

The program also goes online to read a Steam inventory when you paste its link. The link to Blender stays on your computer (`127.0.0.1`, port 47615).

## Items

Pick a category on the left or search by name. Short forms such as *ak47* or *m4a1s* work. Skins can be sorted by newest, name or rarity.

The editor at the top sets wear, pattern, StatTrak, name tag, the CS2 or legacy model, wet and frost. A click on a sticker or charm tile opens the list for it. **Extra Sticker** adds more stickers than the weapon has slots.

In the **3D View** (F3) you drag stickers and the charm to where you want them, or type in their position and rotation. The charm swings with the physics settings from its game file. The buttons at the top show the base colour, roughness, metalness or normals.

**Send to Blender** (Ctrl+Enter) imports the item at the 3D cursor with the same settings.

### Inspect links

Paste an inspect link with Ctrl+V. The item opens with its finish, wear, pattern, stickers, charm, StatTrak count and name tag. Ctrl+C copies a link for the item you built. Links from the game, from Steam and from the console work (`csgo_econ_action_preview 00180920F405…`). Older links of the form `…S76561…A…D…` only point to an item on Valve's servers and hold no item data, so they can't be opened.

### Steam inventories

Paste the link of a public inventory, for example `steamcommunity.com/id/name/inventory`. Its items appear on the left with their real wear, pattern, stickers and charms. **Select** marks several of them, and **Import** sends them to Blender one after another and places them on a wall.

### Misc

* Grenades, the C4 with its stickers and code, the healthshot, the defuse kit and the multimeter
* Major trophies with text you can change
* Coins, medals and pins
* Chickens in every breed and look, as chick, young or grown up, with ten hats
* The sticker backing from the game's inspect screen

### Export FBX

**Export FBX…** saves a gun, a knife or gloves for other programs: the model and its textures (base colour, roughness, metalness, normal, AO) as a ZIP or a folder. It asks for 1K, 2K or 4K, an OpenGL or DirectX normal map, and whether the stickers are included. Pearlescence, glitter and holograms depend on the view and can't be in a texture. The charm, StatTrak counter, name tag, armature and animations are left out. The files were tested in Blender only.

## Viewmodels

![The Viewmodel tab with a clip sequence](docs/images/viewmodel.png)

The **Viewmodel** tab shows the weapon in first person, in the arms of any of the 79 agents, with their own gloves or a glove skin.

**View** has FOV, offsets and hand. It also takes console commands, for example `viewmodel_fov 68; viewmodel_offset_x 2.5`. Values outside the game's limits are clamped.

The bar under the 3D view is the clip sequence. **+** adds one of the weapon's animations. Each clip has:

* **Repeat**, how many times it plays in a row
* **Speed**
* **Fade**, the seconds it blends in over the clip before it
* **Hold**, the seconds it stays on its last frame
* **Cut start** and **Cut end**, the frames cut off

Sounds, muzzle flash, casings, tracers and the molotov's fire play along and are sent to Blender too.

## Agents

![The Agents tab](docs/images/agents.png)

The **Agents** tab shows a whole agent with patches, gloves and a weapon, and all third-person animations for it. **T-Pose** gives you the rig without an animation, to pose and animate it yourself.

## In Blender

Select an imported item to change it. Its settings are in **3D Viewport > Sidebar (N) > CS2 Studio**.

**Open CS2 Studio** starts the program. The small button next to it opens a workspace with the add-on's own browser: skins on the left, stickers and charms on the right.

* Skins are shader nodes, so wear and pattern change at once. They can be keyframed: hover over the field and press I.
* Gloves are baked into textures, as in the game. A change bakes them again, which takes about 2 seconds at 512, 4 at 1024 and 12 at 2048 pixels.
* **Replace** in the workspace puts another finish on the selected weapon and keeps its place, stickers and charm.
* **CS2 Look** adds the game's bloom and colours to the render, in the compositor.

### Textures

Textures are packed into the .blend. **File > Settings > Textures** in the program can also save them to a folder, sorted by date, or link them from there. The program asks once a week whether to keep them. **Repair Textures** in Blender loads missing textures again from the game files.

### Viewmodels in Blender

A viewmodel comes as one armature, the *Viewmodel Rig*, with every first-person clip of the weapon as an action, and a camera placed like the game's. The weapon, gloves and charm follow it.

The agent stands around the camera and plays the matching third-person animation. The viewmodel camera sees only the arms and the weapon. Every other camera sees the agent. The arms and weapon are rendered as a layer of their own over the scene, and **Save Both Pictures** writes the two as separate files.

The sidebar has the clip, the sequence with its settings, sounds, effects, FOV and offsets.

**Tweak Layer** puts your own keys on top of a sequence:

* **Pose Mode** selects the rig. Move or rotate bones and key them with **I**. Each key stores only your change, and the game's motion goes on underneath.
* A key holds until the next key. **Key Original** keys the selected bones, or all of them, back to the sequence's own pose at the current frame.
* **Strength** fades the layer. At 0 the sequence plays alone.

### Camera and FOV

CS2 draws the world with a fixed FOV of 90 (the cheat-protected `default_fov`) and the viewmodel on its own at `viewmodel_fov`. Both are measured horizontally on a 4:3 screen, and wider screens keep the vertical angle. The camera is set up the same way: its vertical angle is 73.74°, which is 90 at 4:3 and 106.26° wide at 16:9, so it stays right at any output resolution. Blender's camera panel shows the vertical angle.

The *Viewmodel Space* empty stretches the viewmodel sideways and upwards in the camera's view, by 1.48 at FOV 68 and 1.73 at 60, and leaves the depth as it is. Through the 90° camera that gives the same picture as the game's viewmodel at `viewmodel_fov`. The offsets move the viewmodel in front of the camera in inches: X to the right, Y forward, Z up. The left hand mirrors the whole viewmodel, weapon included, as the game does.

The viewmodel hangs under the camera, so moving, flying or animating the camera takes the arms and weapon along. To fly through a scene, look through the camera, turn on **Lock Camera to View** in the sidebar's **View** tab and use **View > Navigation > Fly** or **Walk**.

Without a camera, the arms stand at the 3D cursor and the FOV and offsets have no effect. **Left** still mirrors them.

## Perfect World

Some finishes, stickers, patches and pins have a version made for the Chinese release of the game, where skulls and similar designs are replaced. **Perfect World** switches to it, for one item in the editor or for all lists at the top right. The files come from `game/csgo_lv/pak01_dir.vpk`.

## Weather

The game draws rain and frost on weapons, knives, gloves and agents' arms when a map sets them. **Wet** and **Frost** put the same effects on an imported item:

* **Wet** darkens rough parts and cloth, makes smooth parts glossy and puts the game's raindrops on surfaces that don't face down. The texture under each drop shifts like under a lens. Stickers keep their colour and gloss and take on the shape of the water. Each drop appears and dries again within a 10 second cycle. **Drops** moves them along that cycle, and **Animate** runs them with the timeline.
* **Frost** covers weapons, gloves and sleeves in white frost with the game's crystal texture. It settles on exposed parts and where the colour has detail, such as seams, edges and scratches. Bare skin gets very little. At 1 it matches the game on a frozen map, and up to 2 adds more. Gloves and arms take no frost while they are wet.

Both are in the program's editor and, after the import, in the sidebar. On a viewmodel the weapon's settings apply to the arms, sleeves and gloves too, keyframes included. Charms stay dry.

Each material gets the node group *CS2 Weather* in front of its Principled BSDF (*CS2 Weather Character* on gloves and arms, *CS2 Weather Sticker* on stickers) and *CS2 Weather UV* on its texture coordinates, with the game's droplet and frost textures. On skins *CS2 Weather Wet* wets the paint before its pearlescence. The textures are placed in the game's UV space and scaled per triangle the way the game measures it. For a skin, turning on **Frost** bakes the skin's colour once, which takes a few seconds, and again after its wear or pattern changes. The groups stay in place after a new skin, a glove bake, new stickers or a new agent. At 0 they leave the material as it was.

## Differences from the game

* **Lighting** is Blender's. Materials feed a Principled BSDF, and holo and foil stickers depend on the lights and HDRI in your scene. The game's cloth shading uses Blender's sheen.
* **Glitter** on guns, stickers and charms has a big and a small size in the game's shader. **Glitter** in the program and in Blender switches between them. Viewmodels start with the small one.
* **Glass** on the molotov and the Butane Buddy is raytraced, where the game shows a reflection map. EEVEE needs **Raytracing** for it.
* **Charm physics** uses the hinges, limits and weights from the charm's game file. The files don't say how fast the swing calms down, so **Damping** is set by eye.
* The **Zeus x27** charge meter always shows 100%.
* The R8's **speedloader** and the loose **shells** of the Nova and the XM1014 are left out.
* The game adds bob and sway from moving and turning, and a view kick when shooting. Viewmodels have the clips only.
* Agents walk and run on the spot, and their steps make no sound. A left-handed viewmodel has a right-handed agent around it.
* Muzzle flashes don't light the weapon in the program's 3D view, and casings don't bounce.
* The game sets the **frost** amount itself, lets it grow in and melts it near heat. **Frost** is the settled state.

## Build it yourself

The program needs the .NET 11 SDK: `dotnet publish -c Release -r win-x64` in `app/CS2WeaponStudio`. It packs the add-on into the file. For the add-on's zip: `blender --command extension build --source-dir cs2_weapon_studio`.

## Roadmap

Planned features are listed in [ROADMAP.md](ROADMAP.md).

## Credits

* Reading the game files uses part of **[SourceIO](https://github.com/REDxEYE/SourceIO)** by REDxEYE (MIT License, see `cs2_weapon_studio/sourceio/LICENSE`): its native helper library (VPK reader, BCn texture decoding, LZ4/Zstd, meshoptimizer decoding) and its binary KeyValues3 reader.
* File layouts, shader expression functions and the decoding of animation clips follow **[ValveResourceFormat / Source 2 Viewer](https://github.com/ValveResourceFormat/ValveResourceFormat)** (MIT License).
* The sticker slot order follows the community guides by **pinkxzy** on Steam ([CS2](https://steamcommunity.com/sharedfiles/filedetails/?id=3168600963), [legacy](https://steamcommunity.com/sharedfiles/filedetails/?id=2590458348)).
* The program also uses ValveResourceFormat, Avalonia, SkiaSharp and other libraries. Their licenses are in [app/licenses](app/licenses/THIRD-PARTY-LICENSES.txt) and under **Help > Licenses**.
* Not affiliated with or endorsed by Valve. Counter-Strike and CS2 are trademarks of Valve Corporation.

## License

GPL-3.0-or-later, see [LICENSE](LICENSE). [NOTICE](NOTICE) adds terms under section 7 of the GPL: a modified version may not use the name "CS2 Weapon Studio" and has to carry its own name and add-on id. A modified version, or any work with code from this add-on, also has to say "Based on CS2 Weapon Studio by Lollp" with a link to this repository, in its README and in its release notes. The bundled SourceIO subset in `cs2_weapon_studio/sourceio/` is MIT licensed by REDxEYE, see its own LICENSE file.

Versions 1.0.0 to 2.1.1 were released under the MIT License. On 2026-12-15 the add-on switched to GPL-3.0-or-later. The releases of those versions were taken down and the commit history was reset. 2.2.0 has the same code as 2.1.1 under the new license. Copies of the old versions downloaded before the switch stay under MIT. [HISTORY.md](HISTORY.md) lists the changes of every version, the old ones included.
