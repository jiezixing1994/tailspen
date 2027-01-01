# How tailspen works

`Tailspen.Core` decides what should happen and knows nothing about Windows, so it can be tested anywhere. `Tailspen.App` makes the screen match it.

```
keys, mouse, toolbar -> Controller -> InkSession (state) -> Changed -> Controller.Sync -> windows, hotkeys, timers
```

`Controller.Sync` compares the state with what is on screen and fixes the difference. It can run at any time. Add behavior to the state first; do not keep drawing state in windows.

## States

The surface is Live, Frozen or Board. On Live the input mode is Pointer (mouse goes to the app underneath), Held or Latched (mouse draws).

| Event | Live | Frozen | Board |
| --- | --- | --- | --- |
| Draw key down | Pointer becomes Held | ignored | ignored |
| Draw key up, quick and mouse unused | was Pointer: Latched. Was drawing: Pointer | ignored | ignored |
| Draw key up, otherwise | Pointer | ignored | ignored |
| Freeze key | Frozen; live ink moves across and stops fading | Live | one step back |
| Board key | Board; live ink is covered on the board's monitor and its clock stops | Board; still kept underneath | same color: one step back. Other color: switches |
| Last drawing key | Frozen, with the last still and its marks; live ink waits | a still that was brought back: Live. Otherwise only a note | only a note |
| Esc or cursor button | Pointer | Live; a still with marks becomes the last one | what the board covered |
| Monitor change, lock, sleep | Pointer | Live | Live |

Leaving never happens in the middle of a mark. It waits for the mouse buttons, or for the text to be finished. Esc first closes the keys card or the toolbar's options, if they are open.

## Choices that are easy to undo by mistake

- **The live sheet has a 1/255 fill.** Windows sends clicks through fully transparent pixels. `WS_EX_TRANSPARENT` decides whether clicks go through, not the fill.
- **No window takes the keyboard except the text box.** The video player must keep hearing Space.
- **Hotkeys use `RegisterHotKey`, not a keyboard hook.** tailspen never sees what the user types. It reports only presses, so the release of the draw key is polled every 10 ms.
- **Letters are registered only while drawing**, and not while the mouse is on a monitor beside a board.
- **Before a freeze the live ink is taken down, our windows are cloaked and two frames are flushed.** Otherwise the ink would be baked into the still and could not be erased.
- **The session reports a finished mark before it leaves a surface.** The recap is taken at that moment and must be complete.
- **The toolbar asks for the mouse position on a timer.** Mouse events do not arrive over see-through pixels.
- **The pointer is a real Windows cursor** (`InkCursor`). One drawn on the sheet would be a frame or two behind the hand. Its size is the ink's size in physical pixels and is never scaled. Windows only changes the pointer when the mouse moves, so turning drawing on or off sets the mouse to where it already is.
- **One mouse button owns a mark** (`ScreenWindow`). The mark ends where that button came up, but it is reported only when both are up. Drawing may stop at that moment, and the app underneath would get the release of a button it never saw go down.
- **The right button erases with the eraser's size,** set when it goes down. The wheel waits meanwhile.
- **Notes go away when a mark starts,** and the toolbar does not open or fade during one. Nothing may compete with ink.
- **The note's window stays open** and only its content hides. Showing a window again can flash its old picture.
- **The toolbar does not open while a mouse button is down.** Someone is dragging a window or the video's time bar to the edge. While drawing, its whole length opens it, but the mouse has to be there for two looks.
- **Ctrl + Z, Ctrl + Y and Ctrl + Shift + Z go by letter,** the other keys by place. On a German keyboard the place of Z holds a Y.
- **Keys that work outside drawing never get a plain letter** (`Settings.CanHave`), also not through a trade. They would take it away from every other program.
- **A watchdog ends the program if its interface hangs for about 6 seconds.** A hung window over the whole screen would lock the user out.
- **Settings that could not be opened are never saved over.** Damaged ones are kept as `settings.broken.json`.
- **Media pause acts only when exactly one player is playing.** With two, a guess could stop the wrong one. It is not used when a followed replay or video is in view and playing.

## The last frozen drawing

Leaving a frozen screen with marks, by Esc or because the computer is locked, keeps its ink in `InkSession.LastFrozen` and its pictures in `Controller._still`. Alt + ` shows both again.

- **The ink keeps its undo steps,** because it is the same document.
- **Live ink waits beneath it,** as it does beneath a board, and its time starts again afterwards.
- **It works over a replay or video too.** `IsRecalled` makes the session use the kept ink instead of the replay's.
- **A frozen replay does not become the last drawing.** Its marks are saved with their moment already.
- **An empty frozen screen does not replace it.** One that came back and was cleared is forgotten.
- **It needs the same monitors.** Otherwise it is kept, and a note says why.
- **Lesson recap does not save a drawing twice** if nothing changed.

### Kept for the next start

The last frozen drawing and the marks on both boards survive a crash, a restart and an update. `KeptDrawings.cs` writes the files and `Controller.Kept.cs` decides what to write. They are in `%LOCALAPPDATA%\tailspen\kept`: `frozen.json` with a `frozen-….png` for each monitor, `whiteboard.json` and `blackboard.json`.

- **A frozen screen is saved while it is drawn on,** half a second after a change, because a crash in the middle hurts most. The first save also writes the pictures, which takes longer. A mark still being drawn is not in it.
- **The one on screen counts once it has marks, otherwise the last one left.** So undoing everything on a new frozen screen brings the earlier drawing back on disk too, as in memory. Pictures that undo may still need stay until the screen is left.
- **Pictures first, then the file that names them, swapped in.** Each is flushed to the disk. Whatever moment tailspen ends at, the drawing before or the new one is there, never a part.
- **One thread below normal priority does the saving.** Only the newest state of each drawing waits. A failed save is tried again until it works, after the others. After five failures in a row the user is told.
- **The marks are read before the windows open,** so a board can never open without them. The pictures are read when Alt + ` is pressed.
- **Damaged files, and those of a newer tailspen, are moved** with their pictures to a new folder inside `kept`, such as `broken 2027-01-01 093000`, never written over. So is one that another program kept closed at the start, once there is a new drawing to save.
- **Not kept:** undo steps from before the restart, and ink on the live screen, which means nothing over another picture. Marks on replays and videos have their own files.
- **It can be switched off** in Settings, Freeze and screenshots. That deletes the files, except those set aside as above. The drawing still comes back until tailspen closes. Clearing a drawing that was brought back deletes it too. The files never leave the computer.

## Ground zones

`GroundZone.cs` holds all of it. A zone keeps the `GroundView` it was drawn under: the middle of the picture, the distance from the eye to it, and the tilt. The outline is made on a flat ground and projected to the screen. Drawing, the eraser and the monitor check use that one outline.

- **56 degrees down and a 40 degree view from top to bottom** are League's normal camera. Riot does not publish them. They come from two independent open replay tools, and a ring League itself drew in a screenshot fits within 3% (there is a test for it).
- **No zoom is needed.** League zooms by moving the camera, which scales the picture but keeps the shape of a circle.
- **Sizes are lengths on the ground,** given as pixels in the middle of the picture. So one size covers the same ground everywhere and looks smaller at the top.
- **The picture** is League's window if its replay is in view and holds the mouse, otherwise the monitor. `TopWindow.Area` includes a title bar, and a video inside a page is smaller than the monitor, so zones are slightly off there. A board has no ground: `GroundView.Flat`.
- **Under 6 pixels of movement is a click.** A hand never holds the mouse quite still.
- **Shift does not straighten zones,** because Shift picks the tool and may still be down.
- **The eraser takes only the edge,** as with boxes. Rubbing out an arrow must not take the zone around it.
- **Only files with a zone are format 2.** An older tailspen leaves those alone and can still use the others. Settings have no such number: an older tailspen does not know the new tools, keeps the file as `settings.broken.json` and starts with its defaults.
- **The tilt is saved with each mark,** so League's real camera (`/replay/render`) can be used later without changing the files.

## Replays and videos

```
League          -> LeagueReplay               \
                                               -> ReplayState -> ReplayLink.Tick -> InkSession.UseReplay, SetReplayTime
Chrome and Edge -> WindowsMedia -> VideoClock /
```

Both sources are an `IClock` with a thread of its own. They read the time ten times a second and never change a state once it is given out. `ReplayLink` keeps the drawings of both loaded and gives the session a replay document in place of the ordinary live one. In the code, "replay" means either of the two unless it says League.

`LeagueReplay` asks Riot's Replay API on this computer. `ReplayDrawings` recognizes the replay, loads its marks and saves them. A replay document holds the marks of the whole replay and shows those of the current time (`Stroke.From` to `Until`).

- **Frozen screen:** it uses the same document with its time held, so nothing is copied and undo carries over. A mark drawn there with fading off still ends after 3 seconds, or it would cover the rest of the replay.
- **Nothing fades while the replay stands still.** Half-faded marks return to full strength, or a freeze could hold an almost invisible one.
- **Clearing a mark that stays** ends it at that time instead of removing it. It was useful earlier in the replay.
- **Undo** skips changes the user cannot see, unless they are under 10 seconds old. It never lets one step of a mark overtake another step of the same mark.
- **Ordinary ink keeps fading behind a replay,** so old marks do not pop up when the replay closes.
- **The document only changes on the live screen with no mark under way.** If League closes during a freeze, the marks are let go after it.
- **Nothing is saved before the replay is recognized and its file is loaded.** Otherwise a new mark could replace an old file. Marks drawn before that are kept and join the loaded ones.
- **Recognizing:** a code made from the players, sides and champions, plus the length. League does not name the replay. No player names are stored. If League has not said who played after 10 seconds, the exact length alone has to do, in a file named `unknown-...`. If League says it later, those drawings move to the replay's own file. Two replays of the same length (to 0.1 second) share an `unknown` file, so they then show and delete each other's drawings. A moved `unknown` file is kept as `.moved`. If a replay has both its own file and an `unknown` one, the second only joins when League names the players late.
- **What the user looks at** (`ReplayLink.Look`) is checked four times a second, and again when a mark or freeze starts. Without that, a mark drawn right after switching programs was saved in the replay. The window under the mouse decides. With the mouse elsewhere, the last one stays until its middle is covered. A mark made elsewhere is an ordinary one.
- **A freeze belongs to what was in view,** also for marks on another monitor's still.
- **A busy file is tried again,** while loading, saving and for 5 seconds after the replay was closed. Only a file from a newer tailspen is left alone for good.
- **Orders wait while League is seeking,** and go through the same loop as the questions, so an answer from before a seek is never taken for the new time.
- **Another program in front of League:** marks are ordinary there. `TopWindows` goes through the windows from front to back and ignores see-through overlays. It uses the process number League reports and never looks the process up. Only windows built like a browser's are asked which program they belong to.
- **The certificate check is off for this connection only.** League signs its own, and the address is always this computer.

### Videos

Windows keeps a list of what is playing, for the media keys. `WindowsMedia` reads it and `VideoClock` decides, from plain data, which video is open.

- **Only Chrome and Edge count.** They name their window after the tab in front, and that is how the video's window is found. Windows does not tell which window plays. Music from other programs never counts.
- **Chromium shares a position only when something changes.** In between, the time is worked out from the last one and the speed. Measured: 0.08 seconds ahead while playing, exact when paused.
- **A new name or length has to stay the same for half a second.** They change one after the other, and the drawings of one video could open on the next.
- **Recognizing:** a code made from name and channel, plus the length. Files have no channel and need the exact length, because many are called `1.mp4`. The names are not stored. Videos have a folder of their own, so they never mix with replays.
- **A browser shares one thing at a time.** Music started in another tab takes the place of the video. Every order looks the video up again first, so it cannot reach another tab.
- **At the end Chromium stops sharing the video.** The drawings stay until the tab goes, and the time is the end.
- **A length that grows as fast as time passes** is a live stream, which has no fixed time to tie marks to. It can be followed once it has stopped growing for a minute and is not at its end.
- **Chromium shares nothing that has no sound,** or that never played with sound on.

## Recording a lesson

```
ScreenSource (Windows Graphics Capture) ------------------> Recorder -> VideoFile (Media Foundation) -> Mp4Finisher
SoundSource (WASAPI): microphone, computer -> SoundMixer -/
```

Everything comes with Windows 10 version 2004 and later. Nothing is shipped with the program. `Recorder` has a thread of its own, so a busy interface does not disturb it. `RecorderCard` is the whole interface.

- **Time comes from the computer's clock,** never from counting. `RecordingTime` leaves out the pauses. If the computer cannot keep up, pictures are skipped. Media Foundation then repeats the one before, so the picture never runs ahead of the voice. Measured on GitHub's machine with a 2 second gap.
- **Every sound packet carries the time it was heard.** `SoundMixer` puts it there. Sound devices have clocks that are slightly off, so now and then one frame is doubled or left out. Differences over 0.1 seconds count as a gap.
- **Sound is written 0.25 seconds later than the picture,** because it arrives late.
- **The file is written in pieces** (fragmented MP4, about three a second). Each has its own index, so a crash costs less than a second. An ordinary MP4 cannot be read without its last write.
- **`Mp4Finisher` makes it ordinary, in place.** It adds one index at the end, flushes, and then a single 16-byte write turns everything before the index into video data. The video data is never copied, so this is quick for long lessons too. Before that write the file still works as pieces, so it can stop anywhere and be done again.
- **`.unfinished.mp4`** marks a file that is being written. The next start finishes those (`LessonFiles.Rescue`). A file that is damaged before its last piece is kept as it is, because finishing it would cut off the good video after the damage. Only a file under 2 MB with no video in it is deleted.
- **If writing fails or the monitor changes its size,** the file is finished and the recording goes on in another one. After a failure it uses Windows' own encoder instead of the graphics card's.
- **A monitor that is unplugged ends the recording.** Another monitor is never recorded instead.
- **The microphone has three choices:** not chosen, none, or one. Starting needs a choice, and a missing microphone counts as not chosen. One that cannot be opened stops the start. Otherwise a whole lesson could be recorded without its voice.
- **The microphone is closed, not just ignored,** while paused or muted, and when the computer is locked. Only the user starts it again.
- **Exact silence for 6 seconds gets a warning.** A working microphone always has a little noise. One that is switched off delivers zeros.
- **A microphone is taken as one channel,** so a voice on one side of a stereo input is heard on both.
- **Both recording keys work while the screenshot picker is open.** Nothing may keep a recording from stopping.
- **Windows' yellow frame** around a recorded screen is not in the video, but it got into frozen screens, and through them into the video. tailspen asks Windows to leave it out (Windows 11, may be refused) and otherwise removes it from stills (`Screens.WithoutFrame`).
- **Tooltips are windows of their own.** `Theme.Load` keeps them out of recordings too.
- **A monitor is found by Windows' name for it,** because its place changes when another one is unplugged.
- **A jump of over 30 seconds** between two pictures means the computer slept. The video then goes on in another file.
- **`Com.Method`** calls Windows by place in its method table. The numbers follow the order in the Windows SDK headers. That avoids a library for a few dozen calls.

## Docking

`Docking.cs` holds the geometry. The bar turns its *back* to an edge; icons grow and options open the other way. In the middle of the screen it uses the nearer side. If the screen is shorter than the bar, the bar is drawn smaller. Positions are physical pixels.

## Testing

- `dotnet test tests/Tailspen.Core.Tests`: rules, settings, docking, and the League connection against a stand-in with HTTPS.
- `tailspen.exe --self-check REPORT [PICTURES]`: the real program with real input and screen pixels, against a second process that stands in for the player. It ends by listing what it does not cover.

It can also run on Linux under Wine 9 as a normal user, with a compositor. First turn off 3D drawing in Wine, in the registry: `HKCU\Software\Microsoft\Avalon.Graphics`, `DisableHWAcceleration` = 1 (DWORD). With it on, Wine's 3D layer now and then turns the drawing sheet solid black, or deadlocks inside Linux's display library while the screen is copied. Neither happened in 206 freezes with it off.

Three checks fail there: "releasing the key", "tapping" and "clicks go through ink". Wine does not report the state of simulated keys. Releasing, tapping and clicking through work there with real key events, sent with `xdotool`. Quitting also hangs until the watchdog ends it, and hiding or closing a window can block the program for 2 seconds. The message pill hides itself, so a tap of the draw key just then counts as a hold; wait about 4 seconds after a message before testing that.

Wine accepts the call that hides our windows from the screen copy (cloaking) but ignores it. So only the wait below keeps live ink out of a frozen picture there.

### Waiting for a frame

Use `FramesAsync`, for two reasons. WPF raises its rendering event several times for one frame, so counting events returned after 1 to 8 ms, before the ink had left the screen, and marks were baked into the frozen picture. And work that goes on inside that event opens blank windows.

## Not proven yet

On GitHub's Windows machine all checks pass, and so did a run with real Chrome and Edge, a video file, and a stand-in for League. Still unknown, because it needs the user's PC:

- **Speed.** GitHub's machine misses the goal (95% of ink on screen within 30 ms) with up to 61 ms. Reading one pixel there already takes 16 ms, sometimes 29, and drawing without WPF or tailspen takes 32. So the goal cannot be met there. WPF adds up to one more screen refresh now and then. Our see-through sheet was no slower than an ordinary window.
- **YouTube itself.** It did not play on that machine. Also what it shares during advertisements.
- **League itself:** whether the player list is available in replays, how exactly a seek lands, and whether the reported length is the same every time.
- **Recording with a real microphone, a graphics card's encoder, and next to League.** GitHub's machine has none of them. The voice was tested there with a made-up sound card (VB-Cable), with picture and sound within 0.05 seconds. Also how HDR monitors look, and whether Windows leaves out its yellow frame.
- Several monitors with different scaling, and how fast tailspen quits.

## Later

Marks that follow League's camera need the camera's place and angle, from `/replay/render`. Firefox shares its time too, but GitHub's machine has no sound device and Firefox shared nothing there, so it was not measured.
