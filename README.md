# Desktop Cat

A little ginger cat that lives on your Windows desktop. It walks along the taskbar, climbs your windows,
chases your cursor and falls asleep when you leave it alone.

![Every animation frame of the cat](assets/cat_atlas.png)

- Transparent, always on top, no application window, and it doesn't take keyboard focus (except while its menu is open)
- Clicks pass through to the app below unless you move the pointer onto the cat yourself
- One small native `.exe` with no dependencies, written in C# against the Win32 API

## Getting started

You need 64-bit Windows 10 or 11. There is nothing to install: the build uses the C# compiler included in Windows.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
.\DesktopCat.exe
```

To quit, right-click the cat or its tray icon and choose **Goodbye, cat**.

## Living with the cat

| You do | The cat does |
| --- | --- |
| Click | Purrs, swats or startles. Wakes up if asleep |
| Click 4 times quickly | Gets annoyed and runs away |
| Stroke it with the pointer (no click) | Purrs |
| Drag and let go | Dangles, then falls. You can throw it |
| Right-click it, or its tray icon | Menu: chase, play, stretch, nap, size, start with Windows, quit |

On its own it strolls, runs, hops, sits, plays, stretches, chases the pointer, climbs onto window title bars,
and naps on the taskbar, especially when it is tired or you have been away for a few minutes.

## How it works

| File | Purpose |
| --- | --- |
| `tools/ExtractSprites.cs` | Cuts the sprite sheet into 64 cleaned, aligned frames: `assets/cat_atlas.png` |
| `src/Cat.cs` | Behaviour, physics and animation |
| `src/World.cs` | What the cat can sense: windows, taskbar, cursor |
| `src/Sprites.cs` | Scaling, cross-fading and drawing frames |
| `src/Program.cs` | The transparent window, mouse input, menu and settings |
| `src/Native.cs` | Win32 declarations |
| `tests/Simulate.cs` | Simulated soak test and filmstrips |

To change its personality, edit the activity odds in `Choose()` or `WalkSpeed` / `RunSpeed` in `src/Cat.cs`.
Quit the cat before rebuilding.

## Testing

This runs 18 simulated hours of cat life, checks for glitches, and saves filmstrips of the animations to `obj\strips`:

```powershell
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize /unsafe /out:obj\Simulate.exe /r:System.Drawing.dll tests\Simulate.cs src\Cat.cs src\World.cs src\Sprites.cs src\Native.cs
.\obj\Simulate.exe assets\cat_atlas.png obj\strips
```

## Limits

- The Start menu, UAC prompts and exclusive full-screen games are drawn above every normal app, including the cat.
- The cat stays on one monitor. Drag it to move it to another.
