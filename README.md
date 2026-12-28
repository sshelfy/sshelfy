# sshelfy

[![CI](https://github.com/sshelfy/sshelfy/actions/workflows/ci.yml/badge.svg)](https://github.com/sshelfy/sshelfy/actions/workflows/ci.yml)

A free, open-source SSH and SFTP client for Windows, Linux and macOS: terminal, file transfers and an
encrypted vault in one app.

**Download:** get it from the [Microsoft Store](https://apps.microsoft.com/detail/9PHQBWCF7V76) on Windows, or take the
latest version from the [Releases](https://github.com/sshelfy/sshelfy/releases/latest) page.

- **Windows, Microsoft Store:** signed by Microsoft, so there is no SmartScreen warning, and the Store keeps it up to
  date. A new version can take a few days longer to get there.
- **Windows, from Releases:** run `sshelfy-<version>-win-x64-setup.exe`, which installs sshelfy for your user (no
  administrator rights, Start menu shortcut, uninstall from Installed apps), or download the portable
  `sshelfy-<version>-win-x64.exe` (a single file, no .NET needed) or the `.zip`. Both update themselves from inside
  the app. The files are not code-signed yet, so Windows SmartScreen may say it "protected your PC": choose
  **More info → Run anyway**. You can compare the files with `SHA256SUMS.txt` from the same release.
  With [Scoop](https://scoop.sh): `scoop bucket add sshelfy https://github.com/sshelfy/sshelfy`, then
  `scoop install sshelfy/sshelfy`; update that copy with `scoop update sshelfy`.
- **Linux (x64):** download `sshelfy-<version>-linux-x64.tar.gz`, extract it and run `./sshelfy`, or run
  `./install.sh` to install it for your user with an application menu entry (`./install.sh --uninstall`
  removes it). It needs X11 or XWayland, fontconfig and ICU, which desktop distributions normally have
  (on Debian and Ubuntu: `libfontconfig1` and `libicu`).
- **macOS:** a packaged build is coming. Until then, run it from source (see [Building from source](#building-from-source)).

sshelfy collects no telemetry ([privacy policy](PRIVACY.md)) and talks to nothing but your servers, plus GitHub for
new releases (the check can be turned off in Settings) and the Hetzner Cloud or DigitalOcean API if you import hosts
from there.

![sshelfy: SSH terminal with the host list](docs/screenshots/terminal-dark.png)

| Host list | SFTP browser | Light theme |
|---|---|---|
| [![Host list with groups](docs/screenshots/hosts.png)](docs/screenshots/hosts.png) | [![SFTP browser with folder tree and file list](docs/screenshots/sftp.png)](docs/screenshots/sftp.png) | [![Terminal in the light theme](docs/screenshots/terminal-light.png)](docs/screenshots/terminal-light.png) |

## Features

- Host list with nested groups, colors, tags, search and quick connect (`user@host:port`); production hosts are marked in red and ask before broadcast typing reaches them
- SSH terminal in tabs: xterm-256color, truecolor, alternate screen (vim, htop, less), mouse reporting, scrollback, selection, copy/paste, find (with regex), reflow on resize
- Server resources of the active session (CPU, memory, disk, uptime) in the status bar, read from /proc over a separate exec channel (Linux servers; can be turned off in Settings), and a server panel with gauges, two minutes of history, cores, top processes, filesystems and network interfaces
- Terminal color schemes: built-in (Dracula, Nord, One Dark, Tokyo Night, Catppuccin, Gruvbox, Monokai, Solarized, GitHub Light) or imported from Windows Terminal, iTerm2 (.itermcolors) and base16 files, with a live preview in Settings
- Highlight rules: regular expressions color matching terminal text (ERROR and WARN out of the box); a rule can notify when it matches in a background tab, and a long command finishing in the background is reported too (tab dot, status bar, taskbar flash)
- Images in the terminal: DEC sixel (img2sixel, chafa, lsix) and the iTerm2 inline image protocol (imgcat), scrolling with the text
- Saved layouts: the open tabs with their split panes saved under a name and reopened in one click (toolbar or command palette); reopening the last session keeps splits too
- SSH certificates: attach the "-cert.pub" signed by your CA to a key and it is presented at login. The file is read again for every connection, so short-lived certificates that another tool renews keep working; certificates in the SSH agent work too. FIDO2 security keys (ed25519-sk, ecdsa-sk) can be imported and their sessions run in the Windows OpenSSH client, which asks you to touch the key
- Host session options (Session page of the host editor): a startup command run after login, environment variables exported before it, and the folder the file browser opens first
- Before connecting: a local command (e.g. bring up a VPN; a failure stops the connection) and a port knocking sequence (TCP and UDP) per host. Commands that were not typed in this app, such as ones from an imported backup, ask once before they run
- Edit server files in your own editor (VS Code, Notepad++… set in Settings, or the default app): every save is uploaded back while the SFTP tab is open, with a warning if the file changed on the server meanwhile
- Folder compare in two-panel SFTP mode: both folders are compared through all subfolders (size and time), newer or missing files are preselected and copied through the transfer queue; nothing is deleted
- File preview pane in the SFTP browser: text (the end of large files) and pictures of the selected file, with a live follow mode for growing logs (like tail -f)
- Clickable links in the terminal: URLs and OSC 8 hyperlinks are underlined on hover and open with Ctrl+click (or from the context menu)
- Local terminals in tabs, with the same features as SSH sessions: PowerShell, cmd, Git Bash and WSL distributions on Windows, your shells on Linux (macOS: not tested yet)
- Telnet and serial consoles for switches, routers and embedded boards (telnet is not encrypted)
- Tab groups: named, colored groups of tabs that collapse to their label, move together and are kept in layouts
- Split panes with broadcast input (type into several sessions at once), automatic reconnect after a dropped connection
- Command palette (Ctrl+Shift+P) for hosts, snippets, recent commands and actions
- Start from the command line or a link: `sshelfy prod-db`, `sshelfy user@host:port`, `ssh://user@host` (one window: later launches hand over to it)
- SFTP browser: folder tree + file list, two-panel mode (this computer next to the server, F5 / drag to copy), upload/download with progress, drag and drop from the OS, move by dragging onto folders, remote text editor with line numbers and syntax highlighting, follows the terminal's current folder
- Import from `~/.ssh/config` (with Include, wildcards, IdentityFile, ProxyJump) and `known_hosts`; hosts from PuTTY, WinSCP, MobaXterm, Ansible inventories, Hetzner Cloud, DigitalOcean and Proxmox VE (read over SSH)
- Run a command on many hosts at once, with a table of exit codes and output
- Containers tab (docker or podman): list, logs, a shell inside, start, stop and restart
- Services and logs tab (systemd): which services work, the live journal of the chosen one with filters, a chart of errors over time and repeated errors counted together, start, stop and restart, starting with the system, and an editor for unit files that has systemd check them, with sudo where the server asks for it
- Sync of hosts, keys, passwords and snippets between devices through one encrypted file in a folder you already sync (OneDrive, Dropbox, Syncthing…)
- Jump hosts (ProxyJump), including chains of several hops; SOCKS5, SOCKS4 and HTTP proxies per host
- Port forwarding (local, remote, SOCKS) saved per host or added to a running session
- Password and private-key authentication (OpenSSH, PEM, PuTTY keys), keys shared between hosts; Ed25519/RSA key generation and one-click install into a server's authorized_keys
- Two-factor and browser logins: whatever the server asks at login (one-time codes, a link to log in with through OIDC or SAML, e.g. [Bifröst](https://github.com/engity-com/bifroest)) appears in a dialog
- SSH agent authentication: Pageant, the OpenSSH agent for Windows, or `SSH_AUTH_SOCK`; agent forwarding and X11 forwarding per host (the session then runs in the Windows OpenSSH client, since SSH.NET cannot open these channels; X11 needs a local X server such as VcXsrv or X410, display set in Settings)
- Encrypted vault for passwords and keys behind a master password; a Keys section to export, import and delete keys and forget trusted server keys
- Session recording: readable text or replayable asciicast, optional encryption with a vault key, size limit and retention
- Snippets with `{{variables}}` and per-host command history
- Activity log (connections, host keys, transfers, tunnels) and a diagnostic log
- Encrypted export / import of hosts, groups, keys, snippets and settings, with a preview and conflict choices
- Interface in English and Polish
- In-app update on Windows, checked against the release checksums
- Light and dark theme, IDE-style layout: activity rail, sidebar, tabs, bottom transfer panel, status bar

Automatic vault unlock works on Windows (DPAPI) and Linux (the desktop keyring through `secret-tool`, package
`libsecret-tools` on Debian and Ubuntu). Windows only for now: Windows Hello and the features that run through the
Windows OpenSSH client (agent and X11 forwarding, FIDO2 security keys).

## Roadmap and changes

What is planned next: [docs/ROADMAP.md](docs/ROADMAP.md). What changed in each release: [CHANGELOG.md](CHANGELOG.md).

## Building from source

sshelfy is built with C#, .NET 10 and Avalonia UI. Building requires the .NET 10 SDK (10.0.102 or newer)
on Windows, Linux or macOS:

```
dotnet run --project src/Sshelfy.App
```

On Windows, to build an executable for everyday use and install it for your user (Start menu shortcut included):

```
powershell -ExecutionPolicy Bypass -File tools\publish.ps1
```

This produces a single self-contained `sshelfy.exe` (no .NET install needed) in `artifacts\sshelfy` and copies it to `%LocalAppData%\Programs\sshelfy`. Run the script again after changing the code to update; close sshelfy first. `-NoInstall` only builds, `-NoShortcut` skips the shortcut.

Data lives in `%AppData%\sshelfy` (macOS/Linux: the user config directory; Microsoft Store version: `%UserProfile%\.sshelfy`). To run portable (e.g. from a USB stick), create a `sshelfy-data` folder next to the program: everything is kept there instead. Set `SSHELFY_DATA_DIR` to use a different folder, e.g. for testing, and `SSHELFY_SSH_DIR` to import from another folder than `~/.ssh`.

## Solution layout

| Project | Responsibility |
|---|---|
| `Sshelfy.Core` | Domain models and services with no UI or SSH library dependency: host catalog, vault and repository abstractions, terminal emulator (VT parser, screen buffer, input encoding), SFTP abstractions and transfer queue, snippets, command history. |
| `Sshelfy.Infrastructure` | Implementations of Core abstractions: SSH.NET connections, shells and SFTP sessions, the encrypted vault, JSON storage. |
| `Sshelfy.Infrastructure.Windows` | Windows-only services that need WinRT (Windows Hello). The app references it, and targets `net10.0-windows10.0.19041.0`, only when built on Windows. |
| `Sshelfy.App` | Avalonia UI: views, view models (CommunityToolkit.Mvvm), controls (`TerminalView`, `Icon`, `ResizeHandle`), attached behaviors, theme resources. Composition root in `Bootstrapper.cs`. |
| `tests/Sshelfy.Core.Tests` | Unit tests plus opt-in SSH/SFTP integration tests. |
| `tests/Sshelfy.App.Tests` | UI tests on Avalonia's headless platform (Avalonia.Headless.XUnit, xUnit v3). |

Views have no logic in code-behind; view-only input (double tap, drag and drop, initial focus) goes through attached behaviors in `App/Behaviors`. Views are mapped to view models explicitly in `App.axaml`.

### Theme

Design tokens are in `src/Sshelfy.App/Themes`:

- `Tokens.axaml`: spacing (4px grid), radii, sizes, typography
- `Colors.axaml`: semantic colors per theme variant, plus the terminal palettes
- `Icons.axaml`: Lucide icons as geometry, generated by `tools/gen_icons.py`
- `ControlThemes/*.axaml`, `Styles.axaml`: control looks built on the tokens

To change the accent color or the whole palette, edit `Colors.axaml`; nothing else hard-codes colors.

The app icon (`Assets/sshelfy.ico` and `.png`) is generated from the logo in `tools/sshelfy-logo.webp` by `tools/gen_app_icon.ps1`.

## Security

- Passwords and private keys are stored in `vault.json`, encrypted with AES-256-GCM, and nowhere else unless you turn on sync or export them. The key is derived from the master password with PBKDF2-HMAC-SHA256 (600,000 iterations, random salt). Each entry is bound to its name as associated data.
- `hosts.json` holds connection metadata only (address, user, port, group), never secrets.
- On Windows the vault key can optionally be kept protected by DPAPI (current user), so the vault unlocks automatically.
- On Linux the same option seals the vault key with a random key kept in the desktop keyring, which programs running as you can read while the keyring is unlocked.
- Windows Hello can unlock the vault instead of the master password: a TPM-bound Hello key signs a fixed random challenge, and the signature (via HKDF) unwraps the vault key stored in `vault.hello`. Without the fingerprint/face/PIN gesture the key cannot be rebuilt. Hello and automatic DPAPI unlock exclude each other; if Hello changes (PIN reset, new device) the app falls back to the master password.
- The vault can lock itself after a chosen time without input in the app, and when the computer's screen is locked (on by default). Open sessions keep running.
- Host keys are verified trust-on-first-use; a changed key triggers a warning before connecting.
- The sudo password asked for in the Services and logs tab is kept in memory until the tab is closed and never saved; it reaches sudo through its standard input, so it is not visible in the process list of the server.
- The diagnostic log (`logs/app-*.log`, kept 14 days) records connection events and errors, never passwords, keys or terminal output.
- Backups (Settings → Backup) are encrypted with AES-256-GCM under a key derived from their own password (PBKDF2-HMAC-SHA256, 600,000 iterations), separate from the master password; passwords and keys are included only if you choose so.
- Sync is off by default. The sync file includes passwords and private keys and is encrypted like a backup, under its own sync password (kept in the vault), so its protection against whoever can read the folder is as strong as that password.
- In-app updates are downloaded from the project's GitHub releases over HTTPS and installed only if they match `SHA256SUMS.txt` of the same release. The files are not code-signed yet.
- A private key you export is readable only by your user account.
- Session recordings are off by default; when encryption is on they are sealed with AES-256-GCM using a key derived from the vault.
- Names coming from a server are made safe before they touch the local disk (no `..\`, drive letters, `:` streams or device names), and downloaded files get Windows' "Mark of the Web", so running one shows the same warning as a browser download. On Windows, files with executable types open in Notepad when no external editor is set.
- Restoring settings from a backup never brings along approved pre-connect commands, the external editor or the X11 display; the import preview flags hosts that run local commands, forward the agent or X11, or open tunnels reachable from the network.
- Host addresses and user names that could be read as options by the OpenSSH client are rejected, and `ssh.exe` gets the destination after `--`.
- A server that offers a host key of a different type than the one saved is flagged, not treated as a first connection.
- Command history is encrypted (AES-256-GCM, key derived from the vault) once a master password is set; until then it is plain JSON, which is moved into the encrypted file on the first save with the vault unlocked. Commands starting with a space are never saved, and history can be turned off in Settings.

## Tests

```
dotnet test
```

The SSH/SFTP integration tests run only when `SSHELFY_TEST_SSH` is set, for example against a local OpenSSH container.
The commands below are for bash (Linux, macOS, or Git Bash and WSL on Windows):

```
docker run -d --name sshelfy-sshd -p 127.0.0.1:2222:2222 \
  -e USER_NAME=tester -e USER_PASSWORD=sshelfy-test -e PASSWORD_ACCESS=true \
  -e "PUBLIC_KEY=$(cat tests/Sshelfy.Core.Tests/Fixtures/test_ed25519.pub)" \
  lscr.io/linuxserver/openssh-server:latest

# enable TCP forwarding (port forwarding and jump host tests) and turn off sshd's
# per-source penalties, which otherwise block the tests after the deliberate login failures:
docker exec sshelfy-sshd sh -c "sed -i 's/^AllowTcpForwarding no/AllowTcpForwarding yes/' /config/sshd/sshd_config && echo 'PerSourcePenalties no' >> /config/sshd/sshd_config"
docker restart sshelfy-sshd

SSHELFY_TEST_SSH="tester:sshelfy-test@127.0.0.1:2222" dotnet test
```

Jump host tests also need a server reachable only through the first one:

```
docker network create sshelfy-net
docker network connect sshelfy-net sshelfy-sshd
docker run -d --name sshelfy-inner --network sshelfy-net --network-alias inner \
  -e USER_NAME=inner -e USER_PASSWORD=inner-test -e PASSWORD_ACCESS=true \
  lscr.io/linuxserver/openssh-server:latest

SSHELFY_TEST_SSH="tester:sshelfy-test@127.0.0.1:2222" SSHELFY_TEST_JUMP="inner:inner-test@inner:2222" dotnet test
```

Certificate login is tested when `SSHELFY_TEST_CA` points to the private key of a CA the server trusts:

```
ssh-keygen -t ed25519 -N "" -f /tmp/test-ca
docker cp /tmp/test-ca.pub sshelfy-sshd:/config/sshd/test_ca.pub
docker exec sshelfy-sshd sh -c "echo TrustedUserCAKeys /config/sshd/test_ca.pub >> /config/sshd/sshd_config && pkill -HUP -x sshd.pam"
SSHELFY_TEST_SSH="tester:sshelfy-test@127.0.0.1:2222" SSHELFY_TEST_CA=/tmp/test-ca dotnet test
```

The keys in `tests/Sshelfy.Core.Tests/Fixtures` are throwaway keys generated for these tests only.

`tests/Sshelfy.App.Tests` runs the real views and controls on Avalonia's headless platform (no window
on screen): typing, control keys and clipboard in the terminal, the vault and host editor dialogs, and
SFTP navigation against an in-memory server. It needs no setup and runs with `dotnet test`.

## Shell integration (current folder)

The SFTP browser can open in, and follow, the folder your shell is in. The shell has to report it with
the OSC 7 escape sequence, which many distributions already do (e.g. with VTE). Otherwise add this to
`~/.bashrc` on the server:

```bash
PROMPT_COMMAND='printf "\033]7;file://%s%s\007" "$HOSTNAME" "$PWD"'
```

or for zsh, to `~/.zshrc`:

```zsh
chpwd() { printf '\e]7;file://%s%s\a' "$HOST" "$PWD" }; chpwd
```

Then "Browse files" in a terminal opens SFTP in the same folder, and the folder icon with arrows in the
SFTP toolbar keeps it in sync while you `cd` around.

## Keyboard shortcuts

| Windows | macOS | Action |
|---|---|---|
| Ctrl+Shift+N | ⌘N | New host |
| Ctrl+Shift+K | ⇧⌘K | Quick connect |
| Ctrl+Shift+B / Ctrl+Shift+J | ⌘B / ⌘J | Toggle sidebar / bottom panel |
| Ctrl+Tab, Ctrl+Shift+Tab | ⌃Tab, ⌃⇧Tab | Next / previous tab |
| Ctrl+Shift+P | ⇧⌘P | Command palette |
| Ctrl+Shift+T | ⌘T | New local terminal (default shell) |
| Ctrl+Shift+W | ⌘W | Close tab (or the focused pane of a split tab) |
| Ctrl+Shift+D / Ctrl+Shift+E | ⌘D / ⇧⌘D | Split the terminal right / down |
| Ctrl+Shift+O | ⇧⌘O | Open SFTP to the right of the terminal, in its current folder |
| Ctrl+Shift+F | ⌘F | Find in the terminal |
| Ctrl+S | ⌘S | Save the file open in the editor |
| Delete, Shift+Delete | ⌘⌫ | Delete the selected host, snippet, recording or file |
| Enter | Enter | Confirm the open dialog |
| F5 (SFTP, two panels) | F5 | Copy the selection to the other panel |
| Ctrl+, | ⌘, | Settings |
| Ctrl+Shift+C / Ctrl+Shift+V | ⌘C / ⌘V | Copy / paste in the terminal |
| Shift+PageUp / PageDown | Shift+PageUp / PageDown | Scroll the terminal |

## Contributing

Issues and pull requests are welcome; see [CONTRIBUTING.md](CONTRIBUTING.md). Please report security
problems privately as described in [SECURITY.md](SECURITY.md).

## Support the project

sshelfy is free and stays free. If it saves you time, you can buy the project a coffee on
[Ko-fi](https://ko-fi.com/szymczakovv). Donations go toward what a free app still costs to ship, first of all
the Apple Developer Program needed for a signed macOS build.

## License

sshelfy is released under the [MIT License](LICENSE). It builds on open-source components listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
