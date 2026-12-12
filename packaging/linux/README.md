# Linux packaging for the disc-image-studio CLI

Upstream ships the Linux CLI as a bare `.tar.gz` with a single binary and no
help text per command, no man page, no completions, no installer. This folder
wraps it into conventional Linux artifacts.

## What you get

| Artifact | Contents |
| --- | --- |
| `disc-image-studio-linux-<ver>-<rid>.tar.gz` | FHS tree (`usr/bin/disc-image-studio`, `usr/bin/disc-image-studio-web`, `usr/bin/disc-burn`, gzipped man page, bash/zsh completions, docs) + `install.sh` |
| `disc-image-studio_<ver>-1_<arch>.deb` | same payload as a Debian package (`Recommends: wodim, cdrdao, growisofs`) |
| `DiscImageStudio-CLI-<ver>-<rid>.tar.gz` | upstream-parity flat tarball, for drop-in replacement |
| `rpm/disc-image-studio.spec` | RPM spec (built by CI in a Fedora container) |

## Build

```bash
packaging/linux/build-linux-packages.sh                 # host arch only
packaging/linux/build-linux-packages.sh --arch linux-x64 --arch linux-arm64
```

Requires .NET SDK 10 and python3. The man page and completions are generated
from the CLI's own `describe` command (`ConsoleModuleRunner.Meta.cs`), so they
never drift from the actual option tables.

## Install

```bash
tar -xzf disc-image-studio-linux-1.8.0-linux-x64.tar.gz
sudo ./install.sh                      # -> /usr/local
./install.sh --prefix ~/.local         # per-user, no root
sudo dpkg -i disc-image-studio_1.8.0-1_amd64.deb    # or the .deb
./install.sh --uninstall               # removes exactly what it installed
```

## Web UI

```bash
disc-image-studio-web serve            # opens http://127.0.0.1:5178/
disc-image-studio-web serve --port 8080 --work ~/scratch --no-browser
```

A localhost-only browser console over the same engine: upload a PNG, tune the
CD/DVD/Blu-ray geometry options in catalog-driven forms, watch the warp
preview, queue jobs with live logs (cancel any time), browse the workspace,
and burn through `disc-burn` (simulate is ON by default; real writes need an
extra confirmation). The server never binds beyond 127.0.0.1; all generated
files stay inside `--work`.

## Burning

The CLI itself is an **offline image generator** — it never touches the drive
(upstream's burning code is Windows/IMAPI2). Use the packaged `disc-burn`
helper, which wraps the standard Linux tools:

```bash
disc-image-studio cd-preview-warp --input art.png --output warp.png
disc-image-studio cd-generate --input warp.png --output track.wav
disc-burn audio track.cue --simulate     # dry run first!
disc-burn audio track.cue                # then burn for real
disc-burn dvd  dvd.iso --speed 8
disc-burn bd   ./bd-contents --label ENGRAVING
```

Needs `wodim` (or `cdrecord`), `cdrdao`, `growisofs`, `mkisofs` as applicable
(`dnf install wodim cdrdao dvd+rw-tools genisoimage`). Media is write-once —
`disc-burn` confirms before writing unless `--yes`.

## CLI improvements bundled in this fork

- `disc-image-studio help` / `help <command>` / `-h` after any command — real
  option tables (required, defaults, units, choices)
- `disc-image-studio describe [--minify]` — machine-readable command catalog
- `disc-image-studio version`
- Fixed the upstream trap where `cd-generate --help` failed with
  `error: Missing value for --help.`
