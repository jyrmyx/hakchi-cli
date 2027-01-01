# hakchi-cli

Headless **macOS / Linux** CLI for Nintendo Classic Mini consoles running **hakchi**.

- List games over USB RNDIS + SSH  
- **Add games** (one file, many files, or globs) for **NES, SNES, Mega Drive, and PlayStation discs** — no Windows full-library sync  
- **Install and remove hmods** on a Mini that already runs hakchi  
- **Install the custom kernel** by membooting the official recovery image (the image's own script writes NAND)  
- FEL / clovershell helpers for low-level work  

This is **not** the Hakchi2-CE Windows GUI. It is a small GPL-3 project inspired by and partly ported from [Hakchi2-CE](https://github.com/TeamShinkansen/Hakchi2-CE). See [NOTICE](NOTICE) for credits.

## Important: game commands need hakchi already running

`games`, `add-game`, `hmods`, and `install-hmod` talk to a Mini that is **already running hakchi**. On the game menu, USB enumerates as **RNDIS `04E8:6863`**. Stock firmware does not show that device.

`install-kernel` is the separate command that installs hakchi onto a stock Mini. It does not partition NAND from the Mac. It memboots a recovery `boot.img` you supply and runs that image's `boot` script, which is the same script Hakchi2-CE runs. See [Kernel install](#kernel-install) below. The kernel, u-boot, and `fes1.bin` are not shipped here.

## Download (no build)

Releases: [github.com/jyrmyx/hakchi-cli/releases](https://github.com/jyrmyx/hakchi-cli/releases)

After the **Release** workflow finishes for a tag, you should see **platform binaries** (not just source):

| Asset | Machine |
|-------|---------|
| `hakchi-cli-<ver>-osx-arm64.zip` | Apple Silicon Mac (M1/M2/M3/…) |
| `hakchi-cli-<ver>-osx-x64.zip` | Intel Mac |
| `hakchi-cli-<ver>-linux-x64.zip` | Linux x86_64 |
| `hakchi-cli-<ver>-linux-arm64.zip` | Linux ARM64 |

GitHub also always offers **Source code (zip)** / **Source code (tar.gz)** — those are the repo snapshot only (you must build). Prefer the platform zips above when present.

```bash
unzip hakchi-cli-*-osx-arm64.zip
cd hakchi-cli-*-osx-arm64

# macOS only — clear Gatekeeper quarantine (usually needs sudo; see below)
sudo xattr -dr com.apple.quarantine .

./hakchi status
./hakchi games
./hakchi add-game ~/Downloads/DuckTales.zip
```

These platform builds are **self-contained** (no .NET SDK). On macOS, `libusb` is bundled in the zip when the release was built with Homebrew libusb available. If `./hakchi status` still says libusb is missing: `brew install libusb`.

First USB access may show a macOS permission prompt.

### macOS: “Apple could not verify hakchi-cli…”

That is **Gatekeeper**, not a broken build. Release binaries are only **ad-hoc signed** (free). macOS marks browser/GitHub downloads with a quarantine flag and then blocks apps that are not **Developer ID–signed and notarized**.

On recent macOS, **right‑click → Open often does not offer an “Open” override** for this dialog — clear quarantine from Terminal instead:

```bash
cd /path/to/hakchi-cli-*-osx-arm64   # folder you unzipped
sudo xattr -dr com.apple.quarantine .
./hakchi status
```

`sudo` is typically required so macOS will actually remove the quarantine attribute on the binary and dylibs. Run it on the **extracted folder** (not only the zip).

**True “no warning for every user”** needs a paid [Apple Developer](https://developer.apple.com) program membership, codesigning with a **Developer ID Application** certificate, and **notarization** in the release pipeline (~$99/year). Building from source locally usually does not hit this dialog.

If a release only has source archives, either build from source (below) or re-run the **Release** workflow for that tag (Actions → Release → Re-run jobs).

## Build from source

```bash
brew install dotnet libusb   # Apple Silicon / Homebrew

export PATH="/opt/homebrew/bin:$PATH"
export DOTNET_ROOT="$(brew --prefix dotnet)/libexec"

dotnet build Hakchi.Port.slnx
./run status
./run games
./run add-game ~/Downloads/DuckTales.zip
./run add-game ~/Downloads/Mortal\ Kombat\ II.zip
```

### Make a local release zip

```bash
./scripts/publish-release.sh                 # current OS default RIDs
RIDS=osx-arm64 ./scripts/publish-release.sh  # one platform only
# → artifacts/release/hakchi-cli-<version>-<rid>.zip
```

Tagging `v0.1.0` (or any `v*`) on GitHub runs the release workflow and attaches zips automatically.

### Continuous integration

**CI** (`.github/workflows/ci.yml`) runs on:

- every **pull request**
- every **push to `main`**
- manual **workflow_dispatch**

(Not on every feature-branch push alone — that would double-run with the PR event.)

It restores, builds Release, runs unit tests, and smoke-checks CLI `--help` on Ubuntu and macOS. Hardware/USB tests are not run in CI (no Classic attached).

```bash
dotnet test Hakchi.Port.slnx -c Release   # same tests locally
```

**Dependabot** (`.github/dependabot.yml`) opens monthly PRs for NuGet and GitHub Actions updates (grouped minors/patches).

No arguments to `./run` / `./hakchi` prints the command list (`--help`). Optional menu: `./hakchi repl`.

## Adding games (add-only)

`add-game` packages one or more ROMs (or zips each containing one ROM) and uploads **only those games**. It does **not** mass-delete titles the way Windows “sync” can.

```bash
./run add-game game.zip                           # one file
./run add-game a.zip b.nes c.sfc                  # multiple files
./run add-game ~/Downloads/*.zip                  # shell expands the glob
./run add-game '~/Downloads/*.sfc'                # CLI expands the glob
./run add-game a.zip b.zip --force                # replace same CLV codes only
./run add-game *.zip --dry-run                    # package only, no USB
./run add-game *.zip --stop-on-error              # abort batch on first failure
```

Batch mode packages everything first, uses **one** SSH session, uploads in order, and refreshes the menu once at the end.

| Input | System | Notes |
|-------|--------|--------|
| `.nes` / zip with one `.nes` | NES | Stock kachikachi |
| `.sfc` / `.smc` / `.sfrom` / zip | SNES | Converted to canoe `.sfrom` |
| `.md`, `.gen`, `.smd`, `.bin`, or a `.md.7z` | Mega Drive | Runs `/bin/m2engage`. A cartridge needs no BIOS. The ROM is copied as-is |
| `.pbp`, `.chd`, or one `.cue` plus the `.bin` files it names | PlayStation | Needs RetroArch, a PCSX-ReARMed hmod, and a BIOS already on the Mini |

Mega Drive games use prefix `CLV-G`. `add-game` looks for `/bin/m2engage`, then `/bin/genesis-plus-gx` or `/bin/km_genesis_plus_gx`, then a Genesis core under `/etc/libretro/core/`. The desktop command is the one it finds. `/bin/m2engage` extracts a `.7z` and otherwise hands the ROM to Genesis Plus GX, which is how the Mega Drive games already on a hakchi Mini are launched. A lone `.bin` is treated as a Mega Drive cartridge. Sega CD and 32X are not packaged.

PlayStation games use prefix `CLV-Z`. `D`, `E`, `G`, `H`, `P`, `S`, and `U` are already used on a hakchi Mini (disk system, PC Engine, Genesis, NES, the built-in games, menu folders, and SNES). `add-game` looks for `/bin/retroarch` or `/bin/retroarch-clover`, a `/bin/km_pcsx*` wrapper or a core under `/etc/libretro/core/`, and `scph5500.bin`, `scph5501.bin`, or `scph5502.bin` in `/etc/libretro/system`. If any of those is missing it stops and prints the paths it checked. The BIOS is yours to supply. A `.chd` is copied as-is. Multi-disc `.m3u` is rejected. The disc is streamed to a temp tar, and the upload is refused when `df` reports less free space than the package.

On the console, custom games live under letter folders (e.g. **AKU – NIN**, **POC – TOE**). The CLI places titles by sort name; `./run games` lists everything on disk.

Safety: by default the CLI refuses destructive shell ops and will not replace an existing CLV folder unless you pass `--force`.

## Modules (hmods)

An `.hmod` is a tar.gz (or an unpacked directory named `name.hmod`). On a Mini that already runs hakchi, `install-hmod` uploads it and runs `hakchi packs_install`. That copies the module into the overlay. It does not flash the kernel. Reboot the Mini yourself if the module does not show up.

```bash
./run hmods
./run install-hmod ~/mods/retroarch.hmod --dry-run
./run install-hmod ~/mods/retroarch.hmod ~/mods/pcsx_rearmed.hmod
./run uninstall-hmod retroarch
```

`install-hmod` refuses `hakchi.hmod` and any archive that contains `kernel.img`. Those go through `install-kernel`, which memboots first so the stock kernel can be backed up.

A PlayStation game still needs the RetroArch and PCSX-ReARMed modules on the console, plus a BIOS file you supply. This CLI does not ship a BIOS. Once those are installed, `add-game` packages the disc.

## Kernel install

Put the Mini in FEL first: power it off, hold **RESET**, and plug in USB until `./run usb` shows **1F3A:EFE8**. A Mini sitting on the game menu is not flashed from here.

```bash
./run install-kernel \
  --hmod ~/hakchi2/mods/hmods/hakchi.hmod \
  --fes1 ~/hakchi2/data/fes1.bin \
  --dry-run

./run install-kernel \
  --hmod ~/hakchi2/mods/hmods/hakchi.hmod \
  --fes1 ~/hakchi2/data/fes1.bin \
  --base-hmods ~/hakchi2/basehmods.tar \
  --backup-out ~/hakchi-backups/stock-kernel.img \
  --confirm INSTALL-KERNEL
```

`--uboot` and `--boot` are optional when `boot/uboot.bin` and `boot/boot.img` are inside the hmod. The boot image cmdline must contain `hakchi-shell` (the RNDIS recovery image). The clovershell build is rejected. `--base-hmods` is the `basehmods.tar` Hakchi2-CE normally sends alongside the kernel; omit it only if you know you do not want those modules.

Before `boot` runs, the command checks that the shell is still a RAM disk and that its cmdline is the image just membooted. Up to that point a power-cycle leaves NAND as it was. After `boot` starts, the script on the console is in charge of the write.

`dump-kernel --output stock.img` copies the backup the install script stored on the console. It does not read raw NAND.

## Other systems

**Mega Drive** cartridges and **PlayStation** discs are packaged by `add-game` when the Mini already has the emulator those games use. Other systems (Sega CD, 32X, GB/GBC, N64, arcade cores) are not wired up. Adding one is usually a small change once the console already has that core.

## Layout

| Path | Role |
|------|------|
| `hakchi-cli/` | Spectre.Console CLI entrypoint |
| `Hakchi.Usb` | libusb bootstrap + enumeration |
| `Hakchi.Fel` | Allwinner FEL (port of FelLib) |
| `Hakchi.Clovershell` | Clovershell USB shell (port) |
| `Hakchi.Rndis` | Userspace RNDIS + TCP for SSH |
| `Hakchi.Core` | Shared shell abstractions |
| `assets/` | Blank cart art, optional memboot images |
| `run` | Launch helper for Homebrew .NET |

## Hardware notes

| USB ID | Mode |
|--------|------|
| `04E8:6863` | hakchi RNDIS (list/add games over SSH) |
| `1F3A:EFE8` | FEL / clovershell bulk |

- macOS does **not** need Zadig; libusb talks to the device directly  
- Use a **data** USB cable; power-on to the **game menu** for RNDIS  
- Prefer a direct Mac port when possible  

## Status

Working: device detect, FEL, RNDIS SSH, game list, **add-only multi-upload** (NES, SNES, Mega Drive, and PlayStation discs), letter-folder placement, **hmod install/uninstall**, **kernel install via the official recovery script**, self-contained release zips.

Kernel install has not been run against a console in CI. There is no Classic attached there. Try `--dry-run` first, and keep the stock backup.

Intentionally not included: Windows full-library sync, scrapers, a module browser, uninstall-to-stock, factory reset, WinForms. More **systems** (beyond NES, SNES, Mega Drive, and PlayStation) on request.

## License

[GNU GPL v3](LICENSE) — same family as Hakchi2-CE. See [NOTICE](NOTICE) for attribution.
