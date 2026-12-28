# Changelog

All notable changes to sshelfy are listed here. The format follows
[Keep a Changelog](https://keepachangelog.com), and versions follow [Semantic Versioning](https://semver.org).

## [Unreleased]

### Added

- sshelfy is in the [Microsoft Store](https://apps.microsoft.com/detail/9PHQBWCF7V76).

## [1.5.1] - 2026-12-28

### Changed

- The Microsoft Store version (not in the Store yet) keeps its data in `.sshelfy` in your user folder, because Windows
  deletes what a Store app creates in AppData when the app is uninstalled. When another copy of sshelfy already has data
  on the computer, the first start offers to copy its hosts, vault and settings. The other versions keep their data
  where it was.

## [1.5.0] - 2026-12-28

### Added

- Logins where the server asks: one-time codes, and servers that send a link to log in with in the browser (OIDC or SAML,
  for example through Bifröst). sshelfy shows what the server says, opens or copies the link, and waits for as long as
  the server does. A code the web page asks for is shown large, and a long one is copied when the page opens. It works
  in terminals and file tabs, through jump hosts, and after or instead of a key; the saved password still answers the
  question for the password by itself.
- "Server asks" as a host's authentication: nothing is asked for before connecting. In the password question, an empty
  password does the same for one connection.
- Short-lived SSH certificates: sshelfy remembers the file a certificate was attached from and reads it again for every
  connection, so a certificate that another tool renewed is used at once. The host editor shows the file. When it is
  missing, damaged or for another key, the last attached copy is used, and a rejected login says what is wrong with the
  certificate, also when it has expired. Certificates attached before this version are copies: remove them and attach the
  file again. The path stays on this computer; it is not part of backups or sync.

### Changed

- When a lost session comes back by itself and the server wants more than the saved login, sshelfy stops trying and says
  so, instead of opening a question nobody asked for.
- A key and its certificate in the SSH agent are one entry in the host editor. The certificate is offered to the server
  first, then the key.

### Fixed

- A one-time code asked for after the password was answered with the password, so such logins always failed.
- RSA certificates from the SSH agent were offered with SHA-1 signatures, which servers have refused for years.
- A host set to a certificate from the SSH agent could not connect any more after the certificate was renewed. Hosts saved
  that way keep working until the next renewal; choose the key once more to make it last.

## [1.4.0] - 2026-12-23

### Added

- Services and logs: a tab with the systemd services of a server (right-click a host). It opens at the service that is
  not working, shows the journal of the chosen one with a chart of errors and warnings over time, follows new entries
  live, and starts, stops and restarts services after a confirmation. When the user may not read the system journal, or
  may not control services, sshelfy asks for the sudo password; it stays in memory until the tab is closed.
  - Repeated: errors and warnings that came more than once, counted together even when a number, an address or an id in
    them differs. "Show only these" filters the journal to them; `*` in the filter stands for anything.
  - A switch tells whether a service starts with the system, and changes it.
  - Service file: read the unit file and edit it in the tab. Files that come with the system stay as they are; your own
    settings go to an override file next to them. Saving asks before it replaces a version somebody else changed, has
    systemd read the file, and shows what systemd finds wrong with it.

### Changed

- The command palette marks production hosts: the red tile known from the host list and the words "Production server" next
  to the name. Other hosts show their own color there too.

### Fixed

- In the command palette, the address and the category were hard to read on the selected row.
- Leaving the "Unknown host" or changed key question open for longer than the connect timeout ended in "Timed out
  connecting", even after the key was trusted. The time spent on the question no longer counts.

## [1.3.2] - 2026-12-23

### Fixed

- Saving in the built-in editor replaced the file even when somebody else had changed it on the server meanwhile. It now
  asks first, as edits in an external editor already did.
- Text typed in the built-in editor while a save was still uploading counted as saved.
- The menu of the local terminal button, and the Layouts menu, stayed open after a choice and covered the terminal.
- With the Polish interface, many messages were still in English: status and activity messages, confirmations, and the
  errors sshelfy itself reports. What a server, Windows or .NET reports is shown as it comes.

## [1.3.1] - 2026-12-22

### Fixed

- On a small screen (1366×768, or a laptop at 150% scaling) the window opened larger than the screen, with its title
  bar out of reach. It now fits the space there is.
- On Windows without WSL, local terminals appeared about 5 seconds after the start.
- WSL terminals did not open with WSL 3 ("There is no distribution with the supplied name").

## [1.3.0] - 2026-12-22

### Added

- Scoop: this repository is a Scoop bucket, so `scoop bucket add sshelfy https://github.com/sshelfy/sshelfy` and
  `scoop install sshelfy/sshelfy` install sshelfy on Windows.
- Package for the Microsoft Store (`tools/build-msix.ps1`); it is not in the Store yet. That version keeps its data in
  the same folder as the others, leaves updates to the Store, and is chosen for ssh:// links in the default apps of
  Windows.
- A [privacy policy](PRIVACY.md).

## [1.2.0] - 2026-12-20

### Added

- Import from Proxmox VE: choose the saved host of a node, and sshelfy reads its virtual machines and containers
  (the whole cluster) over SSH with pvesh. Addresses come from running containers, the QEMU guest agent or a
  static address in the configuration; containers log in as root, virtual machines as their cloud-init user.
  The guests can connect through the node as a jump host, which is turned on by itself when they are on another
  network than the node.
- Server panel (Ctrl+Shift+M, the pulse button above the tabs, or a click on the resources in the status bar): CPU,
  memory, disk and load gauges, CPU, memory and network over the last two minutes, usage per core, the five busiest
  processes, filesystems, network interfaces and system details of the active session's Linux server. It is read
  over a separate exec channel every two seconds only while the panel is open, and the status bar keeps its
  five-second reading otherwise.
- Windows installer (`sshelfy-<version>-win-x64-setup.exe`): installs for the current user without administrator
  rights, adds a Start menu shortcut (a desktop one on request) and an entry under Installed apps. The installed copy
  updates itself like the portable exe, and the entry shows the updated version. Uninstalling keeps hosts, keys and
  settings, and removes the ssh:// link registration only when it points at that copy.

### Changed

- A newer version opens in its own tab, like Settings, instead of a small dialog: its release notes with headings,
  lists, code and links, and Install and restart. The status bar link and Update… in About both open it (About used
  to open the release page).
- Avalonia 12.2 and SSH.NET 2026.0.1. Syntax highlighting in the editor (TextMateSharp 3) no longer needs a native
  library.

## [1.1.0] - 2026-12-15

### Hosts and connections

- Hosts can have a color, tags and a production mark (host editor, General page). The color shows in the host
  list and as a dot on the host's tabs, tags are searchable, and production hosts get a red tile, a red tab icon,
  a red bar over their terminal and a confirmation before typing is broadcast to them.
- SOCKS5, SOCKS4 and HTTP proxies per host, with an optional user and password (kept in the vault, not in
  backups). With jump hosts, the first host's proxy is used. Sessions that would run in the Windows OpenSSH client
  use the built-in client instead when a proxy is set.
- Keepalive interval (0 turns it off) and connection timeout per host; they apply to SSH, SFTP, jump hosts and
  sessions in the Windows OpenSSH client.
- Import hosts from PuTTY and WinSCP (registry or WinSCP.ini), MobaXterm (MobaXterm.ini), an Ansible inventory
  (INI or YAML, with group vars and host ranges), a Hetzner Cloud project or a DigitalOcean account, next to
  `~/.ssh/config`. Passwords are not imported; a cloud API token is used once and not saved.
- Start with a host: `sshelfy prod-db` (a saved host's name), `sshelfy deploy@web.example.com:2222` or an
  `ssh://` link. Saved hosts connect right away; others open Quick connect filled in. A second launch hands its
  host to the running sshelfy instead of opening another window. On Windows, Settings can register sshelfy for
  ssh:// links; the Linux package offers it as an ssh:// handler.
- A Keys section in the sidebar lists the keys in the vault and the server keys you trust. Keys can be exported
  (public, or private after a warning), imported, generated and deleted; a trusted server key can be forgotten so
  the next connection asks again.

### Servers

- Run a command on many hosts at once: "Run command on group…" on a group, "Run command…" on a host or
  "Run on hosts…" on a snippet opens a tab with a table of results (exit code, time and output per host), without
  opening terminals. Production hosts ask first; failed hosts can be ticked again with one click.
- Containers: "Containers" on a host opens a tab with its docker (or podman) containers. Pick one to see its logs,
  double-click for a shell inside it, and start, stop or restart it (production hosts ask first).

### Terminal

- Linux: local terminal tabs (your shell on a pseudo terminal).
- Telnet and serial consoles in terminal tabs (the local terminal menu and the command palette). Telnet is not
  encrypted; it is there for switches, routers and old systems.
- Tab groups: put any tabs in a named, colored group (tab menu → Add to new group). Click the group's label to
  collapse it, drag it to move the whole group; layouts and the last session keep the groups.
- Split tabs mark the pane that has the keyboard with a tinted header and dim the others. While typing is
  broadcast, every pane stays bright with a yellow header.

### Files

- "Connect with files" in a host's menu opens its terminal and SFTP browser side by side in one tab, asking for the
  password once.
- Files dropped on an SSH terminal are uploaded into the session's current folder, through an SFTP pane opened next
  to the terminal.
- The SFTP browser shows the current folder in its own bar, with the item count and buttons to type or copy the
  path. Settings chooses where it sits: along the bottom or under the toolbar.
- The remote file editor shows line numbers and highlights syntax by file type (shell, YAML, JSON, INI, Dockerfile,
  Python, PHP, SQL, HTML, XML and more).

### App

- Sync between devices without an account: Settings → Sync keeps hosts, groups, keys, saved passwords and snippets
  in one encrypted file in a folder you sync with OneDrive, Dropbox, Syncthing or similar. Additions, edits and
  deletions travel both ways; an item changed on two devices keeps the version of the device that syncs second.
- Polish translation of the interface (Settings → Appearance → Language; follows the system language by default).
  Error messages that come from the connection layer are still in English.
- Update from inside the app on Windows: clicking "sshelfy X is available" shows the release notes and installs the
  new version in place after checking it against the release checksums, then restarts. Builds that cannot replace
  themselves (no write access to their folder, Linux) still link to the release page.
- Linux: "Unlock vault automatically" through the desktop keyring (GNOME Keyring or KWallet, via `secret-tool`).
- Portable mode: with a `sshelfy-data` folder next to the program, all data stays there (e.g. on a USB stick). On
  another computer the vault asks for the master password.
- Settings open as a tab next to your sessions and are laid out as cards; the host editor is grouped the same way.
- Dialogs no longer frame their default button with the keyboard focus ring until you press Tab.

### Fixes

- The first output of a session (the server's greeting) could be lost when the connection was faster than the tab.
- Questions about server keys no longer replace each other when several sessions connect at once, e.g. after
  restoring tabs: the next one waits for an answer.
- Saving a password asked for while connecting no longer undoes changes made to the host since its tab was opened.

## [1.0.3] - 2026-11-20

### App

- macOS shortcuts use Cmd: ⌘W closes the tab or pane, ⌘S saves in the editor, ⌘C / ⌘V copy and paste in the
  terminal, ⌘-click opens links, and the other app shortcuts follow (see the README table).
- ⌘⌫ on macOS (Shift+Delete on Windows) deletes the selected host, snippet, history entry, recording or file.
- Enter confirms dialogs, including delete confirmations; keyboard focus moves into a dialog when it opens.

### Terminal

- An SFTP browser can sit in a split next to a terminal (Ctrl+Shift+O, ⇧⌘O on macOS), opened in the
  terminal's current folder; saved layouts keep it.

### Fixes

- Long file names in the SFTP list no longer run into the Modified column in a narrow panel; they are cut short.

## [1.0.2] - 2026-11-12

### Distribution

- Linux build (x64) in every release: a `.tar.gz` with an install script that adds sshelfy to the
  application menu.

### App

- "Support sshelfy on Ko-fi" link in About.

## [1.0.1] - 2026-11-11

First public release.

### Connections

- Hosts in nested groups with search, quick connect (`user@host:port`) and import from `~/.ssh/config` and `known_hosts`.
- Password, private-key (OpenSSH, PEM, PuTTY), SSH agent (Pageant, OpenSSH agent) and certificate authentication; FIDO2 security keys.
- Ed25519/RSA key generation and one-click install into a server's `authorized_keys`.
- Jump hosts, including chains; local, remote and SOCKS port forwarding.
- Agent and X11 forwarding (through the Windows OpenSSH client).
- Per-host startup command, environment variables, pre-connect command (e.g. VPN) and port knocking.
- Automatic reconnect after a dropped connection.

### Terminal

- xterm-256color and truecolor terminal with scrollback, search, reflow, mouse support and clickable links.
- Local terminals (PowerShell, cmd, Git Bash, WSL) through ConPTY.
- Split panes with broadcast input, saved layouts, command palette.
- Color schemes (built-in and imported from Windows Terminal, iTerm2, base16).
- Highlight rules with notifications, long-command notifications.
- Inline images (sixel, iTerm2 protocol).
- Server resource monitor in the status bar.
- Snippets with variables, per-host command history, session recording.

### Files

- SFTP browser with folder tree, two-panel mode, drag and drop, transfer queue with resume and conflict handling.
- Remote text editor, editing in an external editor with automatic upload.
- Folder compare and sync, file preview with live follow.
- Permissions and owner editing.

### Security and data

- Encrypted vault (AES-256-GCM, PBKDF2) with optional Windows Hello or automatic unlock.
- Auto-lock on idle and screen lock; encrypted command history and session recordings.
- Encrypted backup export and import.
- Activity log and diagnostic log.
- Hardening against hostile servers and files: safe local names for downloads, Mark of the Web on downloaded
  files, no option injection into the OpenSSH client, flagged risky hosts in backup imports, warnings for host
  key type changes.

### App

- About dialog, daily check for new releases on GitHub (can be turned off), "Report a problem" with the version
  filled in.

[Unreleased]: https://github.com/sshelfy/sshelfy/compare/v1.5.1...HEAD
[1.5.1]: https://github.com/sshelfy/sshelfy/compare/v1.5.0...v1.5.1
[1.5.0]: https://github.com/sshelfy/sshelfy/compare/v1.4.0...v1.5.0
[1.4.0]: https://github.com/sshelfy/sshelfy/compare/v1.3.2...v1.4.0
[1.3.2]: https://github.com/sshelfy/sshelfy/compare/v1.3.1...v1.3.2
[1.3.1]: https://github.com/sshelfy/sshelfy/compare/v1.3.0...v1.3.1
[1.3.0]: https://github.com/sshelfy/sshelfy/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/sshelfy/sshelfy/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/sshelfy/sshelfy/compare/v1.0.3...v1.1.0
[1.0.3]: https://github.com/sshelfy/sshelfy/compare/v1.0.2...v1.0.3
[1.0.2]: https://github.com/sshelfy/sshelfy/compare/v1.0.1...v1.0.2
[1.0.1]: https://github.com/sshelfy/sshelfy/releases/tag/v1.0.1
