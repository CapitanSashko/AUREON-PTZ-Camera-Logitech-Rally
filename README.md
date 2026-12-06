<div align="center">

<h1>AUREON PTZ Camera</h1>

<img width="455" height="898" alt="image" src="https://github.com/user-attachments/assets/de202bfc-733b-4958-b217-a7fd33f8ff87" />


<p align="center">
  <a href="https://github.com/CapitanSashko/AUREON-PTZ-Pro/blob/main/README.md">English</a> | <a href="https://github.com/CapitanSashko/AUREON-PTZ-Pro/blob/main/PTZ%20Camera%20Logitech%20Rally/README.uk.md"><strong>Українська</strong></a>
</p>


<p align="center">
**English** | [Українська](README.uk.md)
</p>

<p>
  <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6?style=flat-square&logo=windows" alt="Windows" />
  <img src="https://img.shields.io/badge/.NET-8.0%20%2F%20WinForms-512BD4?style=flat-square&logo=dotnet" alt=".NET" />
  <img src="https://img.shields.io/badge/Protocol-DirectShow%20%2F%20UVC-2563EB?style=flat-square" alt="DirectShow UVC" />
</p>

</div>

---

## Overview

**AUREON PTZ PRO** is a lightweight, hardware-accelerated Windows desktop utility designed for precision Pan-Tilt-Zoom (PTZ), optics, and sensor exposure control of USB UVC cameras (tailored for **Logitech Rally** and compatible conference cameras).

Built with a custom high-DPI dark UI and direct COM interop (`IAMCameraControl`, `IAMVideoProcAmp`, `IVideoWindow`), it provides instant responsiveness without heavy background services.

---

## Key Features

- **Precision Pan / Tilt Control:**
  - Interactive 3×3 directional pad with continuous hold-to-move support and one-click optical centering (`Home`).
  - Three selectable step speed modes: **Fine (`ТОЧНО`)**, **Normal (`НОРМА`)**, and **Fast (`ШВИДКО`)**.
- **Smooth Optical & Digital Zoom:**
  - Custom vector slider, `+` / `−` hold buttons, and mouse-wheel zoom support.
- **Keep-Alive Frame Lock (`УТРИМАТИ`):**
  - Prevents third-party conferencing apps (Zoom, Microsoft Teams, Google Meet) from resetting camera zoom or framing mid-call.
- **Manual Sensor & Optics Control:**
  - Independent **Auto / Manual** toggles and sliders for **Focus**, **Exposure**, and **White Balance (WB)**.
  - Powerline anti-flicker switching (**50 Hz / 60 Hz**).
- **4 Customizable Camera Presets with Smooth Glide:**
  - Cubic ease-in-out motorized transitions between saved Pan/Tilt/Zoom coordinates.
  - Double-click any preset button to rename it; state is automatically persisted in `ptz_state.json`.
- **16:9 Live Sensor Preview (`◉ ВІДЕО`):**
  - Built-in DirectShow preview window (`640×360` scaled to system DPI) that cleanly releases the video stream when toggled off so conferencing apps can claim the camera.
- **System Tray & Global Hotkeys:**
  - Minimize to system tray with quick preset switching and global hotkeys (`Ctrl + Alt + 1..4`).

---

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `↑` / `↓` / `←` / `→` | Tilt Up/Down & Pan Left/Right |
| `+` / `−` or `Mouse Wheel` | Zoom In / Zoom Out |
| `Home` | Smoothly center camera to default position |
| `1` – `4` *(in-app)* | Smooth glide to Preset 01–04 |
| `Ctrl + Alt + 1..4` *(global)* | Trigger Preset 01–04 even when minimized to tray |

---

## Requirements & Build

### Prerequisites
- **OS:** Windows 10 / Windows 11 (x64)
- **SDK:** [.NET 8.0 SDK](https://dotnet.microsoft.com/download) (or Visual Studio 2022 with *.NET desktop development* workload)
- **Hardware:** UVC-compatible PTZ USB camera (e.g., Logitech Rally, Rally Bar, Meetup, PTZ Pro 2)

### Build from Source

```bash
git clone https://github.com/<your-username>/<your-repo>.git
cd <your-repo>
dotnet build -c Release
```

Or open the `.sln` file in **Visual Studio 2022** and press `Ctrl + Shift + B`.

---

## Usage Notes

- **Conferencing Apps (Zoom / Teams / OBS):** Turn off the built-in **`◉ ВІДЕО`** preview in AUREON before starting video in Zoom or Teams, as Windows UVC drivers allow exclusive video stream capture by one application at a time. PTZ control commands (`Pan`, `Tilt`, `Zoom`, `Focus`, `Exposure`) continue working simultaneously during calls.
- **High-DPI Displays:** The interface automatically scales according to Windows DPI and accessibility text scaling settings.

---

## License

This project is distributed under the **MIT License**. See the [LICENSE](LICENSE) file for details.
