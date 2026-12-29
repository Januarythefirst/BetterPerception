# BetterPerception (更好的感知)

> 原版感知太弱了——为了治好我的眼瞎，我决定加强感知。
>
> *Vanilla Perception is too weak. To cure my blindness, I made Perception stronger.*

A client-side mod for **SPT 5.0** that enhances the Perception skill: on top of the vanilla loot-sense (the white dot), objects in front of you inside your perception sense volume get an additional clean white outline.

> **Beta** — expect rough edges.

## What it does

The vanilla Perception skill feeds a hidden "loot sense": a small sphere travels a short distance in front of your eyes, and when it brushes a loot container or loose item the game shows a white dot in the middle of the screen. In vanilla the numbers are tiny — at Perception 40 the sphere is only **0.18 m** in radius and reaches **1.5 m** ahead.

BetterPerception builds on that exact sense shape (from the game's own `InteractionRaycast` logic) and adds an outline effect on top of it (the vanilla white dot is left untouched):

- **Same shape, bigger** — the sense volume is multiplied by a configurable factor (default **1.35×**). The sphere radius scales with your Perception skill (`0.1 × (1 + skill bonus)`), and the Perception elite bonus switches to the much larger elite sense (1.1 m / 2.35 m).
- **White outline added on top** — the single best candidate inside the sense volume is outlined with the game's native outline renderer (the same screen-space outline shader the game uses elsewhere). No model edits, no material changes — the object itself stays untouched.
- **One target at a time** — candidates are containers and loose items inside the sense volume; the one closest to the center of your screen wins (with a small hysteresis so it does not flicker between two nearby objects).
- **What you'd actually pick up wins** — when the game already shows a pickup / open prompt for a lootable object, that exact object gets the outline.
- **No outline through walls** — line-of-sight is checked against the game's obstruction mask (can be turned off).
- **Only spawned loot** — containers that did not spawn and pooled item templates are ignored.

## Requirements

- **SPT 5.0.x** client (BepInEx 6 / IL2CPP). This is a client plugin only — no server component.
- Works standalone; Fika sessions are fine as it is purely visual and local.

## Installation

1. Extract the archive into your SPT install folder (the folder that contains `BepInEx/`). The archive contains `BepInEx/plugins/BetterPerception/BetterPerception.dll`.
2. Start the game.
3. Optional: press **F12** (Configuration Manager) or edit `BepInEx/config/com.january.betterperception.cfg` to tune the settings.

## Configuration

`BepInEx/config/com.january.betterperception.cfg` (or F12 in game):

| Setting | Default | Description |
| --- | --- | --- |
| `1. Enabled` | `true` | Master switch |
| `2. Vanilla shape multiplier` | `1.35` | The vanilla sense volume (sphere radius and cast length) is multiplied by this. Vanilla: radius `0.1 × (1 + skill)`, cast 1.5 m; elite: 1.1 m / 2.35 m |
| `3. Use perception skill bonus` | `true` | Use the Perception skill's loot-dot buff inside the vanilla radius formula |
| `4. Outline containers` | `true` | Include lootable containers as candidates |
| `5. Outline loose items` | `true` | Include loose items on the ground as candidates |
| `6. Scan rate (Hz)` | `8` | Candidate scan frequency per second |
| `7. Switch hysteresis` | `0.75` | A new candidate must be this much closer to the screen center (ratio) to take the outline |
| `8. Debug log` | `false` | Log target switches (with distance) to the BepInEx log |
| `9. Block line of sight` | `true` | Require clear line of sight to the target (no outline through walls) |

## Good to know

- The outline is the game's own RenderStack outline feature (`Outline` / `OutlineProfile`), so it looks exactly like the vanilla outline style and respects the same camera pipeline.
- At Perception 40 with the default 1.35× multiplier the sense sphere is ~0.24 m in radius and reaches ~2 m ahead — larger than vanilla, and it grows with your skill; Perception elite jumps to a much wider shape.
- The mod only changes what you see — it does not touch loot, skills or anything server-side.
- If you want the outline to show through walls (like the vanilla white dot does), turn off `9. Block line of sight`.

## Building from source

Requires the .NET 10 SDK and a local SPT 5.0 installation (game assemblies are referenced from your own installation and are not redistributed in this repository).

```powershell
# client -> dist/client/BetterPerception.dll
dotnet build Client/BetterPerception.csproj -c Release -p:TarkovDir="C:\SPT"
```

Package layout: `BetterPerception.dll` → `BepInEx/plugins/BetterPerception/`.

## Credits

- Uses the vanilla `Outline` / `Highlight` feature from Enhanced Render Stack — no custom shaders.
- Built for SPT 5.0 (EFT 1.3.x / Unity 6 IL2CPP, BepInEx 6).

## License

MIT — see [LICENSE](LICENSE).
