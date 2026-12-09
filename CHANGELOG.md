# Changelog

All notable changes to sshelfy are listed here. The format follows
[Keep a Changelog](https://keepachangelog.com), and versions follow [Semantic Versioning](https://semver.org).

## [Unreleased]

### App

- Settings open as a tab next to your sessions instead of a dialog.
- The host editor is grouped into cards (server, authentication, labels; session, on connect, network) with
  fields of one height and switches instead of checkboxes.
- Polish translation of the interface (Settings → Appearance → Language; follows the system language by default).
  Error messages that come from the connection layer are still in English.
- Telnet and serial consoles in terminal tabs (the local terminal menu and the command palette): telnet negotiates
  the window size and terminal type; serial ports take speed, data bits, parity, stop bits and flow control.
- Linux: local terminal tabs (your shell on a pseudo terminal), and "Unlock vault automatically" through the
  desktop keyring (GNOME Keyring or KWallet via secret-tool).
- Update from inside the app on Windows: clicking "sshelfy X is available" shows the release notes and installs
  the new version in place after checking it against the release checksums, then restarts. Builds that cannot
  replace themselves (no write access to their folder) still link to the release page.
- Sync between devices without an account: Settings → Sync keeps hosts, groups, keys, saved passwords and
  snippets in one encrypted file in a folder you sync with OneDrive, Dropbox, Syncthing or similar. Additions,
  edits and deletions travel both ways; an item changed on two devices keeps the version of the device that
  syncs second.
- Import hosts from an Ansible inventory (INI or YAML, with group vars and host ranges), from a Hetzner Cloud
  project or from a DigitalOcean account. The cloud API token is used once and not saved.
- Containers: "Containers" on a host opens a tab with its docker (or podman) containers. Pick one to see its
  logs, double-click for a shell inside it, and start, stop or restart it (production hosts ask first).
- Run a command on many hosts at once: "Run command on group…" on a group, "Run command…" on a host or
  "Run on hosts…" on a snippet opens a tab with a table of results (exit code, time and output per host),
  without opening terminals. Production hosts ask first; failed hosts can be ticked again with one click.
- A Keys section in the sidebar lists the keys in the vault and the server keys you trust. Keys can be
  exported (public, or private after a warning), imported, generated and deleted; a trusted server key can be
  forgotten so the next connection asks again.
- Split tabs mark the pane that has the keyboard with a tinted header and dim the others, instead of a thin
  frame. While typing is broadcast, every pane stays bright with a yellow header.
- The Settings page is laid out as cards: every row has its controls in one column of the same width and
  height, and general options are split from appearance.
- The SFTP browser shows the current folder in its own bar, with the item count and buttons to type or copy
  the path. Settings chooses where it sits: along the bottom or under the toolbar. A long path keeps its end
  in view.
- Portable mode: with a `sshelfy-data` folder next to the program, all data stays there (e.g. on a USB
  stick). On another computer the vault asks for the master password.
- Start with a host: `sshelfy prod-db` (a saved host's name), `sshelfy deploy@web.example.com:2222` or an
  `ssh://` link. Saved hosts connect right away; others open Quick connect filled in. A second launch hands
  its host to the running sshelfy instead of opening another window. On Windows, Settings can register
  sshelfy for ssh:// links; the Linux package offers it as an ssh:// handler.
- Import hosts from PuTTY and WinSCP (registry or WinSCP.ini) and MobaXterm (MobaXterm.ini), next to
  `~/.ssh/config`, in the same import dialog; PuTTY/WinSCP key files come along, passwords do not.
- SOCKS5, SOCKS4 and HTTP proxies per host (Session page), with an optional user and password (kept in the
  vault, not in backups). With jump hosts, the first host's proxy is used. Sessions that would run in the
  Windows OpenSSH client use the built-in client instead when a proxy is set.
- Keepalive interval (0 turns it off) and connection timeout per host, on the host editor's Session page;
  they apply to SSH, SFTP, jump hosts and sessions in the Windows OpenSSH client.
- Hosts can have a color, tags and a production mark (host editor, General page). The color shows in the
  host list and as a dot on the host's tabs, tags are searchable, and production hosts get a red tile in
  the host list, a red tab icon, a red bar over their terminal and a confirmation before typing is broadcast to them.
- Files dropped on an SSH terminal are uploaded into the session's current folder, through an SFTP pane
  opened next to the terminal (with the terminal's password).
- Tab groups: put any tabs in a named, colored group (tab menu → Add to new group). Click the group's
  label to collapse it, drag it to move the whole group, drag a tab onto a grouped tab to add it; layouts
  and the last session keep the groups.
- "Connect with files" in a host's menu opens its terminal and SFTP browser side by side in one tab,
  asking for the password once.
- The remote file editor shows line numbers and highlights syntax by file type (shell, YAML, JSON, INI,
  Dockerfile, Python, PHP, SQL, HTML, XML and more), in the colors of the light or dark theme.
- Dialogs no longer frame their default button with the keyboard focus ring until you press Tab;
  the editor's Save button and the Start tab's About link are better aligned.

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

[Unreleased]: https://github.com/sshelfy/sshelfy/compare/v1.0.3...HEAD
[1.0.3]: https://github.com/sshelfy/sshelfy/compare/v1.0.2...v1.0.3
[1.0.2]: https://github.com/sshelfy/sshelfy/compare/v1.0.1...v1.0.2
[1.0.1]: https://github.com/sshelfy/sshelfy/releases/tag/v1.0.1
