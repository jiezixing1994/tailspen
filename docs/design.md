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
| Esc or cursor button | Pointer | Live; the still is dropped | what the board covered |
| Monitor change, lock, sleep | Pointer | Live | Live |

Leaving never happens in the middle of a mark. It waits for the mouse button, or for the text to be finished.

## Choices that are easy to undo by mistake

- **The live sheet has a 1/255 fill.** Windows sends clicks through fully transparent pixels. `WS_EX_TRANSPARENT` decides whether clicks go through, not the fill.
- **No window takes the keyboard except the text box.** The video player must keep hearing Space.
- **Hotkeys use `RegisterHotKey`, not a keyboard hook.** tailspen never sees what the user types. It reports only presses, so the release of the draw key is polled every 10 ms.
- **Letters are registered only while drawing**, and not while the mouse is on a monitor beside a board.
- **Before a freeze the live ink is taken down, our windows are cloaked and two frames are flushed.** Otherwise the ink would be baked into the still and could not be erased.
- **The session reports a finished mark before it leaves a surface.** The recap is taken at that moment and must be complete.
- **The toolbar asks for the mouse position on a timer.** Mouse events do not arrive over see-through pixels.
- **A watchdog ends the program if its interface hangs for about 6 seconds.** A hung window over the whole screen would lock the user out.
- **Settings that could not be opened are never saved over.** Damaged ones are kept as `settings.broken.json`.
- **Media pause acts only when exactly one player is playing.** With two, a guess could stop the wrong one. The League client does not take part, so replays there are not paused.

## Docking

`Docking.cs` holds the geometry. The bar turns its *back* to an edge; icons grow and options open the other way. In the middle of the screen it uses the nearer side. If the screen is shorter than the bar, the bar is drawn smaller. Positions are physical pixels.

## Testing

- `dotnet test tests/Tailspen.Core.Tests`: rules, settings, docking.
- `tailspen.exe --self-check REPORT [PICTURES]`: the real program with real input and screen pixels, against a second process that stands in for the player. It ends by listing what it does not cover.

It can also run on Linux under Wine 9 as a normal user, with a compositor. First turn off 3D drawing in Wine, in the registry: `HKCU\Software\Microsoft\Avalon.Graphics`, `DisableHWAcceleration` = 1 (DWORD). With it on, Wine's 3D layer now and then turns the drawing sheet solid black, or deadlocks inside Linux's display library while the screen is copied. Neither happened in 206 freezes with it off.

Three checks fail there: "releasing the key", "tapping" and "clicks go through ink". Wine does not report the state of simulated keys. Releasing, tapping and clicking through work there with real key events, sent with `xdotool`. Quitting also hangs until the watchdog ends it, and windows can take a second or more to close.

Wine accepts the call that hides our windows from the screen copy (cloaking) but ignores it. So only the wait below keeps live ink out of a frozen picture there.

### Waiting for a frame

Use `FramesAsync`, for two reasons. WPF raises its rendering event several times for one frame, so counting events returned after 1 to 8 ms, before the ink had left the screen, and marks were baked into the frozen picture. And work that goes on inside that event opens blank windows.

## Not proven yet

tailspen has not run on real Windows. Unknown until it does: the speed goal (95% of ink on screen within 30 ms), typing over another program, several monitors with different scaling, drawing over the League client, and how fast it quits.

## Later

Marks tied to the replay clock. Riot's Replay API can report and set the time of an opened replay when it is enabled in `game.cfg`. Marks already have their own clock, so this needs a new source of time and storage, not a new ink model.
