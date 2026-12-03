# VS Code Organizer

A small Windows tray tool that keeps all your VS Code windows in a tidy grid.

If you work with many VS Code windows at once, Windows Snap tends to lose the layout when a window is opened, closed or minimized. This tool puts every VS Code window in its own cell on the main screen and keeps it there.

- One source file, no dependencies, no installer. It builds with the C# compiler that ships with Windows.
- No taskbar button, only a tray icon.
- Event driven, no polling: about 30 MB of memory and close to zero CPU while idle.

## What it does

- **Grid on the main screen.** 2 windows sit side by side, 3 as two on top and one wide below, 4 as 2x2, 5 to 8 in two rows.
- **Overflow to the next screen.** The main screen takes up to 8 windows (configurable). The rest go to the next landscape screen. Portrait screens are never used.
- **Automatic.** The grid is rebuilt when a VS Code window opens, closes or is moved.
- **Stable order.** Each window keeps its cell. A minimized window leaves its cell empty and returns to it when restored. The order survives a restart of the tool.
- **Drag to swap.** Drop a window on another cell and the two trade places. Resizing a window by its edge snaps it back to its cell.
- **Acts as one group.** Switching from another app to one VS Code window brings the others up behind it, like a Windows snap group.
- **Show Desktop.** After Win+D, restoring one VS Code window brings back the whole group.
- **A single window is left alone.** The automatic grid starts with the second VS Code window.
- **Full screen is left alone.** A window in F11 or Zen mode is not touched.

## Install

Requirements: Windows 10 or 11 with .NET Framework 4.x, which is part of Windows.

1. Clone or download this repository.
2. Run `build.cmd`. It creates `VscodeOrganizer.exe` next to the source.
3. Start `VscodeOrganizer.exe`. A blue 2x2 icon appears in the tray. Windows 11 often hides new tray icons behind the arrow; drag it out to keep it visible.
4. Right-click the icon and tick **Start with Windows**.

The start-up entry points to the exe where it is. If you move the folder, untick and tick **Start with Windows** again.

## Use

| Action | Result |
| --- | --- |
| Left-click the tray icon, or `Ctrl+Alt+G` | Organise now and bring all VS Code windows to the front |
| Right-click → **Organise VS Code windows** | Same as above |
| Right-click → **Auto-organise on open/close/drag** | Turn the automatic grid on or off |
| Right-click → **Windows on main screen before using the next** | 4, 6, 8 or 12 |
| Right-click → **Start with Windows** | Add or remove the start-up entry |
| Right-click → **Exit** | Quit |

The automatic grid moves windows but does not raise them, so it never jumps in front of the app you are working in. Organising by hand also brings the grid to the front.

While **Auto-organise** is on, a VS Code window dragged to another place returns to its cell, and a maximized one returns to the grid at the next change. Turn it off when you want a different arrangement for a while.

## How it works

- `SetWinEventHook` reports window show, hide, destroy, minimize, restore, end of move and foreground change. Events for other apps are dropped after a class-name check, and changes are applied 300 ms after the last event.
- A VS Code window is a visible, unowned top-level window of class `Chrome_WidgetWin_1` that belongs to `Code.exe` or `Code - Insiders.exe`.
- The process is per-monitor DPI aware, and positions are corrected for the invisible resize border, so cells line up without gaps.
- Windows on other virtual desktops are ignored.

Settings live in the registry under `HKCU\Software\VscodeOrganizer`. The start-up entry is the `VscodeOrganizer` value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.

## Limits

- Cells are always equal in size within a row. Uneven Snap layouts are not supported.
- A VS Code started as administrator cannot be moved unless the tool also runs as administrator.
- While a VS Code window is not responding, the tool waits for it.
- After a reboot, or after all VS Code windows were closed, the order is taken from where VS Code reopens its windows.

## Develop

`VscodeOrganizer.exe --test` checks the layout rules and returns exit code 0 on success.

## Uninstall

Untick **Start with Windows**, choose **Exit**, delete the folder. To remove the saved settings as well, delete `HKCU\Software\VscodeOrganizer`.

## License

MIT. See [LICENSE](LICENSE).
