# 🖱️ Mouse Ghost

**Smoother-looking cursor movement on Windows.** Mouse Ghost draws extra cursor copies between the previous and current mouse positions, filling the gaps you see on low refresh rate monitors.
<div align="center">
  
![Illustration: 60 Hz cursor vs Mouse Ghost](assets/preview.jpg)

[![Download Now](https://img.shields.io/badge/_-Download_Now-2ea44f?style=for-the-badge)](https://github.com/Amirhoshein/MouseGhost/releases/tag/v1-0-0) 
[![Online test](https://img.shields.io/badge/_-Live_Demo-00aaFF?style=for-the-badge)](https://amirhoshein.github.io/MouseGhost)
</div>

## ✨ Features

- Selectable rate from the tray menu (120 to 4000 Hz)
- Automatic mouse and monitor Hz detection
- Curved interpolation between real mouse samples (IBRS)
- Option to hide the real cursor and show ghosts only
- Follows the cursor shape (arrow, hand, text, …)
- Click-through overlay
- Start with Windows, quick Turn off / Turn on
- Restores the system cursor if the app closes unexpectedly

## 🚀 Live Demo

You can test different refresh rates, IBRS interpolation, and ghost effects interactively [in your browser.](https://amirhoshein.github.io/MouseGhost).


## 🆚 How is it different from Windows "pointer trails"?

Windows has a built-in option called **Display pointer trails**. It may look similar, but it does the opposite job.

| | Windows pointer trails | Mouse Ghost |
|---|---|---|
| Purpose | Make the cursor easier to **find** | Make its motion look **smoother** |
| What you see | **Old** positions that linger for several frames | Only the path covered **since the last frame** |
| Lifetime of a copy | Several frames, so a tail follows the cursor | One frame, then redrawn for the new movement |
| Positions | Past positions of the cursor | Points filling the gap between the previous and current position |

In short, pointer trails show **where your cursor has been**. Mouse Ghost shows **how it got from one frame to the next**, much like motion blur.

## 💻 Requirements

- Windows 10 or 11 with .NET Framework 4.8 
- Processor : Intel Core i3-3240 / AMD FX-6350 or faster
- Graphics : GeForce 7300 GT / ATI Radeon X1300 or faster

## 🔨 Build from source

Install the [.NET SDK](https://dotnet.microsoft.com/download), then run:

| Script | Output |
|---|---|
| `build-installer.bat` | `publish-setup\MouseGhost-Setup.exe` |
| `build-net48.bat` | `publish-net48\MouseGhost.exe` |
| `b2uild.bat` | `publish\MouseGhost.exe` (.NET 10) |

## 🔐 Security note

When installed in `Program Files`, the installer creates a **self-signed certificate** on your PC, adds it to the trusted certificate stores and signs the app with it. This lets the cursor appear above Task Manager (UIAccess). Uninstalling removes the certificate.

## ⚠️ Limitations

- Custom cursors used by some games and apps are shown as they are.
- The normal cursor is shown on the UAC and lock screens.
- More ghosts mean more GPU usage.

## 🐞 Reporting problems

Open an issue and attach `%AppData%\MouseGhost\crash.log`.

If your cursor stays invisible: press Win + R, run `main.cpl`, open the **Pointers** tab, pick another scheme, click Apply, then switch back.

---

**Keywords:** mouse motion blur, cursor trail, ghost cursor, smooth mouse cursor, fake high refresh rate mouse, show all mouse Hz, 60Hz / 100Hz monitor smooth mouse, mouse frame interpolation
