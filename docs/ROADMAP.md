# Roadmap

What is planned next. Nothing here is a promise; priorities follow what users
ask for, so comment on or open an issue if something matters to you.

What already shipped is in [CHANGELOG.md](../CHANGELOG.md).

## Distribution

- Code-signed releases (SignPath Foundation for open-source projects), so Windows SmartScreen does
  not warn on first start.
- Installer with Start menu entry and uninstaller.
- Packages for `winget` and Scoop.
- In-app update on Linux (it works on Windows).

## Platforms

- A signed and notarized macOS build.
- Linux packages beyond the `.tar.gz`: AppImage, `.deb`, Flathub, and an arm64 build.
- macOS: Keychain for "unlock automatically" and Touch ID instead of Windows Hello.

## SSH

- Agent and X11 forwarding inside the built-in SSH client (today these sessions run in the
  Windows OpenSSH client, because SSH.NET cannot open the needed channels).
- SFTP with FIDO2 security keys.
- Host import from AWS.

## Everyday use

- More interface languages (Polish is in), and translated connection errors.
- Accessibility pass (screen readers, keyboard navigation everywhere, high contrast).

## Terminal

- Ligatures and font fallback settings.
- Kitty graphics protocol, in addition to sixel and iTerm2 images.
- Session replay with a timeline.
