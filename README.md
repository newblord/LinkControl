# LinkControl

Dashboard UI to control fans, pump and power supply.

LinkControl is a free, open-source, lightweight alternative to Corsair iCUE for **iCUE LINK** cooling and
**Corsair HXi / RMi** power supplies on Windows. It runs in the tray, drives fan and pump curves from coolant,
CPU or GPU temperature, runs RGB effects, and shows live system sensors on a cockpit-style dashboard.

> **Not affiliated with Corsair.** LinkControl is an independent community project. It is not made, endorsed or
> supported by Corsair. "Corsair", "iCUE" and "iCUE LINK" are trademarks of Corsair Gaming, Inc. and are used
> here only to describe compatible hardware.

![Home screen](docs/screenshots/home.png)

<p>
  <img src="docs/screenshots/cooling.png" width="49%" alt="Cooling: fans and pumps by group, profiles, and the fan curve with live readings">
  <img src="docs/screenshots/lighting.png" width="49%" alt="Lighting: effects, colours and a live preview drawn like the hardware">
</p>
<p>
  <img src="docs/screenshots/power.png" width="49%" alt="Power: HXi PSU load, rails, power history and energy">
  <img src="docs/screenshots/system.png" width="49%" alt="System: CPU and GPU with history graphs, memory, and sensors by device">
</p>
<p>
  <img src="docs/screenshots/settings.png" width="49%" alt="Settings: general, devices, lighting hardware, LCD, updates and the log">
</p>

<sub>Screenshots are from demo mode (<code>--demo</code>), which simulates the hardware.</sub>

## Features

| Screen | What it does |
|---|---|
| **Home** | Ring gauges for coolant, GPU, CPU and system power, fail-safe status, and every device grouped into Fans, Memory, AIO Cooler and Power supply with its speed, temperature and live LED colours. Devices can be renamed. |
| **Cooling** | Every fan and pump listed in groups, each following the group settings or with its own: Curve, Fixed or Max. Curves can follow coolant, CPU, GPU, CPU/GPU max, PSU temperature or any sensor: system sensors, QX fan and other LINK device temperatures, or Commander temperature probes. Drag-to-edit curve editor showing the current temperature, what the curve asks for and what the device is actually running at. Switch, create, duplicate, rename and delete profiles beside the fan settings. |
| **Lighting** | Every device with LEDs listed in groups, following All devices or with its own lighting. Static, Breathing, Color shift, Color wave, Spinner, Marquee, Rainbow, Rainbow wave (spans the whole chain) and Temperature effects, showing only the controls each effect uses. Colour wheel, up to 8 colours, brightness and speed, and a live preview drawn like the hardware. |
| **Power** | Shown when a supported Corsair PSU is connected. PSU load, efficiency and temperature gauges. Per-rail voltage, current and power with how loaded each rail is, estimated draw from the wall, and uptime. A power history chart (last 10, 30 or 60 minutes), energy used today, this session and over 7 and 30 days, with an optional cost from your price per kWh (set in Settings). The PSU fan in hardware, fixed or curve mode. |
| **System** | CPU (temperature, package power, clocks, voltage, load) and GPU (core and hot-spot temperature, memory temperature, power, clocks, fan, VRAM) with temperature and load graphs over the last 10, 30 or 60 minutes, and RAM. Every sensor with min and max, grouped by device (click to open or close), with search, type filters, pinning, and sensors that never change hidden unless you ask for them. |
| **Settings** | Start with Windows (elevated logon task), start minimized, critical coolant temperature, electricity price, device status, the PawnIO sensor driver, LCD screens, updates and log. |

A profile holds the cooling, lighting and PSU fan settings. Switch profiles on the Cooling screen or from the tray menu. Profiles are plain JSON in `%AppData%\LinkControl\profiles`, and edits apply live and save automatically.

## Supported hardware

**iCUE LINK System Hub** (USB `1B1C:0C3F`) and the devices on its chain:

- Fans: QX RGB, LX RGB, RX RGB, RX RGB MAX, RX, RX MAX. Fans with a temperature sensor (QX) show it and can use it as a curve source.
- AIO coolers: H100i, H115i, H150i, H170i, TITAN 240, 280, 360 and 420, with coolant temperature and pump control
- Custom loop: XD5 ELITE, XD6 ELITE, XC7 ELITE, XG3 HYBRID, XG7 RGB
- iCUE LINK Adapter: pick what's plugged into it in Settings (1-5x LS350 or 1-4x LS430 Aurora strips, 5000T or 9000D
  case lighting, QX / LL / 8-LED fans, RGB strips, LC100 kit); its LEDs then join the lighting. LinkControl reads the
  hub's device configuration, changes only the adapter's entry and writes it back.
- iCUE COMMANDER DUO connected to the chain: its fan ports are controlled like LINK fans, with their temperature probes
- LCD screens (AIO pump caps, XD5 ELITE LCD, USB `0C4E` / `0C43`): show liquid, CPU, GPU or CPU and GPU temperature,
  with brightness and rotation, set in Settings (with a live preview). The LCD ring's 24 LEDs are part of the pump's
  lighting.
- The adapter, Commander DUO and LCD support follow OpenLinkHub's documentation and haven't been tested on real
  hardware yet; reports are welcome.

**Commander and Lighting Node controllers, older AIOs** (untested on real hardware so far, please report results):

| Controller | USB ID | What LinkControl controls |
|---|---|---|
| Commander PRO (and the Obsidian 1000D's built-in one) | `0C10`, `1D00` | 6 fan headers (3- and 4-pin), 4 temperature probes, 2 ARGB ports |
| Lighting Node PRO / Lighting Node CORE | `0C0B` / `0C1A` | 2 / 1 ARGB ports |
| Commander CORE (Elite Capellix / Elite LCD AIOs), Commander ST | `0C1C`, `0C32` | AIO pump, 6 fans, liquid temperature, temperature probes |
| Commander CORE XT | `0C2A` | 6 fans, temperature probes |
| iCUE COMMANDER DUO (own USB connection) | `0C56` | 2 fans, temperature probes, 2 ARGB ports (LED counts detected) |
| Hydro H100i / H115i Platinum, H100i Platinum SE | `0C18`, `0C17`, `0C19` | pump, 2 fans, liquid temperature, pump-cap and fan LEDs |
| Hydro H60i / H100i / H115i / H150i PRO XT | `0C29`, `0C20`, `0C21`, `0C22` | pump, 2 or 3 fans, liquid temperature, pump-cap LEDs |
| iCUE H100i / H115i / H150i ELITE RGB (black and white) | `0C35`, `0C36`, `0C37`, `0C40`, `0C41` | pump, 2 or 3 fans, liquid temperature, pump-cap LEDs |

Controller fans and pumps appear on the Home and Cooling screens like LINK devices and follow the same curves and fail-safes.
Their temperature probes show up as curve sources (choose **Custom sensor**). On exit, controller fans are parked at a fixed
60% and Commander CORE pumps at 100%, because these devices keep the last speed they were given.

- **Hydro Platinum / PRO XT / ELITE RGB pumps** only have quiet, balanced and extreme modes, so the pump's duty picks
  one: below 60% is quiet, 60-84% balanced, 85% and up extreme. On exit the fans get a liquid-temperature curve the cooler
  runs by itself (30% at 20 °C up to 100% at 45 °C) and the pump goes to balanced. The protocol follows liquidctl.

- **ARGB LED counts:** Commander PRO and Lighting Node ports can't detect what is plugged in, so each port starts at 30 LEDs.
  Pick the port on the **Lighting** screen and set **LEDs on this port** to the total of everything on it (LL fan 16,
  QL fan 34, HD fan 12, ML PRO fan 4). Changes apply immediately and are saved in `settings.json` (`ArgbLedCounts`).
- **Commander CORE family lighting** is off by default, so the controller keeps the lighting saved in it. Turn on
  **Commander CORE lighting (experimental)** in Settings to drive it from LinkControl. This keeps the controller in
  software mode; LED counts come from the controller, and fan/pump speeds are sent both as software commands and as the
  controller's own fixed-speed table, so they hold if software mode drops. Turning it off hands the lighting back.

**Corsair RGB memory** (lighting only, needs the PawnIO driver): Vengeance RGB PRO / PRO SL / RS (DDR4), Dominator
Platinum RGB (DDR4 and DDR5), Vengeance RGB / RS (DDR5) and Dominator Titanium RGB (DDR5). Tested on Vengeance RGB DDR5
(CMH32GX5M2B6000Z30) on an AMD chipset. Modules are found by their RGB controller's ID registers and product ID; unknown
products are left alone. On buses without SMBus block writes (AMD with PawnIO) colours are sent as word writes
(about 13 ms per frame for two modules). Updates run at up to 30 per second and share the bus with the DIMM
temperature readings, plus the `Access_SMBUS.HTP.Method` mutex other monitoring tools use. Modules keep the last
colours after LinkControl exits.
Turn it off with **RGB memory lighting** in Settings.

**Power supplies** over USB: HX750i, HX850i, HX1000i, HX1200i, HX1000i (2022), HX1500i (2022), HX1200i (ATX 3.1),
RM650i, RM750i, RM850i, RM1000i.

**System sensors** through [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor):
Intel and AMD CPUs, NVIDIA, AMD and Intel GPUs, memory, storage and motherboard sensors.

Tested on: iCUE LINK System Hub (firmware 4.1.656) with 9× RX RGB and a TITAN 360, an HX1000i (2022),
a Ryzen 7 9800X3D, an RTX 4080 SUPER, and an ASUS ROG STRIX B850-A. If you have other hardware, please open an
issue with your `linkctl hub` output (see below).

## Download

Grab `LinkControl-<version>-setup.exe` from the [latest release](https://github.com/newblord/LinkControl/releases/latest)
and run it. The installer is self-contained (no .NET install needed) and, all optional, can:

- install the **PawnIO** sensor driver (ticked by default if it isn't already installed)
- stop the Corsair iCUE services and set them to Manual, so iCUE doesn't take the hardware back at boot
- start LinkControl with Windows, minimized to the tray
- add a desktop shortcut

The installer isn't code-signed yet, so Windows SmartScreen may warn you. Choose **More info → Run anyway**, and
check the download against `SHA256SUMS.txt` from the release. Uninstall from Windows Settings → Apps; this removes
LinkControl and its startup task but leaves PawnIO, which other tools may use.

Every push to `main` builds a new release automatically (see [Releases](#releases)).

## Requirements

- Windows 10 or 11 (x64)
- Administrator rights (needed to read CPU and motherboard sensors; the app asks for elevation)
- [.NET 10 SDK](https://dotnet.microsoft.com/download) to build from source
- **iCUE must not be running.** Only one program can drive the hardware at a time. LinkControl checks three ways and
  reconnects within a few seconds once the other program is gone:
  - **Known programs:** while iCUE, its Corsair services, Corsair Link, SignalRGB, OpenRGB, OpenLinkHub or liquidctl
    run, every device is handed back to hardware control and a "Paused" banner explains why.
  - **Devices open elsewhere (any program):** before opening the LINK hub, the PSU or a controller, LinkControl asks
    Windows whether another program has it open, and leaves that device alone if so.
  - **The hub's own mode:** if the LINK hub is already under software control that LinkControl didn't set, it's left
    alone. "Take control anyway" covers control left behind by a program that has since closed.

## Building from source

```powershell
git clone https://github.com/newblord/LinkControl.git
cd LinkControl
dotnet build src/LinkControl.slnx -c Release
dotnet test src/LinkControl.slnx
```

Run it:

```powershell
src\LinkControl.App\bin\Release\net10.0-windows\LinkControl.exe          # real hardware
src\LinkControl.App\bin\Release\net10.0-windows\LinkControl.exe --demo   # simulated devices, no hardware needed
```

### Switching from iCUE

1. Quit iCUE from its tray icon.
2. Stop the Corsair services, and set them to Manual so they don't take the hardware back at boot:
   ```powershell
   Stop-Service CorsairService, CorsairDeviceControlService -Force
   Set-Service CorsairService -StartupType Manual
   Set-Service CorsairDeviceControlService -StartupType Manual
   ```
3. Remove iCUE's own startup entry: turn off "start with Windows" in iCUE's settings. iCUE updates can turn the
   services back to Automatic and re-add this entry, so check again after updating iCUE.
4. Optional: check your hardware with the CLI (see below).
5. Start LinkControl.

> **Never let iCUE and LinkControl control an iCUE LINK hub at the same time.** Their commands interleave on the hub,
> and this has left a hub refusing all control (iCUE reports `SetProperty status: HardwareError (7)`), even after power
> cycles and an iCUE reinstall. LinkControl now refuses to touch the hardware while iCUE is running, and leaves alone a
> hub that rejects software control.

To go back to iCUE: choose **Exit (return control to hardware)** from LinkControl's tray menu, set the two
services back to Automatic, and start iCUE.

### CPU and motherboard sensors (PawnIO)

AMD CPU temperature and power, and motherboard sensors (fan headers, voltages, board temperatures), need the
**[PawnIO](https://pawnio.eu)** driver, which is free, open source (GPL-2.0) and signed. LinkControl ships the
official, unmodified installer in [`third_party/PawnIO`](third_party/PawnIO) and never installs it silently.
Click **Install CPU sensor driver** on the System screen, go through PawnIO's own setup window, and the sensors
reload automatically. To remove it, uninstall PawnIO from Windows Settings → Apps.

## Command-line tool

`linkctl` checks hardware without the GUI:

```powershell
dotnet run --project src/LinkControl.Cli -- scan     # list Corsair HID devices (read-only, safe while iCUE runs)
dotnet run --project src/LinkControl.Cli -- psu      # PSU status
dotnet run --project src/LinkControl.Cli -- hub      # LINK device list and sensors, then back to hardware mode
dotnet run --project src/LinkControl.Cli -- fans 60  # all fans ~60% for 10 s (pump minimum enforced)
dotnet run --project src/LinkControl.Cli -- controllers  # Commander / Lighting Node channels, rpm and probes (read-only)
dotnet run --project src/LinkControl.Cli -- sensors  # CPU/GPU/motherboard temperatures seen by LibreHardwareMonitor
```

## Safety

- **Duty floors:** fans 20%, AIO pumps 50% (TITAN 31%), other pumps 30%, PSU fan 30% in software mode.
- If a curve's temperature sensor disappears, that channel runs at **100%**.
- Above the critical coolant temperature (default 57 °C), **every fan and pump runs at 100%** until it drops 5 °C.
- On exit or crash the hub goes back to **hardware mode** and the PSU fan to **hardware control**.
- Long LED chains are dimmed automatically to stay within the hub port's power budget.

Even so, this is community software that talks directly to your cooling hardware. Keep an eye on temperatures
the first time you use it, and use it at your own risk (see the licence).

## Project structure

```
src/LinkControl.slnx     solution (open this in Visual Studio / Rider)
src/LinkControl.Core     drivers (HID), protocols, fan curves, lighting effects, profiles, control engine
src/LinkControl.App      WPF tray app (cockpit dashboard UI)
src/LinkControl.Cli      linkctl hardware diagnostics
tests/LinkControl.Tests  unit tests: protocol parsing, PMBus LINEAR11, curves, effects, profiles
third_party/PawnIO       official PawnIO driver installer (GPL-2.0)
installer/               Inno Setup script for the Windows installer
tools/MakeIcon.cs        draws the app icon (dotnet run tools/MakeIcon.cs regenerates src/LinkControl.App/Assets)
.github/workflows/       release workflow (builds and publishes the installer)
```

## Releases

[`.github/workflows/release.yml`](.github/workflows/release.yml) runs on every push to `main`. It skips changes
that only touch Markdown docs, and you can also run it from the Actions tab. It:

1. runs the unit tests
2. publishes `LinkControl.exe` and `linkctl.exe` self-contained for win-x64, versioned from `Directory.Build.props` (`1.0.0`; if that tag already exists, the next free patch number such as `1.0.1`)
3. builds the installer from [`installer/LinkControl.iss`](installer/LinkControl.iss) with Inno Setup 6
4. creates a GitHub Release tagged `v<version>` with the installer, `SHA256SUMS.txt`, and notes listing every commit since the previous release (its title plus the bullet points in its message, written by [`.github/scripts/release-notes.ps1`](.github/scripts/release-notes.ps1))

To build the installer locally, install [Inno Setup 6](https://jrsoftware.org/isinfo.php), publish into `out/publish`,
then run:

```powershell
iscc /DAppVersion=1.0.0 /DSourceDir=$PWD\out\publish installer\LinkControl.iss   # output: out\installer
```

## Not implemented yet

- Custom images and animations on LCD screens
- Hydro v2 / Hydro Series AIOs (H80i v2, H100i v2, H115i; Asetek USB, not HID)
- Keyboards, mice and headsets
- Code signing for the installer
- Firmware updates (see [Device firmware](#device-firmware))

## Device firmware

LinkControl shows each device's firmware version (**Settings → Devices**, and `linkctl controllers`) but doesn't update firmware. Corsair doesn't
document how updates work, the firmware files are Corsair's and come from their servers, and a failed update can leave a
hub or pump unable to start. To update firmware:

1. Exit LinkControl from the tray.
2. Start iCUE (set CorsairService and CorsairDeviceControlService back to Automatic if you changed them) and let it update
   your devices.
3. Quit iCUE, set the two services to Manual again, and start LinkControl.

## Updates

LinkControl checks GitHub for a newer release at start-up and every 12 hours (Settings → **Check for updates**). When
one is out you get a tray notification, and Settings and the tray menu offer **Install**:

1. the installer is downloaded from the GitHub release over HTTPS and checked against the release's `SHA256SUMS.txt`
   (a mismatch is deleted and nothing is installed)
2. LinkControl closes, so the fans, pump, PSU and lighting run on their own control for a few seconds
3. setup runs silently with your previous install options, and LinkControl starts again

Turn on **Install updates automatically** to skip the question. The check only sends a request to the public GitHub
API (with a `LinkControl/<version>` user agent). Copies built from source can't update themselves; the button opens the
release page instead.

## Data folder

Settings, profiles and logs live in `%AppData%\LinkControl`. Set the `LINKCONTROL_DATA_DIR` environment variable to use
another folder instead, for example for a portable setup or for trying things out without touching your profiles.

## Logs and problem reports

Everything LinkControl does, and every error with its full stack trace, goes to a daily log in
`%AppData%\LinkControl\logs` (kept for 14 days; a repeating error is written once a minute with a count).
Settings shows how many errors happened this session, with **Open log folder** and **Report a problem on GitHub**.

Reporting opens a pre-filled GitHub issue in your browser with the version, Windows version, detected hardware and the
recent log. Your user name, computer name and personal folder paths are removed first, and nothing is sent until you
review it and click **Submit** with your own GitHub account; LinkControl has no token and never posts by itself. After
an unexpected error or crash, LinkControl offers to open such a report (on the next start, for a crash).

## Contributing

Issues and pull requests are welcome. Useful things to include in a hardware report:

- the output of `linkctl scan` and `linkctl hub` (or `linkctl controllers` for a Commander / Lighting Node)
- what you expected and what happened
- your hub firmware version (shown in the app header)

## Acknowledgements

LinkControl re-implements the hardware protocols from the documentation and research of these projects. No code
was copied from them.

- [OpenLinkHub](https://github.com/jurkovic-nikola/OpenLinkHub): iCUE LINK System Hub protocol
- [liquidctl](https://github.com/liquidctl/liquidctl): Corsair HXi/RMi PSU protocol (PMBus over HID)

Built with:

- [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0): system sensors
- [HidSharp](https://www.zer7.com/software/hidsharp) (Apache-2.0): USB HID access
- [PawnIO](https://github.com/namazso/PawnIO) (GPL-2.0): low-level sensor driver

## License

LinkControl is licensed under the **GNU General Public License v3.0**. See [LICENSE](LICENSE).

Third-party components keep their own licences, as listed above. The bundled PawnIO installer is covered by its own
GPL-2.0 licence; see [`third_party/PawnIO/README.md`](third_party/PawnIO/README.md).
