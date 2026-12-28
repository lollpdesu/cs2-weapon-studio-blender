# Blender

- [The sidebar](#the-sidebar)
- [Weapons and knives](#weapons-and-knives)
- [Charms in the scene](#charms-in-the-scene)
- [Gloves](#gloves)
- [Misc items](#misc-items)
- [Viewmodels](#viewmodels)
- [Agents](#agents)
- [Wet and frost](#wet-and-frost)
- [CS2 Look](#cs2-look)
- [Textures](#textures)
- [The CS2 Studio workspace](#the-cs2-studio-workspace)
- [Sticker materials](#sticker-materials)
- [Add-on preferences](#add-on-preferences)

## The sidebar

![A weapon with its settings in the sidebar](images/blender-weapon.jpg)

Press N in the 3D viewport and open the tab **CS2 Studio**. Select an imported item, and its settings appear at the bottom of the panel.

| Button | What it does |
|---|---|
| **Open CS2 Studio** | Starts the program or brings it to the front. The small button next to it opens [the workspace](#the-cs2-studio-workspace) |
| **CS2 Look** | [The game's bloom and colours](#cs2-look) |
| **Spawn Weapon** | Imports a weapon without a skin |
| The box with the link icon | Paste an inspect link and click **Import**. **Stickers** and **Charm** choose what comes along, the figure icon adds the armature |

## Weapons and knives

- **Wear** and **Pattern** change the skin at once. The lock keeps the wear within the skin's float range; click it for any value.
- **Glitter** switches the size of the glitter flakes.
- **StatTrak™** and **Name Tag** add or remove the part. The field next to them has the kills and the text.
- **Add Charm** hangs a charm on the weapon.

Wear, pattern, kills, charm pattern, wet and frost can be animated: hover over the field and press I.

With an armature, select it and switch to Pose Mode to move the bolt, the magazine or a knife's handles. Stickers, StatTrak, name tag and charm follow.

## Charms in the scene

| Setting | What it does |
|---|---|
| **Physics** | The charm swings when the weapon moves |
| **Pattern** | Changes the colours of many charms |
| **Damping** | How quickly the swing calms down. 0.15 looks like the game |
| **Gravity** | How strongly the charm is pulled down |
| **Slosh** | Charms with liquid: how strongly the liquid moves |
| **Answer Shown** | 8 Ball IGL: how far the answer has come up. Set keyframes for a shake |

The swing is worked out frame by frame from the start of the scene, so play the timeline from the first frame.

## Gloves

Glove skins are baked into textures, as in the game. After a change of **Wear** or **Pattern** they are baked again in the background. Both hands take about 2 seconds at 512 pixels, 4 at 1024 and 12 at 2048. That's why gloves can't be animated.

## Misc items

| Item | Settings |
|---|---|
| C4 | **Digits on the Display** |
| Multimeter | **Wires**. The wires are curves: select one of the small balls on them and move it with G |
| Molotov | **Slosh** for the liquid, **Moving Cloth**, and **Fire** for how bright the cloth burns in first person |
| Trophies | One field for each line of text |
| Chickens | **Hen** or **Pullet**, **Look**, **Hat** |

## Viewmodels

![A viewmodel with its sequence in the sidebar](images/blender-viewmodel.jpg)

For an AK-47 you get the collection *AK-47 First Person* with:

- *AK-47 Viewmodel Rig*: the armature of arms and weapon. Every first-person clip of the weapon is an action on it.
- *AK-47 Viewmodel Camera*: the scene's camera now. The viewmodel hangs on it, so move the camera and everything follows.
- *AK-47 Agent*: the agent around the camera. They play the matching third-person animation, turn with the camera and bend when it looks up or down.

Select the rig, or press Numpad 0 to look through the camera.

| Setting | What it does |
|---|---|
| **Clip** | The animation that plays |
| **Sequence** | Plays a list of clips. **+** and **-** add and remove one, the arrows move it. The settings are those of the [program](viewmodels-and-agents.md#the-clip-sequence), **Fade** is called **Blend In** here |
| **Sounds**, **Volume** | The weapon's sounds as strips in the Video Sequencer. For a rendered video, set **Output > Encoding > Audio** |
| **Effects** | Muzzle flash, casings and tracers. The number next to it is their brightness, **Variation** rolls the dice for each shot anew |
| **FOV**, **X**, **Y**, **Z**, **Left Hand** | The view, as in the console |
| **Save Both Pictures** | Every render also saves the viewmodel alone and the scene without it |
| **Gloves** | Wear and pattern of the gloves |
| The bin | Removes arms, camera and clips. The weapon stays |

### Keys of your own

**Tweak Layer** appears with **Sequence** on. It puts your own keys on top of the game's animation.

1. Click **Pose Mode**. It selects the rig.
2. Go to a frame, move or rotate a bone and press I.
3. Your change holds until the next key. **Key Original** sets a key without a change, so put one before and one after to limit it to that moment.

**Strength** fades the layer, the bin deletes all its keys. The bone `wpn` moves the weapon without the hands.

### Render a viewmodel

Render as usual. The viewmodel is drawn over the scene, so it never cuts into a wall.

- The viewmodel's camera sees arms and weapon. The agent is invisible to it, but their shadow and their mirror image in the scene stay.
- Any other camera sees the agent and no viewmodel.
- Lights and the HDRI of your scene light both. The viewmodel throws no shadow into the scene.

For this the add-on makes two view layers, *Scene* and *Viewmodel*, and puts them together in the compositor. Keep working in your own view layer. It isn't rendered.

**Save Both Pictures** writes `viewmodel####.png` with a transparent background and `scene####.png` to the folder in the field below. `//` is the folder of your .blend file.

EEVEE doesn't show the agent's mirror image in first person. Cycles does.

## Agents

![An agent with their settings in the sidebar](images/blender-agent.jpg)

| Setting | What it does |
|---|---|
| **Clip**, **Sequence** | As with viewmodels |
| **All Animations** | Searches every animation that fits the agent and what they hold |
| **Sounds**, **Effects** | As with viewmodels |
| **Defuse Kit**, **Wires** | As in the program |
| **Eyes** | Pick an object, for example the camera, and the agent looks at it |
| **Gloves** | Wear and pattern |
| The bin | Removes the agent. What they hold stays |

An agent in T-Pose or A-Pose has no action. Select the rig, switch to Pose Mode and pose it.

## Wet and frost

- **Wet** makes surfaces dark and glossy and adds the game's raindrops. **Drops** moves them along their 10 second cycle. **Animate** runs them with the timeline.
- **Frost** covers the item in frost. 1 is the game's frozen map, up to 2 adds more.

On a viewmodel, the weapon's settings also apply to arms, sleeves and gloves. Charms stay dry. Gloves and arms take no frost while they are wet.

## CS2 Look

**CS2 Look** finishes the picture in the compositor like the game: bloom, tone curve and gamma. It sets the view transform to *Standard* and puts it back when you turn it off. Your own compositor nodes stay. **Exposure** makes the picture brighter or darker first.

## Textures

By default all textures are inside the .blend, so the file also works on other computers. The [program's settings](settings-and-help.md#textures) can save them to a folder.

If textures or sticker images are missing, a warning appears at the top of the panel. **Repair Textures** loads them again from the game files. Wear, stickers and everything else stay as they are.

## The CS2 Studio workspace

![The workspace with skins on the left and stickers on the right](images/blender-workspace.jpg)

The small button next to **Open CS2 Studio** adds this workspace. Click it again to lay the areas out anew.

**Left, from top to bottom**

- The selected weapon with its settings
- The skin you picked, with **Import**
- **New Imports**: what the next import gets, from StatTrak to frost
- Categories and skins. A globe marks a skin with a Perfect World version
- **Inspect Link**

Turn on **Replace** to put a skin on the selected weapon instead of importing a new one. It has to be a skin for the same weapon. The button then says **Apply to** and the weapon's name. Place, stickers, charm, StatTrak and name tag stay.

**Right**

- The sticker slots and the charm of the selected weapon. Click a slot, then a sticker below. **Scrape** and the bin are for the active slot.
- **Stickers** and **Charms** switch the list. The coloured buttons show one kind of sticker, for example **Holo**.

## Sticker materials

For a sticker on a model of your own: select the object, open **Material Properties > CS2 Studio Sticker** and click **New CS2 Sticker Material**. **Add Sticker Shader to Material** keeps the material you have and adds the shader.

Under **Textures** you load the sticker's pictures: colour, normal, roughness, holo mask, glitter mask and more. The panels **Sticker Color**, **SFX**, **Wear**, **Base Weapon** and **Sticker Placement** have the shader's values. **Sun** picks the light that drives the holo effect.

## Add-on preferences

**Edit > Preferences > Add-ons > CS2 Weapon Studio**

| Setting | What it does |
|---|---|
| **Counter-Strike 2 Folder** | Found by itself. The magnifier searches again |
| **Pack Textures** | Keeps textures inside the .blend for items imported in Blender |
| **Use Substrate Color** | Weapons without a skin get their bare material colour |
| **Update Sticker List Automatically** | Reads the item list again after a CS2 update |
| **Link to the Desktop Program**, **Port** | The connection to the program. The port has to be the same in both |
| **Program** | Where `CS2WeaponStudio.exe` is. Filled in by itself the first time the program connects |
| **Uninstall Add-on** | Removes the add-on. Your .blend files stay |
