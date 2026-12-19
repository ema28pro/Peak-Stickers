# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [0.2.0] - 2026-12-19

### Added

- **Direct animation clip capture:** access all animations from the character's controller (including directional/speed variants) in addition to emotes and idles.
- **Grouped pose variants:** directional and speed variants (`L`, `R`, `F`, `B`, `U`, `D`, `S`, up to 5 per row) are grouped into a single row with segmented buttons on the right; clicking the pose name selects the base animation.
- **Idle `[V]` variant button:** each `Idle1`–`Idle8` row includes a `[V]` button to capture its direct clip variant.
- **Slow-generation warning:** confirmation dialog when a selection will generate more than 30 stickers.
- **Discord community link** in the README.

### Changed

- **Redesigned pose dropdown UI:** segmented rounded-rectangle rows with background-colored dividers, subtle hover/press/selected highlights, full selected pose name in the dropdown caption, and alphabetical (A–Z) sorting without duplicating emotes/idles in the clips list.

### Fixed

- Fixed forward-leaning poses clipping into the camera's near plane by automatically backing up the orthographic camera based on each pose's depth bounds.
- Fixed the pose dropdown overlapping the border thickness slider by reordering the panel and fixing popup z-order.
- Fixed dropdown rows overflowing past the popup's rounded corners while scrolling.

## [0.1.0] - 2026-11-23

### Added

- **"Generar stickers"** button inside the customization passport (customization notebook).
- PNG stickers with a **transparent background** and **white sticker border**, generated from the character's 3D model with its current outfit.
- All poses captured: 22 emote wheel emotes + 8 idle pose variants.
- Pose dropdown in-game: all poses, emotes only, idles only, or a single pose.
- Border thickness slider (0-40 px) directly in the passport UI.
- Sticker-style rounded border (small gaps and details are smoothed out).
- Automatic per-pose camera framing (nothing gets cut off) and auto-crop to fill the image.
- Per-pose sample frame configuration (`SampleTimes`), tuned per animation by default.
- Options: output folder, resolution, border width, include idles, open folder when done.
- README images use absolute URLs so they render on Thunderstore; English store description.
