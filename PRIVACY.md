# Privacy policy

sshelfy is a free, open-source SSH and SFTP client. This policy covers every version of it, including the one in the
Microsoft Store. Last changed: 28 December 2026.

**The sshelfy project collects no data about you.** There is no account, no telemetry, no advertising and no server
of ours that the app reports to.

## What stays on your computer

Saved hosts, settings, snippets, the command history, session recordings and logs are kept in your user profile
(`%AppData%\sshelfy` on Windows, `%UserProfile%\.sshelfy` in the Microsoft Store version), or in the folder you chose
for them. Passwords and private keys are kept in a vault encrypted with your master password. The diagnostic log
records connection events and errors, never passwords, keys or terminal output. [SECURITY.md](SECURITY.md) and the
README describe the encryption.

## What sshelfy connects to

- **Your servers**, when you open a session, a transfer or a tunnel, with the credentials you chose for them.
- **GitHub**, at most once a day, to ask for the number of the latest version, and to download an update when you
  install one. The check can be turned off in Settings. The Microsoft Store version does not do this; the Store
  updates it.
- **Hetzner Cloud or DigitalOcean**, only when you import hosts from there, with the access token you enter.

Those services see your IP address, as with any connection, and handle it under their own privacy policies.

If you turn on sync, sshelfy writes an encrypted file into a folder you choose. When that folder belongs to a cloud
service such as OneDrive, that service stores the encrypted file.

"Report a problem" opens a GitHub form in your browser with the versions of sshelfy and of your system filled in.
Nothing is sent until you submit it.

## Your choices

You can look at, export or delete your data at any time: hosts, keys and history in the app, and everything at once
by deleting the data folder (About → Open data folder). Uninstalling sshelfy keeps that folder, so that a new
installation finds your hosts again.

## Questions

Open an issue at <https://github.com/sshelfy/sshelfy/issues>. Changes to this policy are listed in the
[history of this file](https://github.com/sshelfy/sshelfy/commits/main/PRIVACY.md).
