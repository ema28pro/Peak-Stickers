<div align="center">
<h1>Peak Stickers</h1>

![AI-Guided Development](https://img.shields.io/badge/AI--Guided-Development-8A2BE2?style=flat) 
[![Thunderstore](https://img.shields.io/badge/Thunderstore-PeakStickers-7affd1?style=flat)](https://thunderstore.io/c/peak/p/CoolShitREN/PeakStickers)  
[![Downloads](https://img.shields.io/badge/dynamic/json?url=https%3A%2F%2Fthunderstore.io%2Fapi%2Fexperimental%2Fpackage%2FCoolShitREN%2FPeakStickers%2F&query=latest.downloads&label=Downloads&color=7affd1&style=flat&cacheSeconds=300)](https://thunderstore.io/c/peak/p/CoolShitREN/PeakStickers) 
[![Discord](https://img.shields.io/badge/Discord-Join%20Server-5865F2?style=flat&logo=discord&logoColor=white)](https://discord.gg/GbSE4J7cat)  
**English** · [Español](https://github.com/ema28pro/Peak-Stickers/blob/main/README_ES.md)
</div>


[![Multiple poses generated in the output folder](https://raw.githubusercontent.com/ema28pro/Peak-Stickers/main/img/Captura%20de%20pantalla%202026-11-22%20190435.png)](https://github.com/ema28pro/Peak-Stickers/tree/main/img/examples%201)

| Climb | Shrug | I'm Here | Idle 2 | BackFlip |
| :---: | :---: | :---: | :---: | :---: |
| ![Climb](https://raw.githubusercontent.com/ema28pro/Peak-Stickers/main/img/examples%202/34_A_Scout_Climb_Rope_Down.png) | ![Shrug](https://raw.githubusercontent.com/ema28pro/Peak-Stickers/main/img/01_Shrug.png) | ![I'm Here](https://raw.githubusercontent.com/ema28pro/Peak-Stickers/main/img/01_ImHere.png) | ![Idle 2](https://raw.githubusercontent.com/ema28pro/Peak-Stickers/main/img/02_Idle2.png) | ![BackFlip](https://raw.githubusercontent.com/ema28pro/Peak-Stickers/main/img/22_BackFlip.png) |


Generate **PNG stickers of your PEAK character with their outfit**, in **every pose**, with a **transparent background** and the classic **white sticker border**.

You can see all available poses in the [`img/examples 1`](https://github.com/ema28pro/Peak-Stickers/tree/main/img/examples%201) (emotes & idles) and [`img/examples 2`](https://github.com/ema28pro/Peak-Stickers/tree/main/img/examples%202) (all clips) folders.

## How does it work?

1. Open your **customization notebook** (the passport) in-game.
2. You'll see a new **"Generar stickers"** button in the top-right corner.
3. Click it: the mod captures your character's 3D model in every pose (all 22 emote wheel emotes + 8 idle pose variants) and saves one PNG per pose.
4. The stickers are saved to **`Pictures\PEAK Stickers\<date>`**.

Each sticker is exported in high quality (rendered at 2× and downscaled), with no background and a smooth white border around the character.

![Generate stickers button in the customization notebook](https://raw.githubusercontent.com/ema28pro/Peak-Stickers/main/img/vista_previa.png)

## Requirements

- [BepInExPack PEAK](https://thunderstore.io/c/peak/p/BepInEx/BepInExPack_PEAK/) (automatic dependency on Thunderstore).

## Configuration

Optional: edit `BepInEx/config/ema28pro.PeakStickers.cfg`

| Option | Default | Description |
| --- | --- | --- |
| `OutputDirectory` | *(empty)* | Output folder. Empty = `Pictures/PEAK Stickers`. |
| `OpenFolderWhenDone` | `false` | Open the output folder when finished. |
| `Resolution` | `1024` | Size of each sticker in pixels (512/1024/2048). |
| `BorderWidth` | `12` | Width of the white border in pixels. |
| `IncludeIdlePoses` | `true` | Include the 8 idle pose variants. |
| `SampleTimes` | *(table)* | Sample frame (0..1) per pose. E.g.: `BackFlip=0.45;PlayDead=0.95`. |

### Fine-tuning poses

Each animation has a "sample frame": poses that end in a held position (collapsing, sitting, etc.) are captured **at the end** of the animation, while acrobatic ones (backflip) are captured **at an intermediate frame**. If a pose doesn't look the way you want, adjust its value in `SampleTimes` and generate again.

## Building (optional)

```sh
dotnet build -c Release
```

The Thunderstore package is output to `./artifacts/thunderstore/`. Requires [.NET SDK 10](https://dotnet.microsoft.com/download) and the game installed (to reference its assemblies).

## Community & Support

Have suggestions, bug reports, or want to stay up to date with announcements? Join our [Discord server](https://discord.gg/GbSE4J7cat)!

## Credits

- Built with the [official PEAK mod template](https://github.com/PEAKModding/BepInExTemplate).
- Author: [ema28pro](https:/github.com/ema28pro)
