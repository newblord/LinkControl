# PawnIO (third-party)

`PawnIO_setup.exe` is the official, unmodified, digitally signed installer for **PawnIO 2.2.0** by namazso.

- Website: https://pawnio.eu
- Driver source code: https://github.com/namazso/PawnIO
- Installer releases: https://github.com/namazso/PawnIO.Setup/releases/tag/2.2.0
- Licence: GPL-2.0, with an exception for independent programs that talk to the driver only through its device I/O control interface. That covers LinkControl, through LibreHardwareMonitor.
- Signer: `CN=namazso.eu, O=namazso, L=Debrecen, C=HU`
- SHA-256: `1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032`

LinkControl never installs PawnIO silently. The installer runs only when you click
**Install CPU sensor driver** in the app. It shows its own setup window, and you can uninstall it from
Windows **Settings → Apps** like any other program.

LibreHardwareMonitor needs PawnIO to read AMD CPU temperature and power, and the motherboard's Super I/O sensors
(fan headers, voltages, board temperatures).
