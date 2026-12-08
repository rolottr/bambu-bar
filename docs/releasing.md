# Releasing Bambu Bar

Every version ships from the same commit on `main` (`MARKETING_VERSION` in `project.yml`):

- **Direct macOS & Windows (Polar-only, effective `v3.1.2+`):** prebuilt macOS ZIPs and Windows installers (x64 and ARM64) are distributed exclusively via Polar (`https://bambubar.app/download`) and served to active Hero Supporters via `https://bambubar.app/appcast.xml` and `https://bambubar.app/api/updates/download`. **Never** attach macOS zips, Windows `.exe` installers, their `.sha256` files, `.release.txt` metadata, or `appcast.xml` to GitHub Releases. Copies on `3.0.x` no longer have an automatic GitHub bridge update path; upgrading manually from `https://bambubar.app/download` moves them to `3.1.x+`.
- **GitHub Releases (`v<version>`):** host the 5 native Linux packages (`bambu-bar-gnome_<ver>-1_amd64.deb`, `bambu-bar-plasma_<ver>-1_amd64.deb`, `bambu-bar-bin-<ver>-1-x86_64.pkg.tar.zst`, `Bambu-Bar-<ver>-omarchy-x86_64.tar.zst`, `bambu-bar-bin-<ver>-1-aur.tar.gz`), `SHA256SUMS`, and `rainmeter-<ver>-source.zip` (the GPL-2.0 source offer for bundled Rainmeter).
- **Polar Linux downloads:** mirror the 5 native Linux packages, keeping only the latest version's 5 files (+ `README.md`) enabled; archive older Linux versions on each release.
- **Mac App Store:** built from the same commit with the `APP_STORE` compilation condition and distributed separately via App Store Connect.

`scripts/check-release.sh v<version>` enforces this policy before marking a GitHub Release `--latest`: it verifies all Linux packages, `SHA256SUMS`, and `rainmeter-<ver>-source.zip` on GitHub, fails if any forbidden Mac/Windows binary, checksum, or `appcast.xml` is attached to GitHub, and verifies that the live `https://bambubar.app/appcast.xml` feed contains signed `macos`, `windows-x64`, and `windows-arm64` items pointing to `https://bambubar.app/api/updates/download`.

Windows: see [windows.md](windows.md) for the build. CI builds both installers on every push; the release takes them
from the run of the tagged commit. Updates on Windows come from the same `https://bambubar.app/appcast.xml` feed (one
item per architecture, `sparkle:os="windows-x64"` / `"windows-arm64"` on the enclosure, which Sparkle on the Mac skips),
with the same supporter-license rule and the same EdDSA signing key.

| | Direct (Polar / bambubar.app) | Mac App Store |
| --- | --- | --- |
| Target / scheme | `BambuBar` / BambuBar | `BambuBarAppStore` / BambuBar App Store |
| Built by | `scripts/build.sh` + `scripts/package.sh` | `scripts/appstore.sh` |
| Signing | Developer ID, Hardened Runtime, notarized by Apple | Apple Distribution (Xcode automatic signing), sandboxed |
| Polar supporter license | Included: "Support this project", Manage License…, Hero Supporter badge | Compiled out (checked by `scripts/check-appstore-licensing.sh`) |
| Updates | Sparkle (macOS) and `BambuBar.Core.Updates` (Windows), gated on an active Hero Supporter license: unlicensed copies make zero update checks; active Hero Supporters check `https://bambubar.app/appcast.xml` once a day without license headers and download signed updates via `https://bambubar.app/api/updates/download`. | The Mac App Store |
| Settings, access codes | `~/Library/Preferences/dev.rolottr.BambuBar.plist`; data-protection keychain when a Developer ID provisioning profile is embedded, otherwise transparent fallback to login keychain (read-once in-process cache) | `~/Library/Containers/dev.rolottr.BambuBar`, data-protection keychain only (never reads or deletes login-keychain items; the two editions don't share codes) |
| Bambu Studio's codes | Read directly | Read after the person picks its folder |

Printer monitoring, controls, widgets and the camera are the same on both and never need a license. The license
itself (Polar checkout, activation, offline grace) is described in the README's Privacy section.

## Cutting a release

1. Raise `MARKETING_VERSION` in `project.yml`. Run `python3 scripts/secret-scan.py`, `swift test`, `scripts/test.sh`,
   `scripts/test-direct-licensing.sh`, and `scripts/integration-test.sh` (Docker). Run `scripts/check-translations.sh`:
   command-line builds don't update `shared/Localizable.xcstrings`, so new text would otherwise ship in English. It
   fails on strings missing from the catalog, unused, or not in every language. Text built as a plain `String` doesn't
   reach it; give it `String(localized:)`.
2. **Direct macOS & Windows (Polar + `bambubar.app/appcast.xml`) and GitHub Release (Linux + Rainmeter source):**
   - `NOTARY_PROFILE=notary scripts/package.sh` builds a universal Release bundle signed with Developer ID
     (`PCZ6F8Q9DZ`), runs `strip -S` and release guards (`check-updater.sh`, `check-direct-licensing.sh`,
     `check-release-harness.sh`), notarizes and staples it, writes `build/Bambu-Bar-<version>-macos.zip` and its
     `.sha256`, verifies the extracted ZIP with `scripts/verify-zip.sh` (stapler, Gatekeeper `Notarized Developer ID`,
     `codesign --verify --deep --strict`, universal app & widget slices, `≥ 18` `.lproj`, and all release guards),
     signs the exact ZIP with Sparkle's shared EdDSA key (no `--account`), writes
     `build/Bambu-Bar-<version>-macos.release.txt` (version, build, absolute ZIP path, size bytes, SHA-256, EdDSA
     signature, `https://bambubar.app/appcast.xml`, and `https://bambubar.app/api/updates/download?version=<version>`),
     and reveals the ZIP in Finder (`NO_REVEAL=1` disables Finder reveal in headless/CI runs).
   - Install the notarized ZIP locally with `scripts/install.sh --zip build/Bambu-Bar-<version>-macos.zip` (atomic
     `/Applications`-only install with single-copy verification via `scripts/check-one-copy.sh`).
   - Measure CPU, RSS, and idle wakeups on the installed Release build with `scripts/perf.sh cycle` (or individual modes
     `idle`, `panel`, `panel-closed`, `window`, `after-close`, `page <name>`, `soak`). Results append as JSONL to
     `build/perf/<date>.jsonl` and fail non-zero if over budget (idle / panel-closed / after-close ≤ `1.0%`, panel ≤ `3.0%`).
   - **Developer ID provisioning profile (optional upgrade for data-protection Keychain):** `Keychain.swift`
     attempts `kSecUseDataProtectionKeychain: true` first on every build and silently migrates legacy login-keychain
     items once entitled. Adding `keychain-access-groups` to `Resources/Signing/BambuBar.entitlements` *without* a
     matching embedded Developer ID provisioning profile causes macOS 26 AMFI to SIGKILL the binary on launch; until
     a Developer ID Direct Distribution profile for `dev.rolottr.BambuBar` is exported from Apple Developer Portal,
     embedded as `Contents/embedded.provisionprofile` in `scripts/build.sh`, and paired with `keychain-access-groups`,
     `BambuBar.entitlements` intentionally omits `keychain-access-groups` and `Keychain.swift` falls back to the
     login keychain with a read-once in-process cache.
   - Push the commit and wait for CI to pass on it. `scripts/windows-artifacts.sh` downloads that run's Windows
     installers (`build/Bambu-Bar-<version>-windows-x64.exe`, `-arm64.exe`, their `.sha256`) and the Rainmeter
     source zip (`rainmeter-<ver>-source.zip`); it refuses a failed run or another version. When code signing exists
     (ledger §9), sign both installers with Authenticode here, and write their `.sha256` again.
   - Run `scripts/appcast.sh` to EdDSA-sign both Windows installers with the shared Sparkle key and write
     `build/Bambu-Bar-<version>-windows.release.txt` (exact sizes, SHA-256s, EdDSA signatures, and
     `https://bambubar.app/api/updates/download?version=<version>&os=windows-{x64,arm64}` URLs), plus an optional local
     preview `build/appcast.xml`. This does not require a GitHub release; `UPLOAD=1` is rejected because `appcast.xml`
     is served exclusively by `https://bambubar.app/appcast.xml` and must never be attached to GitHub Releases.
   - **Polar File Downloads sync:**
     - Upload the exact `Bambu-Bar-<version>-macos.zip`, `Bambu-Bar-<version>-windows-x64.exe`, and
       `Bambu-Bar-<version>-windows-arm64.exe` (matching the exact filenames and bytes recorded in `.release.txt`, never
       re-zipped or re-signed after computing the EdDSA signatures) to the macOS/Windows Polar File Downloads benefit,
       keeping earlier versions enabled so historical update URLs stay valid.
     - Upload the 5 native Linux packages from [Linux release assets](#linux-release-assets) to the Linux Polar File
       Downloads benefit, keeping only the latest version's 5 Linux files (+ `README.md`) enabled and archiving older
       Linux versions.
   - **Website & live appcast feed (`https://bambubar.app/appcast.xml`):** add the macOS metadata from
     `build/Bambu-Bar-<version>-macos.release.txt` and the Windows x64/ARM64 metadata from
     `build/Bambu-Bar-<version>-windows.release.txt` to the website's `releases.ts`, deploy the website, and verify
     `curl -fsSL https://bambubar.app/appcast.xml` lists signed `macos`, `windows-x64`, and `windows-arm64` items for
     the new version and `curl -si "https://bambubar.app/api/updates/download?version=<version>"` (plus the
     `&os=windows-x64` and `&os=windows-arm64` variants) returns `401` without license headers.
   - **GitHub Release (`v<version>`):** run `gh release create v<version> --latest=false` with ONLY the 5 native Linux
     packages, `SHA256SUMS`, and `rainmeter-<ver>-source.zip` (the GPL-2.0 source offer for the Rainmeter bundled in the
     Windows app). Never attach macOS zips, Windows `.exe` installers, their `.sha256` files, or `appcast.xml`.
   - **Pre-`--latest` release gate:** run `scripts/check-release.sh v<version> && gh release edit v<version> --latest`
     (pass `SKIP_APPCAST=1` if checking GitHub Linux assets prior to the website deploy). This verifies the GitHub
     Linux + Rainmeter assets, rejects any forbidden Mac/Windows/appcast attachment on GitHub, and verifies all three
     signed items on live `https://bambubar.app/appcast.xml`.
   - Tag the commit (`v<version>`, annotated) and push the tag.
3. **App Store:**
   - Ensure the pre-push guard is installed (`scripts/install-hooks.sh`) so `main-appstore` can never be pushed.
   - `scripts/appstore.sh` retains the archive in `build/AppStore/Archives.noindex/` and exports the installer
     to `build/AppStore/Export/`, checking that the app is sandboxed and has no Sparkle. Run
     `scripts/check-appstore-licensing.sh` on the archived app. `UPLOAD=1 scripts/appstore.sh` uploads to App
     Store Connect. The build number is the date and time.
   - In App Store Connect: wait for processing (TestFlight shows the build), add the version under macOS App,
     select the build, paste "What's New", and submit for review. The listing texts are kept locally in
     `appstore/listing.md` (not in git).
4. Add a line to the log below.

## Linux release assets

All 5 native Linux packages + `SHA256SUMS` publish onto the `v<version>` GitHub release alongside `rainmeter-<ver>-source.zip` (no separate `linux-v<version>-<pkgrel>` pre-release tag; macOS and Windows binaries ship exclusively via Polar and `https://bambubar.app/appcast.xml`). The same 5 Linux packages are mirrored to Polar Linux downloads, where only the latest version's files (+ `README.md`) remain enabled and older versions are archived. Run `scripts/check-release.sh v<version>` before marking `v<version>` `--latest`. See [Linux installation](../LINUX.md) for desktop-specific downloads.

### Native GitHub downloads

Run `linux/scripts/build.sh` from the release source on x86_64 Linux, then `linux/scripts/package-native.sh gnome` or `linux/scripts/package-native.sh plasma` on Ubuntu 26.04 (`dpkg-deb`, `unzip`). On Omarchy run `linux/scripts/package-native.sh omarchy` as an ordinary user with `base-devel` installed. Collect the outputs under `build/linux/native-release/<version>/`.

The Omarchy build uses the generated AUR recipe to produce the pacman package. Publish the matching source payload (`Bambu-Bar-<version>-omarchy-x86_64.tar.zst`), the installable `.pkg.tar.zst`, both Ubuntu `.deb` packages, the AUR recipe archive (`bambu-bar-bin-<version>-1-aur.tar.gz`, containing `aur/PKGBUILD` and `aur/.SRCINFO`), and `SHA256SUMS` directly on the `v<version>` GitHub release. The generated `aur/PKGBUILD` and `aur/.SRCINFO` reference release tag `v<version>` (`releases/download/v$pkgver/Bambu-Bar-$pkgver-omarchy-x86_64.tar.zst`). Compute `SHA256SUMS` over the final Linux artifacts. With one unified `v<version>` tag, replacing a published Linux payload requires bumping the app version—never overwrite a published asset pinned by the AUR `sha256sums`. Test each installed package in its target desktop before publishing.

### Flatpak and standalone companions

On a Linux x86_64 builder with .NET 10, the dependencies in [linux.md](linux.md#build-locally-on-linux), and GNOME Platform/SDK 50:

```sh
BAMBUBAR_COMMIT=$(git rev-parse HEAD) linux/scripts/build.sh
cd build/linux/release/linux-x64
sha256sum -c SHA256SUMS-linux.txt
```

The build generates the Flatpak, GNOME extension, Plasma widget, native KDE/Omarchy UI package and standalone Hyprland helper archive on every builder, without requiring GNOME or Plasma packaging tools. `SOURCE-linux.txt` records the full source commit, version and runtime. The Flatpak contains FFmpeg/layer-shell licenses and source notices. Upload the complete contents of this release directory when publishing: `Bambu-Bar-<version>-linux-x64.flatpak`, `bambu-bar@rolottr.dev.shell-extension.zip`, `Bambu-Bar.plasmoid`, `Bambu-Bar-native-desktop.tar.gz`, `Bambu-Bar-hyprland.tar.gz`, `SHA256SUMS-linux.txt` and `SOURCE-linux.txt`.

Before publication, build the tagged source on the GNOME, KDE and Omarchy hosts; run portable-core, tray, GNOME widget and relevant helper/theme checks; verify version identity and install/run the resulting packages. Desktop companion versions must match the app's release. Build and packaging scripts only write local artifacts: they never push, create a GitHub release or upload files. The existing CI workflow does not yet produce these Linux assets; use the validated Linux builders. ARM64 is supported by the build recipe but must not be advertised or attached as tested until built and run on ARM64 hardware.

## Release log

| Version | Channel | Build | Commit | Date | Status |
| --- | --- | --- | --- | --- | --- |
| 3.2.1 | Polar (Mac) | 202612081327 | `47a38a1` (`v3.2.1`) | 2026-12-08 | Published on Polar (`30898326` bytes) and `bambubar.app/appcast.xml` (`bambubar.app` `703e56a`, `clevermechanisms.dev` `c8919bf`); universal Developer ID signed & notarized (`fd4cd67a-85d0-406c-824e-5a11dedeab54`), zip SHA-256 `8aba5ae524f364b8590e9c7483717e919b3d4c75fdb891957fe36ac588751f38` |
| 3.2.1 | Polar (Windows) | CI run 48059618163 | `47a38a1` (`v3.2.1`) | 2026-12-08 | Published on Polar and `bambubar.app/appcast.xml`, unsigned; x64 (`83888513` bytes) SHA-256 `327f88a44f058d7d57b417d1140943f31f4f2f2974893f04d11da56e08e32385`, ARM64 (`75388008` bytes) SHA-256 `894ee2f6e8329c3c06429ad6f0252c2204b5e617f18d0ee65a1a7c69aff7e15e`; `rainmeter-5.0.0.5293-source.zip` attached on GitHub `v3.2.1` |
| 3.2.1 | GitHub / Polar (Linux) | Local builds on the GNOME, KDE and Omarchy VMs | `47a38a1` (`v3.2.1`) | 2026-12-08 | Published as latest GitHub release `v3.2.1` and latest-only on Polar Linux; GNOME .deb, Plasma .deb, Omarchy pacman package, source payload, and AUR recipe; digests in `SHA256SUMS` |
| 3.2.1 | App Store | 20261208.1332 | `47a38a1` (`v3.2.1`) | 2026-12-08 | Archived and exported locally (`check-appstore-licensing.sh` passed); not uploaded |
| 3.2.0 | Polar (Mac) | 202612081151 | `47bd145` (`v3.2.0`) | 2026-12-08 | Published on Polar (`96a3258c-3f18-48ba-8167-f8ad02380f61`, `30896805` bytes) and `bambubar.app/appcast.xml` (`bambubar.app` `50c50d1`, `clevermechanisms.dev` `8616166`); universal Developer ID signed & notarized (`a53a1fa9-fdc6-43de-b242-166c0a533ef6`), zip SHA-256 `fdb232ee291660c73e3f0792bdf8d6027d955994ee8ca32fd40906020ec8ce6b` |
| 3.2.0 | Polar (Windows) | CI run 48043677885 | `47bd145` (`v3.2.0`) | 2026-12-08 | Published on Polar and `bambubar.app/appcast.xml`, unsigned; x64 (`9916454d-bfa2-475a-9274-5f5a051e898c`, `83904180` bytes) SHA-256 `18c8ade73f8616ebd5ecfa2efc5d8e2c2c7db72d95134a023071627ece648583`, ARM64 (`0ce981df-118b-4465-b8df-67560daab504`, `75414337` bytes) SHA-256 `204ce30467a33327d6462382a58de063ff03406fa402e0ad9b162a8e6aafe10f`; `rainmeter-5.0.0.5293-source.zip` attached on GitHub `v3.2.0` |
| 3.2.0 | GitHub / Polar (Linux) | Local builds on the GNOME, KDE and Omarchy VMs | `47bd145` (`v3.2.0`) | 2026-12-08 | Published as latest GitHub release `v3.2.0` and latest-only on Polar `bambu-bar-linux` (`6a139716`, `0f4b36a0`, `49867ce8`, `f721cb71`, `ec33d1f9`); GNOME .deb, Plasma .deb, Omarchy pacman package, source payload, and AUR recipe; digests in `SHA256SUMS` |
| 3.2.0 | App Store | 20261208.1156 | `47bd145` (`v3.2.0`) | 2026-12-08 | Archived and exported locally (`check-appstore-licensing.sh` passed); not uploaded |
| 3.1.3 | Polar (Mac) | 202612070110 | `v3.1.3` | 2026-12-07 | Published on Polar and `bambubar.app/appcast.xml`; universal Developer ID signed & notarized (`9a9cf749-587d-42cd-b8cd-d5545f25f876`), zip SHA-256 `e503815e4e5ae3fb907037364d36cfb34aebea3fe40d9ad2d8dfc317ecdd4f71` |
| 3.1.3 | Polar (Windows) | CI run 47720441506 | `v3.1.3` | 2026-12-07 | Published on Polar and `bambubar.app/appcast.xml`, unsigned; x64 SHA-256 `fc03eb120f664c7d27c912b37498f5ae9d5bca9297285fdfe69be12dae36d040`, ARM64 SHA-256 `a9fd1fca8f1bd42d4a0f54a0f3a75951d5436d93fa02cb3c9072ed70439e3e29`; `rainmeter-5.0.0.5293-source.zip` attached on GitHub `v3.1.3` |
| 3.1.3 | GitHub / Polar (Linux) | Local builds on the GNOME, KDE and Omarchy VMs | `v3.1.3` | 2026-12-07 | Published as latest GitHub release `v3.1.3` and latest-only on Polar Linux; GNOME .deb, Plasma .deb, Omarchy pacman package, source payload, and AUR recipe; digests in `SHA256SUMS` |
| 3.1.3 | App Store | 20261207.0112 | `v3.1.3` | 2026-12-07 | Archived and exported locally; not uploaded |
| 3.1.2 | Polar (Mac) | 202612041541 | `v3.1.2` | 2026-12-04 | Published; zip SHA-256 `f61be91daaa85b731d18a194cb1f92aa631c4b04f798961fd3dc7db48fc0facf`; Mac/Windows binaries removed from GitHub Releases on 2026-12-05 in favor of Polar-only distribution + `https://bambubar.app/appcast.xml` (legacy `appcast.xml` remained unless cleaned up separately) |
| 3.1.2 | Polar (Windows) | CI run 47356506620 | `v3.1.2` | 2026-12-04 | Published, unsigned; x64 SHA-256 `2711e45fed4bdfa20fdd07deb4c91fbf27d5c1d326dad7d05481f82ce8b37fd4`, ARM64 SHA-256 `c1dc9d8d6f48fb916bded53fad75d746ee61acb0747e94410f6105f2fc5ffc85`; Mac/Windows binaries removed from GitHub Releases on 2026-12-05 in favor of Polar-only distribution + `https://bambubar.app/appcast.xml` (`rainmeter-5.0.0.5293-source.zip` remains on GitHub `v3.1.2`) |
| 3.1.2 | GitHub + Polar (Linux) | Local builds on the GNOME, KDE and Omarchy VMs | `v3.1.2` | 2026-12-04 | Published in `v3.1.2` GitHub release (and Polar Linux downloads); GNOME .deb, Plasma .deb, Omarchy pacman package, source payload, and AUR recipe; digests in `SHA256SUMS` |
| 3.1.2 | App Store | 20261204.1543 | `v3.1.2` | 2026-12-04 | Archived and exported locally; not uploaded |
| 3.1.1 | GitHub (Mac) | 202611301409 | `v3.1.1` | 2026-11-30 | Published; zip SHA-256 `834871f2c198a9b33cdfcc51785343459838e929812af60fddbe422e3d5d5024`; Mac/Windows binaries removed from GitHub Releases on 2026-12-05 (legacy `appcast.xml` remained unless cleaned up separately; `3.1.0+` supporters read `bambubar.app/appcast.xml`) |
| 3.1.1 | GitHub (Windows) | CI run 46423939977 | `v3.1.1` | 2026-11-30 | Published, unsigned; x64 SHA-256 `72719bf64960a4da9a4c91b85d3b75170dcd543ab41f00085d63fadce5d40433`, ARM64 SHA-256 `745184cd802620a4bdeee9ba29b9f00004459249c6b242fc93ab114dda2cdf0a`; Mac/Windows binaries removed from GitHub Releases on 2026-12-05 (`rainmeter-5.0.0.5293-source.zip` remains) |
| 3.1.1 | GitHub (Linux) | Local builds on the GNOME, KDE and Omarchy VMs | `v3.1.1` | 2026-11-30 | Published in unified `v3.1.1` release; GNOME .deb, Plasma .deb, Omarchy pacman package, source payload, and AUR recipe; digests in `SHA256SUMS` |
| 3.1.1 | App Store | 20261130.1413 | `v3.1.1` | 2026-11-30 | Archived and exported locally; not uploaded |
| 3.1.0 | GitHub (Mac) | 202611251745 | `v3.1.0` | 2026-11-25 | Published; zip SHA-256 `1d346e609edab1082f6bfa7b9b99734b1760b4c04b04a8a846ed119fd415ce3d`; Mac/Windows binaries removed from GitHub Releases on 2026-12-05 (legacy `appcast.xml` remained unless cleaned up separately; `3.1.0+` Hero Supporters read `https://bambubar.app/appcast.xml`) |
| 3.1.0 | GitHub (Windows) | Local build on the Windows VM | `v3.1.0` | 2026-11-25 | Published, unsigned; x64 SHA-256 `57fa14e5af919ee027c460d2598a88be483679bf58aaba7f62e6fc18a047f228`, ARM64 SHA-256 `e52f3e7380f3ff2a4db58cf5a6dfcd7db733749aa7ef3d24d8aee308577c9c47`; Mac/Windows binaries removed from GitHub Releases on 2026-12-05 (`rainmeter-5.0.0.5293-source.zip` remains) |
| 3.1.0 | GitHub (Linux) | Local builds on the GNOME, KDE and Omarchy VMs | `linux-v3.1.0-1` | 2026-11-25 | Published, pre-release; GNOME .deb, Plasma .deb, Omarchy pacman package and AUR recipe; digests in its `SHA256SUMS` |
| 3.1.0 | App Store | 20261125.1747 | `v3.1.0` | 2026-11-25 | Archived and exported locally; not uploaded |
| 3.0.0 | GitHub (Mac) | 202611232356 | `v3.0.0` | 2026-11-24 | Published, latest release; includes the unreleased 2.4.0 (Appearance); zip SHA-256 `cd0fecbef09607f321b54ca7e818022dfa58fc89026abd04711cc6f9539496c4` |
| 3.0.0 | GitHub (Windows) | Local build on the Windows VM | `v3.0.0` | 2026-11-24 | Published, unsigned; x64 SHA-256 `3de678ba591c8327fa66733e4123369007b86467021adbee77eda15894866ade`, ARM64 SHA-256 `3843ceb7ec0376471f8dab8d89f506907e9120d792a8a7b14dd25739789f81ee`; with `rainmeter-5.0.0.5293-source.zip` |
| 3.0.0 | GitHub (Linux) | Local builds on the GNOME, KDE and Omarchy VMs | `linux-v3.0.0-1` | 2026-11-24 | Published, pre-release; GNOME .deb, Plasma .deb, Omarchy pacman package and AUR recipe; digests in its `SHA256SUMS` |
| 2.3.2 | GitHub (Mac) | 202611201347 | `v2.3.2` | 2026-11-20 | Published; zip SHA-256 `eb9f967121363e45b8cb2f9c046f8b37ea3ecb5b036249b8fa7ba5284d9a6c56` |
| 2.3.2 | GitHub (Windows) | CI run 44738757152 | `v2.3.2` | 2026-11-20 | Published, unsigned; x64 SHA-256 `2913e83b5f14a2143523eb1c58600c432851d08d7729b9a51ae2ba5b91648702`, ARM64 SHA-256 `99561b819a7ec4366fd23b62fe26d7f321e8bdbc3f7e8b2bfaccf394bdd11c36`; with `rainmeter-5.0.0.5293-source.zip` |
| 2.3.1 | GitHub (Mac) | 202611171153 | `v2.3.1` | 2026-11-17 | Published; zip SHA-256 `fbd858c13f6f165c8d44a205b782cdc0df59e58e7cc0c02cb5d96c39a583fe29` |
| 2.3.1 | GitHub (Windows) | CI run 44068579378 | `v2.3.1` | 2026-11-17 | Published, unsigned; x64 SHA-256 `11370366deaa4a7cb6e5183f69b53432a8a1184ab28464819f1da1a4e527e506`, ARM64 SHA-256 `1fe69ac7c6886c30c8d4e55a537ce70e7d460f5a438092b3481f73395ab82eb4`; with `rainmeter-5.0.0.5293-source.zip` |
| 2.3.0 | GitHub (Mac) | 202611161712 | `v2.3.0` | 2026-11-16 | Published; includes the unreleased 2.2.4; zip SHA-256 `095fb2dbae59f2263266c7dd242a8a0bd55f90c4244f358d0b64589c22e55857` |
| 2.3.0 | GitHub (Windows) | CI run 43904888989 | `v2.3.0` | 2026-11-16 | Published, unsigned; x64 SHA-256 `b741d6267f2708d2605cc37c2e635ddfb920320ece257000895007d8b0f3122c`, ARM64 SHA-256 `d7801fb5f1f861925833c208980faa1be8c0aa51a19cf89f4d3bc7b131b1713c`; with `rainmeter-5.0.0.5293-source.zip` |
| 2.2.3 | GitHub (Mac) | 202611151845 | `v2.2.3` | 2026-11-15 | Published; zip SHA-256 `25669f51df3da70a4a4e532bc05fd27f3a447f4e3232e336dab2ee61011f30a2` |
| 2.2.3 | GitHub (Windows) | CI run 43743999830 | `v2.2.3` | 2026-11-15 | Published, unsigned; x64 SHA-256 `e05550bd6ee979b97806f68b302c5520b3d0ef043c2d9f6947db7a46ff27e32e`, ARM64 SHA-256 `7a48fa8e0d528653634f48e2d382c8c8e76e6fea6c4c0d0d14ab7e7f2ea6048b`; with `rainmeter-5.0.0.5293-source.zip` |
| 2.2.2 | GitHub (Mac) | 202611140056 | `v2.2.2` | 2026-11-14 | Published; zip SHA-256 `477299d94e19c291b9fa9b59a4b3934b7a19133605213c72ab57fa0b695f4d9d` |
| 2.2.2 | GitHub (Windows) | CI run 43530745494 | `v2.2.2` | 2026-11-14 | Published, unsigned; x64 SHA-256 `22753ca0b58174b076341770ae88031e218074380a1f46f19106f47f5cf17a00`, ARM64 SHA-256 `478ea0a6a047296ef62def502af6b6eec75fda077bd69a98188ebd054a5c0203`; with `rainmeter-5.0.0.5293-source.zip` |
| 2.2.1 | GitHub (Mac) | 202611132005 | `v2.2.1` | 2026-11-13 | Published; zip SHA-256 `6974a02624f75cf46aa4bcd78abb7768e4ea16b4c9289536b5191b9140d982e3` |
| 2.2.1 | GitHub (Windows) | CI run 43488821108 | `v2.2.1` | 2026-11-13 | Published, unsigned; x64 SHA-256 `49fdc0dd59ec67b83c2ea11f6ef1347654155bb3afb46bd32b987333fa4e03b9`, ARM64 SHA-256 `dee8df092b4ab8c33a28cb327ab0d4d47a428b5139bbd7609bfe28eca4b16634`; with `rainmeter-5.0.0.5293-source.zip` |
| 2.2.0 | GitHub (Mac) | 202611121937 | `v2.2.0` | 2026-11-12 | Published; zip SHA-256 `dcc593cf8ee012f5f605f05c0838dad53f804b5198097391daba6ec19a6c836b` |
| 2.2.0 | GitHub (Windows) | CI run 43281811571 | `v2.2.0` | 2026-11-12 | Published, first Windows release, unsigned; x64 SHA-256 `b2580093caff03694afc0322e4d93ab28c883df8e44926b8bb45cc02981cd985`, ARM64 SHA-256 `5b2fed1ffa3d9457a023b6bcfd3267189bcc4a47008c54edb479a1d807f6145a`; with `rainmeter-5.0.0.5293-source.zip` |
| 2.1.1 | GitHub | 202611101352 | `v2.1.1` | 2026-11-10 | Published; zip SHA-256 `dbce0d7e11fc7b2b84ab47757621e856a8edf54b53bcba15fafc9a851790515d` |
| 2.1.0 | GitHub | 202611101251 | `v2.1.0` | 2026-11-10 | Published; zip SHA-256 `fb32096294681d48f1196fe54298515b3616021bf7e3ec354be7250cce120f0c` |
| 2.0.2 | GitHub | 202611090033 | `v2.0.2` | 2026-11-09 | Published; zip SHA-256 `fc64b2bc7b5c11019df3f13978604ad0c1f2b004df5124c3793a8caa42eafb03` |
| 2.0.1 | GitHub | 202611082312 | `v2.0.1` | 2026-11-08 | Published; zip SHA-256 `962b9b692b13c26da016a46b42741ddd9843aa606b67e494960a948f57284e8f` |
| 2.0.0 | GitHub | 202611011630 | 3eb45bb (`v2.0.0`) | 2026-11-01 | Published; zip SHA-256 `050b40c6ca849924c67852acd7f29a6280e046dbf1082182bd1a919677b55813` |
| 2.0.0 | App Store | 20261102.0103 | 3eb45bb | 2026-11-02 | Uploaded to App Store Connect; not yet submitted for review |
| 1.5.0 | GitHub | | 0749232 (`v1.5.0`) | 2026-10-26 | Published |
| 1.4.0 | App Store | | 05cb003 | 2026-10-24 | Uploaded; review status in App Store Connect |
| 1.3.1 | GitHub | | 2868f32 (`v1.3.1`) | 2026-10-24 | Published |
