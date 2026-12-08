# Bambu Bar

[bambubar.app](https://bambubar.app) · [Download signed & notarized macOS builds and Windows installers ($9.99 Supporter license)](https://bambubar.app/download) · [Linux releases](https://github.com/rolottr/bambu-bar/releases/latest)

![Bambu Bar window touring three pages: the Printer page with a turning 3D P2S printing in gold PLA Silk+ at 65% with time left, controls, temperatures and fans; the Filament page with Bambu Lab spools by colour name and grams left, a SUNLU spool and the external spool; and All Printers, six printers with the paused one first](.github/assets/showcase.webp)

<p align="center">
  <img src=".github/assets/menubar.webp" width="600" alt="Animated menu bar item showing 66% and 54 minutes left, with its panel open: the 3D printer model, progress, temperatures and AMS spools in grams; the print pauses because the filament ran out, then the panel switches to the list of all six printers">
</p>

**Your Bambu Lab printer, one click away on Mac, Windows, and Linux.**

Bambu Bar is a native desktop monitor for **macOS 26+**, **Windows 10 & 11 (x64 and ARM64)**, and **Linux (Ubuntu GNOME 50, Kubuntu KDE Plasma 6.6, and Omarchy 4.5)** that shows live print progress, time left, nozzle/bed/chamber temperatures, AMS filament spools in grams, a floating always-on-top live camera (`⌘K` / `Ctrl+K`), desktop widgets, multi-printer status (**All Printers**), and native print notifications (finished, failed, paused, HMS errors) over your local network — without keeping Bambu Studio open or hosting a server. Works in both Cloud Mode and LAN Only Mode with no Bambu Lab account, cloud, or telemetry.

MIT-licensed open source — anyone can [build from source](#building-from-source) on macOS, Windows, or Linux. Prebuilt native **Linux** packages are available on [GitHub Releases](https://github.com/rolottr/bambu-bar/releases/latest) (and Polar). Prebuilt **signed & notarized macOS builds and Windows installers** — along with automatic in-app updates and the Hero Supporter badge (one-time **$9.99 USD** Supporter license covering 2 devices across Mac, Windows, and Linux) — are available at [bambubar.app/download](https://bambubar.app/download); the Mac App Store edition is distributed separately.

- **macOS:** Native Swift & SwiftUI menu bar app + desktop widgets (Developer ID signed and notarized). See [Getting started](#getting-started).
- **Windows:** Native system tray app + desktop widgets for Windows 10 & 11 (x64 / ARM64). See [Windows](#windows).
- **Linux:** Native packages for Ubuntu GNOME, Kubuntu KDE Plasma, and Omarchy (plus Flatpak). See the [Linux installation guide](LINUX.md).

[Getting started](#getting-started) · [Windows](#windows) · [Features](#features) · [Widgets](#desktop-widgets) · [Compatibility](#compatibility) · [Building](#building-from-source)

> Independent, community-developed software. Not affiliated with or endorsed by Bambu Lab. The Bambu Lab models listed under [Compatibility](#compatibility) are verified on hardware; the H3C is supported from a real H3C report and the P3C from Bambu Studio's `N11` profile.

## Why this app?

The printer is in another room, and the slicer is a big app to keep open just to see how long is left. Bambu Bar keeps the answer in the menu bar: **64% · 1h 02m**. Click it and a panel shows the job, the stage, temperatures, the spool in use and how much filament is left, with pause, stop, light and speed controls right there.

It talks to the printer directly over your network, the same way Bambu Studio does in LAN mode, so it works with the printer still bound to your Bambu account and nothing goes through a cloud.

## Features

| | What you get |
| --- | --- |
| **Menu bar** | A printer glyph that fills as the print grows, with progress and time left beside it (or just one, or only the icon), and a pause or alert mark when the printer needs you. The **Menu Bar** page sets what it shows and what the panel holds, beside a live preview that changes as you do. |
| **Panel** | The job, its stage ("Heating hotend", "Paused: filament ran out"), percentage, layers, time left and finish time; nozzle, bed and chamber temperatures; AMS spools with what's left and the humidity; printer errors in plain words, in Bambu Lab's own translation, with the code to copy and a link to its wiki page for your model. |
| **Camera** | The printer's live view on the Printer page, in a collapsible preview in the panel, and in its own resizable window that can stay on top. Off by default: turn it on in Settings and for each printer at the bottom of its Printer page; until both are on it's hidden everywhere. It streams only while it's on screen, unless you choose in Settings to keep it connected during prints so it shows at once. X1, H2, P2S, P3C, H3C and X2D use RTSPS (turn on **LAN Only Liveview** on the printer); P1 and A1 use their JPEG stream. |
| **Grams left** | Bambu Lab spools tell the AMS their net weight, so Bambu Bar shows filament left in grams (≈ 810 g), not just a percentage, and how much you have on hand in total. |
| **Named filament** | Bambu Lab spools show their colour by name (Grass Green, Charcoal). Other spools show the maker and product of the preset you set the slot to on the printer or in Bambu Studio, such as SUNLU PLA Matte. |
| **Controls** | Pause, resume, stop (with a confirmation), print speed (Silent, Standard, Sport, Ludicrous) and a chamber light switch. |
| **3D printer models** | Each printer family is modelled in Blender: the P2S/P1S/X1 enclosure, the P3C with its seven-tool rack and AMS 3P hood, the wider dual-nozzle H2, the H3C with its nine-tool rack and AMS 3H hood, the open P1P frame, the A1's arch with its AMS Lite, the A1 mini. In the app it's a live 3D model you can turn with the mouse: the print grows layer by layer in the filament's colour, the bed drops (or the A1's gantry rises) as it goes, the toolhead moves while printing, the AMS spools take their real colours and the chamber light follows the printer's. Widgets use studio renders of the same models. |
| **Knows your model** | What each model has comes from the printer profiles Bambu Lab publishes with Bambu Studio, so you only see what your printer can report: no chamber temperature on an A1 or P1S, no chamber or door on the A series, both nozzles on an H2D, heated-chamber targets on the H2 and X1E, and the build volume and fans on the Printer page. |
| **Window** | A larger view plus fans, nozzle, door, network, storage and firmware; a Filament page with every spool; a Widgets page that tours every widget size and state. |
| **Many printers** | Bambu Bar watches all of them at once. **All Printers** in the window and the grid button in the panel list every printer, the ones that need you first (failed, paused), then by soonest finish. Switch from the printer name at the top of the panel or the window's sidebar, and choose which one the menu bar shows (or let it pick whichever is busy). |
| **Desktop widgets** | Small, medium and large, one per printer if you like, counting down between updates. |
| **Notifications** | Print finished, failed or canceled, paused (filament runout and the like), new printer errors, and optionally when a print starts. |
| **Easy setup** | Finds printers on your network and reads the access codes from Bambu Studio or OrcaSlicer, on this Mac or from a settings file copied from another one. When the slicer knows several printers, **Add All** sets them all up at once. |
| **Appearance** | **Settings → Appearance** picks light, dark or the system's mode, the style (on the Mac Liquid Glass, Tahoe's glass on the panel's modules, the window's cards and the round controls, or Classic, the frosted look of earlier versions; on Windows the look of Windows 11's own apps, with Mica and flat cards, or Bambu Glass, the Mac's soft gradients) and the accent colour of buttons, switches, links and selections: Bambu green, the system's accent, blue, purple, pink, orange or graphite. Printer states keep their own colours. |
| **Mac integration** | Open at Login, no Dock icon while it lives in the menu bar (the icon and menus appear while its window is open), keyboard shortcuts, and it follows the printer when DHCP gives it a new address. |
| **18 languages** | English, Čeština, Deutsch, Español, Français, Italiano, Magyar, Nederlands, Polski, Português (Brasil), Svenska, Türkçe, Русский, Українська, 日本語, 한국어, 简体中文 and 繁體中文. It follows your Mac's language, or the one picked in **Settings → Language**. Printer terms follow Bambu Studio's translations, and printer errors use Bambu Lab's own texts where Bambu publishes them (all but Czech, Turkish and Ukrainian, which show them in English, and Traditional Chinese, which shows the Simplified ones). |
| **Updates** | The App Store version updates through the App Store. Unlicensed direct copies make zero automatic update checks. With an active Hero Supporter license, Bambu Bar checks the Sparkle feed at `https://bambubar.app/appcast.xml` once a day (`SUScheduledCheckInterval` 86400; no license or printer data sent; turn it off in Settings), shows what's new with **Install Update**, **Skip This Version** or **Remind Me Later**, downloads from `https://bambubar.app/api/updates/download?version=X.Y.Z`, verifies the EdDSA and Developer ID signatures, and restarts the app. **Check for Updates…** in the app menu asks right away, and Settings can install updates automatically for Hero Supporters. |

## Getting started

### Requirements

- **macOS 26 Tahoe or later**, Apple silicon or Intel.
- A Bambu Lab printer on the same local network as the Mac.

### Install and connect

1. Download the signed and notarized macOS ZIP from [bambubar.app/download](https://bambubar.app/download) (or [build from source](#building-from-source)), unzip it, and move **Bambu Bar.app** to Applications. Printer monitoring works without a license; enter your supporter key in **Bambu Bar → Manage License…** to enable automatic in-app updates and the Hero Supporter badge. The Mac App Store edition is distributed separately.
2. Open it. The window lists the printers it finds on your network; pick yours. Not listed? Open **Enter address manually** and type the printer's IP address (printer screen → **Settings → Network**); Bambu Bar reads the serial number from the printer. When macOS asks whether Bambu Bar may find devices on your local network, click **Allow**: without it the app can't see or reach any printer, and it says so with a button to the right switch in System Settings.
3. The **access code** usually fills itself in: if Bambu Studio or OrcaSlicer on this Mac has used the printer, Bambu Bar reads the code from its settings. Slicer on another Mac? Drop that Mac's `~/Library/Application Support/BambuStudio/BambuStudio.conf` onto the setup page. Otherwise read it off the printer: **Settings → Network** on its screen shows the 8-character **Access Code**.
4. Click **Connect**. The menu bar starts showing progress as soon as the printer reports in.

The access code is stored in your keychain and only ever sent to the printer. If it changes later (after a factory reset, say) and the slicer has the new one, Bambu Bar offers to use it.

Closing the window keeps Bambu Bar running in the menu bar without a Dock icon. Opened at login, it starts quietly in the menu bar; open it from Spotlight or the menu bar to see the window. **Add Printer…** in the printer picker or in Settings adds another printer.

### Windows

- **Requirements:** Windows 10 version 1903 or later, or Windows 11, on x64 or ARM64, and a Bambu Lab printer on the same local network as the PC.
- **Install:** download `Bambu-Bar-<version>-windows-x64.exe` (most PCs) or `…-windows-arm64.exe` (ARM PCs such as Snapdragon laptops) from [bambubar.app/download](https://bambubar.app/download) (or [build from source](docs/windows.md)) and run it. It installs for your user account only, without administrator rights. The installers aren't code signed yet, so SmartScreen may say "Windows protected your PC": click **More info**, then **Run anyway**.
- **Tray icon:** Bambu Bar lives in the notification area. If Windows hides the icon under the **^** arrow, drag it onto the taskbar to keep it in sight. A click opens the panel; the window has the same pages as on the Mac, with **Tray** in place of Menu Bar.
- **Setup** works as on the Mac: pick a printer the app finds, and the access code comes from Bambu Studio or OrcaSlicer on the PC when they have used the printer. If Windows Firewall asks, allow Bambu Bar on private networks; when the firewall keeps the printers' announcements out, the search says so.
- **Desktop widgets** are drawn by a private copy of [Rainmeter](https://www.rainmeter.net) that comes with the app (nothing else to install; a Rainmeter you use yourself is left alone). Add them from the **Widgets** page. On Windows 10 on ARM the widgets don't run, as Rainmeter needs x64 emulation.
- **Updates** work like the direct Mac download: unlicensed copies make zero update checks. Copies with an active Hero Supporter license (the same key as on the Mac) check `https://bambubar.app/appcast.xml` once a day without license headers, download EdDSA-signed updates via `https://bambubar.app/api/updates/download`, and install automatically.

Building the Windows app is described in [docs/windows.md](docs/windows.md).

### Linux

Prebuilt native Linux packages for Ubuntu GNOME, Kubuntu KDE Plasma, and Omarchy are available on [GitHub Releases](https://github.com/rolottr/bambu-bar/releases/latest) (and at [bambubar.app/download](https://bambubar.app/download)). Choose the package for your desktop in the [Linux installation guide](LINUX.md); each includes matching desktop integration, and the guide also covers Flatpak for other distros.

### About downloaded builds

Direct macOS distribution builds are **universal, Developer ID signed and notarized by Apple**, so they open normally after you download them. Builds you make yourself without a Developer ID certificate, and the artifacts of the [Actions](https://github.com/rolottr/bambu-bar/actions/workflows/build.yml) workflow, are ad-hoc signed: they run on the Mac that built them, but the desktop widget only loads in a Developer ID signed copy.

### Controlling prints

Reading status works in any mode. Pause, resume, stop and speed changes are accepted only when the printer is in **LAN Only** mode with **Developer Mode** on (printer screen → Settings → Network). That's Bambu Lab's rule for third-party apps; without it the printer refuses the command and Bambu Bar says so (the buttons show a lock). The chamber light works either way.

## Desktop widgets

<p align="center">
  <img src=".github/assets/widgets.webp" width="480" alt="The Bambu Bar widget morphing from small to medium to large while a print plays through printing, paused and finished">
</p>

- **Small:** a progress ring with the percentage, time left, the filament going in, and the finish time and layers. Paused, it says why; finished, how long ago and how long it took; idle, the temperatures and loaded spools.
- **Medium:** the rendered printer with the part growing in the filament's colour and the AMS spools in theirs, the job and its progress, finish time, layers and temperatures.
- **Large:** everything: temperature tiles (the chamber where the model has a sensor, otherwise the second nozzle or the part fan), every AMS spool with the grams left, the newest error in plain words and how the last print went.

To add one, right-click the desktop and choose **Edit Widgets…**, search for **Bambu Bar** and drag the size you want onto the desktop or into Notification Center. With more than one printer, right-click a widget and choose **Edit "Printer"** to pick which printer it shows; a widget left empty follows the menu bar printer.

The widget shows what the app last saw, so keep Bambu Bar running (Open at Login does that). While a print runs, the widget projects progress and time left forward on its own between updates.

## Compatibility

The first 14 models are verified on hardware; the H3C is supported from a real report (`shared/scripts/emulator/h3c-sample.json`) and the P3C from Bambu Studio's `N11` profile, both awaiting owner confirmation. What each one shows still differs with its hardware (chamber sensor, nozzles, AMS type, camera transport):

| Printer | Camera | Notes |
| --- | --- | --- |
| **P2S** | RTSPS (LAN Only Liveview) | Development printer; AMS 2 Pro humidity, chamber temperature. |
| **P1S, P1P** | JPEG stream | No chamber sensor; the P1P is an open frame. |
| **X1, X1 Carbon, X1E** | RTSPS (LAN Only Liveview) | Chamber temperature; the X1E's heated chamber target. |
| **X2D** | RTSPS (LAN Only Liveview) | Two nozzles, heated chamber. |
| **A1, A1 mini** | JPEG stream | AMS Lite; no chamber or door. |
| **A2L** | JPEG stream | Large-format open printer. |
| **H2D, H2D Pro, H2C, H2S** | RTSPS (LAN Only Liveview) | Heated chamber; two nozzles except the H2S. Laser and cutting modules aren't controlled. |
| **H3C** | RTSPS (LAN Only Liveview) | Heated chamber; nine-tool rack (shows the mounted nozzle); the built-in AMS 3H with nine slots and per-zone humidity. Its own render with the AMS 3H hood. |
| **P3C** | RTSPS (LAN Only Liveview) | Chamber temperature, four fans (including left aux); seven-tool SwapTek rack; built-in AMS 3P with seven slots and optional HT drying module. Its own render with the AMS 3P hood. |

A sanitised A1 report is in `shared/scripts/emulator/a1-sample.json`.

The printer can be in cloud mode or LAN Only mode; controls need LAN Only with Developer Mode (see above). The camera on X1, H2, P2S, P3C, H3C and X2D printers needs **LAN Only Liveview** turned on in the printer's network settings.

If you try another model, [open an issue](https://github.com/rolottr/bambu-bar/issues) with the model, firmware, macOS version and what worked. Run `--probe` (below) for a report; remove the serial number and access code before posting it.

## How it works

Bambu printers run an MQTT broker on port 8883. Bambu Bar connects to it over TLS 1.2 (the P2S doesn't answer TLS 1.3), signs in as `bblp` with the access code, and accepts the printer only if its certificate chains to Bambu Lab's own certificate authorities, which ship with the app, *and* is issued to the printer's serial number, so no other device on the network can collect the code. It asks once for a full report and then merges the changes the printer sends about once a second.

Printers announce themselves on UDP port 2021; that's how Bambu Bar lists them during setup and notices when one moves to a new address. The widgets read a snapshot the app writes to an app group container on this Mac.

## Privacy and local storage

Bambu Bar talks to your printers on your local network, with no app analytics. Unlicensed copies make zero automatic update checks. Optional Hero Supporter licenses are validated online to enable automatic update checks, automatic updates, and the Hero Supporter badge. When enabled by a Hero Supporter, update checks read `https://bambubar.app/appcast.xml` without license headers and download updates from `https://bambubar.app/api/updates/download` with supporter license headers. License checks send the key, activation ID and a random installation ID, never printer data. Supporter benefits remain active for up to seven days offline after validation; printer monitoring has no license or offline-time limit. The Mac App Store build uses Apple’s distribution. See the [privacy policy](PRIVACY.md).

- **Printers (address, serial, name) and preferences:** local macOS user defaults.
- **Access codes:** your login keychain.
- **Last prints** (for "Last: …" and finish times, only what the app saw while running): `~/Library/Application Support/Bambu Bar/history.json`.
- **Widget snapshot:** `~/Library/Group Containers/<team>.dev.rolottr.BambuBar/printers.json`.

The App Store version is sandboxed, so its settings and history live in `~/Library/Containers/dev.rolottr.BambuBar` instead, and it reads Bambu Studio's access codes only after you choose its folder during setup.

## Building from source

Requirements: Xcode 26 or later and [XcodeGen](https://github.com/yonaskolb/XcodeGen) (`brew install xcodegen`). The direct build uses Sparkle for signed updates.

```sh
git clone https://github.com/rolottr/bambu-bar.git
cd bambu-bar
./scripts/build.sh               # build/App.noindex/Bambu Bar.app (universal, release)
./scripts/install.sh             # copy to /Applications and open it
./scripts/install.sh --build     # rebuild first
```

`build.sh` generates the Xcode project from `project.yml`, builds the app and its widget extension, and signs both with the first **Developer ID Application** identity in your keychain (override with `SIGN_IDENTITY=…`; set `TEAM_ID` to match its team, which names the app group the widget shares). Without one the app is signed ad hoc and works without the widget. `CONFIG=Debug` and `ARCHS=arm64` are available. Builds go into a `.noindex` folder so Spotlight and Launchpad only ever find the installed copy.

`./scripts/test.sh` runs the unit tests, which cover the camera's protocol parsing (RTSP, SDP, Digest sign-in, H.264/H.265 packets and the JPEG stream) with recorded bytes, the Bambu Studio / OrcaSlicer import, network announcements and saved printers.

`./scripts/integration-test.sh` runs the integration tests against two simulators in Docker (`shared/scripts/integration/compose.yaml`), then stops them (`--keep` leaves them running, `ONLY=CameraIntegrationTests` picks a class). The mock fleet runs with serials in mixed case: its settings file keeps a stale code under each uppercase serial and the working one under the lowercase serial, and its printers announce themselves in both spellings, so each must still be one printer that comes online. The mock camera (`shared/scripts/camera/camera.py`) plays good RTSPS (Basic and Digest, H.264 and H.265) and JPEG streams as well as broken and hostile ones: impossible `Content-Length`s, an unsupported codec, fragments from different frames, a stalled handshake. The tests compile the real networking code without the app.

### Package and notarize a release

```sh
NOTARY_PROFILE=<profile> ./scripts/package.sh
```

This makes a universal release build signed with Developer ID, the Hardened Runtime and a secure timestamp, submits it to Apple's notary service, staples the ticket and checks it with Gatekeeper, then writes `build/Bambu-Bar-<version>-macos.zip` and its SHA-256 checksum. The profile is a [notarytool keychain profile](https://developer.apple.com/documentation/security/customizing-the-notarization-workflow) (`xcrun notarytool store-credentials`). Without `NOTARY_PROFILE` it packages the signed build without notarizing.

To verify a download, run this next to both files:

```sh
shasum -a 256 -c Bambu-Bar-1.0.0-macos.zip.sha256
```

### Publish an update

In-app updates use [Sparkle](https://sparkle-project.org):

- **Appcast feed:** `https://bambubar.app/appcast.xml` (anonymous, daily, `SUScheduledCheckInterval` 86400)
- **Download endpoint:** `https://bambubar.app/api/updates/download?version=X.Y.Z` (license-gated by the website with supporter license headers)

Running `NOTARY_PROFILE=notary ./scripts/package.sh` builds, notarizes, verifies the extracted ZIP (`scripts/verify-zip.sh`), signs the exact ZIP with the shared EdDSA key in the login keychain (`SUPublicEDKey` in `Resources/Sparkle-Info.plist`), and writes `build/Bambu-Bar-<version>-macos.release.txt` with the version, build, absolute ZIP path, byte length, SHA-256, EdDSA signature, feed URL, and download URL. Upload that exact ZIP (`Bambu-Bar-<version>-macos.zip`) to Polar File Downloads and update the website's `releases.ts` entry; see [docs/releasing.md](docs/releasing.md) for the full release runbook.

The [GitHub Actions workflow](.github/workflows/build.yml) runs secret scanning, unit and SwiftPM tests, licensing guard self-tests, and builds an ad-hoc signed ZIP on pushes and pull requests. It does not sign, notarize or publish a release.

### Mac App Store build

```sh
./scripts/appstore.sh             # archive + export build/AppStore/Export/Bambu Bar.pkg
UPLOAD=1 ./scripts/appstore.sh    # archive + upload to App Store Connect
./scripts/appstore-media.sh       # 2880×1800 screenshots + 1080p app preview, drawn from the demo printers
```

The **AppStore** configuration (scheme **BambuBar App Store**, also for Product → Archive in Xcode after `scripts/generate.sh`) builds a sandboxed app with Xcode's automatic signing, leaves out the Sparkle update checker and asks for Bambu Studio's folder instead of reading it directly.

### Developing without a printer

- `--demo [printing|preparing|paused|finished|failed|idle|offline|unconfigured]` runs a simulated P2S; add `--fleet` for six printers. Nothing is saved and no network is used.
- `shared/scripts/emulator/printer.py` runs a pretend P2S on `127.0.0.1:8883` (needs `brew install mosquitto`): a TLS MQTT broker that replays a real P2S report, then prints, heats and obeys pause, resume, stop, speed and light. Connect with
  `"build/App.noindex/Bambu Bar.app/Contents/MacOS/Bambu Bar" --connect 127.0.0.1 22E00EMULATOR0 12345678 --insecure-tls`
- `shared/scripts/fleet/run.sh` starts a mock fleet of 18 printers in Docker, one of every Bambu Lab FDM model (P2S, P3C, P1S, P1P, X1, X1C, X1E, X2D, H2D, H2D Pro, H2S, H2C, H3C, A1, A1 mini, A2L) plus a second P3C with its optional HT drying module (reconstructed from Bambu Studio's `N11` profile), printing, paused, failed, finished, idle and one switched off. Each sends only what the real model reports, in its report format and with its placeholders (a P1S's chamber temperature of 5 without a sensor), from Bambu Studio's printer profiles and the real reports in `shared/scripts/emulator`; `python3 shared/scripts/fleet/fleet.py --dump shared/ModelReports` refreshes the copies the unit tests check the app against and opens Bambu Bar against it with `--emulator`. Add `--import` to start on the Add Printer page and try **Add All**, `SSDP=1` to have the printers announce their names and models, `SERIAL_CASE=lower` or `mixed` for serials in another case than their certificates' (see `fleet.py`), `--stop` to stop it. The fleet writes `shared/scripts/fleet/out/BambuStudio.conf` the way Bambu Studio saves LAN printers. Nothing from an `--emulator` run is saved: not the printers, their codes, the history or the widgets' data.
- `--probe <ip> <serial> <access-code|keychain> [seconds] [--raw-filament]` connects to a printer from Terminal and prints what it reports (`keychain` uses the code Bambu Bar saved).
- `--probe-camera <ip> <serial> <access-code|keychain> [seconds] [--model P1S | --jpeg | --rtsp]` opens the camera from Terminal, logs the handshake (certificate, RTSP replies, SDP) and frame rate, and saves the first decoded frame to `$TMPDIR/bambubar-camera.png`. The transport follows the model from `--model` or the serial.
- `scripts/showcase.sh <dir>` screenshots the panel, window and widgets in each demo state; `scripts/make-readme-animations.sh` renders the animations above, offscreen, from the demo printer.
- `shared/scripts/make-hms.py shared/HMS --extra <ha-bambulab>/custom_components/bambu_lab/pybambu/hms_error_text` regenerates the bundled error texts from Bambu Lab's HMS service, every model's catalogue in 16 languages, before a release; the app never downloads them.
- `shared/scripts/make-filaments.py shared/filaments.json` regenerates the filament presets and Bambu Lab colour names from Bambu Studio.
- `artwork/generate_printers.py` builds the printer models in Blender and writes the 3D models (`shared/Printers/*.usdz`) and the widget render layers. Run it headless with `Blender -b --factory-startup -P artwork/generate_printers.py` (add shape names such as `enclosed mini` to build only those), or from a running Blender through its MCP add-on.

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| `⌘0` | All Printers. |
| `⌘1` – `⌘5` | Printer, Filament, Widgets, Settings, About. |
| `⌘7` | Menu Bar. |
| `⌘8` | Notifications. |
| `⌘9` | Activity. |
| `⌘R` | Ask the printer for a full report. |
| `⌘L` | Turn the chamber light on or off. |
| `⌘K` | Open the camera window. |
| `⌘,` | Settings. |

The **Printer** menu also switches printers, adds one, and pauses, resumes or stops the print.

## Credits and license

Created by [Clever Mechanisms](https://clevermechanisms.dev). Released under the [MIT License](LICENSE).

Protocol details, a real P2S report and the HMS error texts Bambu Lab's service no longer lists come from [ha-bambulab](https://github.com/greghesp/ha-bambulab) (MIT), which also provided Bambu Lab's certificate authorities that ship with the app. [Bambuddy](https://github.com/maziggy/bambuddy) and [bambu-cli](https://github.com/tobiasbischoff/bambu-cli) helped map the newer printers, and the access-code import follows [Bambu Studio](https://github.com/bambulab/BambuStudio)'s settings format. Each model's capabilities and build volume follow the printer profiles in Bambu Studio's `resources/printers` and `resources/profiles/BBL/machine`, and filament makers and colour names come from its `resources/profiles/BBL/filament`. In-app updates use [Sparkle](https://sparkle-project.org) (MIT).

The printer models were built for this project in Blender from published outer dimensions; they are visual approximations, not manufacturer CAD, and carry no logos. The generator is in `artwork/`.

Bambu Lab, Bambu Studio, Bambu Handy, AMS and P2S are trademarks of Bambu Lab. This project is not affiliated with Bambu Lab.
