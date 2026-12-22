# SwipeSlide

Mac-style three-finger touchpad swipes for Windows 11. The windows follow your fingers, using live pictures of what's really in them.

| Gesture | What it does |
|---|---|
| Swipe left or right | Slide to the next or previous window |
| Swipe up | Mission Control: spread out every open window |
| Swipe down | App Exposé: spread out the current app's windows |
| Hold Space over a window | Enlarge it while the key is down (in Mission Control and App Exposé) |
| Click a window | Open it |
| Esc, or swipe the other way | Close the view |

Swipes also work from the bare desktop after Win + D.

## What you need

- Windows 11
- A precision touchpad

Nothing else to install: it builds with the C# compiler that comes with Windows.

## Setup

1. Build it:

   ```powershell
   powershell -ExecutionPolicy Bypass -File build.ps1
   ```

2. Turn off Windows' own three-finger swipes, so the two don't both react. In **Settings > Bluetooth & devices > Touchpad > Advanced gestures**, set the three-finger swipes up, down, left and right to **Nothing**.

3. Run `SwipeSlide.exe`. It sits in the system tray. Right-click its icon to pause it, start it with Windows, or quit.

## Changing how it feels

Swipe length, speed, spacing and dimming are the numbers in the `Feel` class at the top of `SwipeSlide.cs`. Change them and build again.

## Files

| File | What's in it |
|---|---|
| `SwipeSlide.cs` | Touchpad reading, the left and right slide, the tray icon and the tests |
| `Overview.cs` | Mission Control and App Exposé |
| `Peek.cs` | Holding Space to enlarge a window |
| `Zoomer.cs` | Smooth zooming when many windows are open |
| `DesktopState.cs` | Remembering which windows Win + D put away |

`Zoomer.cs` uses a Windows function that Microsoft doesn't document. If it isn't available, SwipeSlide falls back to a slower way of drawing.
