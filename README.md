# tailspen

Draw on the screen while you coach. Works over replays, videos and web pages on Windows.

## Start

Open `tailspen.exe`. There is nothing to install. It is unsigned, so Windows may warn the first time: choose **More info**, then **Run anyway**. Its icon sits near the clock; quit from there.

## Draw

| Key | What it does |
| --- | --- |
| Hold `` ` `` (above Tab) | Draw until you let go |
| Tap `` ` `` | Keep drawing on, tap again to stop |
| Ctrl + `` ` `` | Freeze the screen to draw on a still, again to return |
| Ctrl + Shift + `` ` `` | Hide or show the toolbar (Ghost Mode) |
| Esc | One step back toward the live screen |

These work only while you draw, so they type normally the rest of the time:

| Key | Tool | Key | Action |
| --- | --- | --- | --- |
| Q | Pen | Z, X, C | Undo, redo, clear |
| W | Highlighter | A, S | Previous, next color |
| E, Shift + E | Arrow, line | D | Fading on or off |
| R | Eraser | F, then mouse wheel | Fade time, 1 to 60 seconds |
| T, Shift + T | Text, numbered steps | 1 to 5 | Your saved presets |
| G | Area brush | Shift + W, Shift + B | Whiteboard, blackboard |
| V, B | Box, ellipse | Shift + S | Screenshot |
| Shift + G | Ground circle | Shift + V | Ground path |
| Mouse wheel | Size | Shift + D | Ring around the mouse |

Hold Shift while drawing a line, box or ellipse to keep it straight, square or round. Every key can be changed in Settings.

## Ground zones

See-through circles and paths that look like they lie on the ground of the map.

- **Circle:** press in the middle and drag out. The edge follows the mouse. A click places a circle of the set size; turn the wheel first to change it. The same size covers the same ground anywhere on the screen.
- **Path:** drag from start to end. The wheel sets its width.
- The eraser removes a zone at its edge, so you can rub out an arrow inside it.
- The tilt fits League's normal camera, in a window or video that fills the screen. In a small video or with a free camera it is slightly off.
- Zones lie over everything. They cannot go behind walls, champions or health bars, and do not follow the camera.

## Replays and videos

Drawings can belong to a moment in a League replay or a video. Go back, and they return. Open it again another day, and they are still there.

**Videos and YouTube:** open them in Chrome or Edge. A video file opens by dragging it into a tab. There is nothing to set up.

**League replays:** connect once.

1. Close League completely.
2. In Settings, under **Replays and videos**, choose **Connect to League**. tailspen adds the one line Riot documents for replay tools to League's settings.
3. Open a replay. tailspen says "Replay connected".

While a replay or video is open, the toolbar has three more buttons.

| Key | What it does |
| --- | --- |
| Alt + 1, Alt + 2 | Go to the previous or next drawing and pause there |
| Alt + 3 | Draw ordinary marks instead, again to return |

- Marks fade on the clock of the replay or video. While it is paused, they stay.
- Freezing also pauses it, and leaving lets it go on.
- Undo, erase and clear only touch what you can see, or did in the last 10 seconds.
- Marks stay at their place on the screen. They do not follow the camera, and they need the same window size as before. Full screen is the easiest.
- A video needs sound. Chrome and Edge tell nothing about silent or muted ones. Turn the sound down in Windows instead.
- Renaming a video file makes it a new video for tailspen.
- Live streams are not followed. Replays only open until League's next patch.

## Good to know

- Marks fade on the live screen and stay on a frozen one.
- Click the tool you are using to see its size, color, line and presets.
- Drag the toolbar to any edge. It stands upright at the left and right, and tucks away until the mouse reaches it. In the middle of the screen it stays open.
- **Lesson recap** (Settings) saves every frozen drawing to a folder for the day.
- Full-screen games must run in borderless or windowed mode for ink to show.
- **Run self-check** in the menu near the clock tests tailspen on your computer in a minute or two and opens a report.

Settings, the drawings of your replays and videos, and the log are in `%LOCALAPPDATA%\tailspen`. tailspen never uses the internet. On the same computer it talks to League, if you connect it, and asks Windows what Chrome and Edge play. It stores no names of videos or players.

## Build

Needs the .NET 10 SDK.

```
dotnet test tests/Tailspen.Core.Tests
dotnet publish src/Tailspen.App -c Release -o publish
```

How it works and why: [docs/design.md](docs/design.md). Icons by others: [THIRD-PARTY.md](THIRD-PARTY.md).
