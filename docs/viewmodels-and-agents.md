# Viewmodels and agents

- [Viewmodels](#viewmodels)
- [The clip sequence](#the-clip-sequence)
- [Agents](#agents)

## Viewmodels

![The Viewmodel tab with a clip sequence](images/viewmodel.png)

The **Viewmodel** tab shows an item in first person.

1. Click the **Weapon** tile and pick a gun, a knife or something from Misc.
2. Click **Agent** for whose arms you see. Empty means the default CT.
3. Click **Gloves** for a glove skin. Empty means the agent's own.
4. Add stickers and a charm as in the [Items](items.md#stickers) tab.
5. Pick a clip, or build a sequence.
6. Click **Send viewmodel to Blender**.

Double-click the weapon or the gloves tile for their wear, pattern and other settings. The most used ones are also beside the 3D view.

### View settings

Click the arrow in the **View** row to open them.

| Setting | What it does |
|---|---|
| **Clip** | The animation that plays |
| **FOV** | `viewmodel_fov`, 60 to 68. A higher value makes the gun smaller |
| **Offset X, Y, Z** | Right and left, away and closer, up and down |
| **Hand** | Right or left |
| **Camera** | Adds a camera in Blender, placed like the game's first-person view |
| **Agent** | Brings the whole agent along: other cameras see them. Needs **Camera** |
| **FPS** | The frame rate of the animations in Blender. The game's are made at 30 |
| Console box | Paste your console commands or a whole autoexec and press Enter. FOV, offsets and hand are read from it |
| **Defaults** | The game's own view: FOV 68, offsets 2.5, 0 and -1.5, right hand |

The 3D view shows the game's first-person view. Drag to turn it freely. Untick **Look around** to go back.

## The clip sequence

The bar under the 3D view plays the game's animations. You can put several in a row. It is the same for viewmodels, agents and chickens.

- **+** adds a clip after the selected one.
- Space plays and stops.
- Drag the ruler at the top to move through the time. The wheel zooms in, Shift + wheel moves sideways.
- Drag a clip to change the order.
- Drag the start or the end of a clip to cut it. Drag the end further out, and the clip holds its last frame.
- Drag the dot on a clip's upper edge to set its fade.
- Right-click a clip for **Duplicate**, **Reset Its Settings** and **Remove**.

The row below has the selected clip's settings as numbers:

| Setting | What it does |
|---|---|
| **Repeat** | How many times it plays in a row |
| **Speed** | 2 is twice as fast |
| **Fade** | Seconds it blends in over the clip before it. The game uses 0 to 0.3 |
| **Hold** | Seconds it stays on its last frame |
| **Cut start**, **Cut end** | Frames cut off |

**Effects** (F) shows muzzle flash, smoke, casings and tracers. **Sound** (M) plays the weapon's sounds, **Volume** sets how loud. Blender gets the sequence with both switches as you left them.

The C4's *Plant* clip types the code on the display. The molotov's cloth burns in *Pull Pin* and *Throw Charge*.

## Agents

![The Agents tab](images/agents.png)

The **Agents** tab shows a whole agent as other players see them.

1. Click the **Agent** tile and pick one of the 79 agents.
2. Click a patch tile, for example **Chest**, and pick a patch. The default agents take none.
3. Click **Weapon** for what they hold, and **Gloves** for a glove skin.
4. Click **Animation** and pick one.
5. Click **Send agent to Blender**.

**Animation** opens a list with groups on the left (Standing, Weapon, Run, Jump, Defuse, Death, MVP and more) and a search over all of them. It stays open, so you can try several. **Also those made for other weapons** adds the menu animations of other weapons. The fingers don't fit exactly then. Several animations in a row work with the [clip sequence](#the-clip-sequence).

**T-Pose** and **A-Pose** are under *Standing*. Sent alone, the agent comes without an animation, ready to be posed. What they hold follows the hand.

| Setting | What it does |
|---|---|
| **Perfect World** | The agent and patches as in the Chinese release |
| **Defuse Kit** | CTs only: worn **While defusing**, **Always** or **Never** |
| **Wires** | The colours of the multimeter's wires in the defuse animations |
| **FPS** | The frame rate of the animations in Blender |

**Face**, **Front**, **Back**, **Left** and **Right** turn the 3D view.

Agents run and walk on the spot. To move them through a scene, animate their rig.
