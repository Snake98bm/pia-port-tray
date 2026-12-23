# PIA Port Tray

A small Windows tray program that keeps qBittorrent's listening port set to the
port Private Internet Access (PIA) forwards.

It signs in to qBittorrent with an **API key** (qBittorrent 5.2 or newer), so no
user name or password is stored anywhere.

## What it does

Every 5 minutes (and 15 seconds after the network changes, for example when the
VPN reconnects):

1. Finds the PIA adapter's address (WireGuard or OpenVPN adapter).
2. Asks PIA for the forwarded port: `piactl get portforward`.
3. Reads qBittorrent's listening port and changes it when it differs.
4. Reads the DHT node count. When it is 0, qBittorrent is asked to close
   (so it saves its state), then started again. This is skipped when DHT is
   switched off in qBittorrent, for the first 3 minutes after it starts, and in
   a check that just changed the port. When 2 restarts in a row do not bring
   DHT back, qBittorrent is left alone for an hour before it tries again.

On a first run nothing is checked or changed until Save has been pressed once
in Settings.

When qBittorrent does not answer at the address as set, the program looks at
the port to see whether it speaks HTTP or HTTPS, and also tries the address the
Web UI is tied to in qBittorrent's settings and 127.0.0.1, then uses what
answers (switch this off in Settings if you do not want it). "Read from
qBittorrent" in Settings fills in the Web UI port, HTTP or HTTPS, address and
the API key from `%AppData%\qBittorrent\qBittorrent.ini`. When the key is
regenerated in qBittorrent later, the program picks up the new one by itself.
With "Read these from qBittorrent every time this program starts" ticked (the
default), the same values are read again at each start, and what changed is
written to the log.

A found address is not kept for good: every 30 minutes the address as set is
tried first again, so HTTPS comes back by itself.

With "Accept a self-signed certificate" on, the first certificate qBittorrent
answers with is remembered, and from then on only that one is accepted (or the
one qBittorrent's own settings name, after you replace it). A certificate that
is neither stops the check before the API key is sent. Press Test and Save in
Settings to accept a new one by hand.

The API key is only ever sent over plain HTTP to this PC's own addresses. For
any other address HTTPS is required, and the automatic fallback never switches
such an address to HTTP.

The tray icon is green when all is well, amber when PIA is not connected or has
no port, and red when qBittorrent cannot be reached or refuses the key.

## Set up

1. In qBittorrent: Options > WebUI > API Key > Generate, then copy the key
   (it starts with `qbt_`).
2. Download `PiaPortTray.exe` from the
   [latest release](https://github.com/Snake98bm/pia-port-tray/releases/latest),
   put it in a folder that will stay, and run it.
3. The Settings window opens the first time. Press "Read from qBittorrent"
   (or paste the key and set the Web UI port yourself), press Test, then Save.
4. Tick "Start when I sign in to Windows" (also in the tray menu).

Settings and the log are in `%AppData%\PiaPortTray`. The API key is saved
encrypted for your Windows account.

## Updates

Once a day the program asks GitHub whether a newer release exists. With
"Install a new version by itself" ticked (the default) it downloads the new
`PiaPortTray.exe` from this project's releases, checks it (GitHub's SHA-256 for
the file, and that it really is this program in the announced version), swaps
it in and restarts. With the box unticked it only tells you, and the tray menu
has an "install now" entry. Both can be switched off in Settings, and
"Update automatically" in the tray menu switches the two together.

The program must be in a folder it can write to (not Program Files) to update
itself. The exe is not code-signed: what you run is what this repository's
GitHub Actions build published.

## Build

    dotnet build src/PiaPortTray -c Release
    dotnet test tests/PiaPortTray.Tests

The program targets .NET Framework 4.8, which is part of Windows 10 and 11, so
the single exe needs nothing installed. It builds on Linux or Windows with the
.NET SDK.

A push to `main` with a new `<Version>` in `PiaPortTray.csproj` is built by
GitHub Actions and published as a release.
