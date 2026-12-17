# SMP

A skinnable player for Spotify and your own music: a small pop-out controller for Windows that wears Windows Media Player skins.

## What it does
WMP skins load and control Spotify. Right-click a skin for its menu (size, shuffle, like…),
or hold Ctrl and turn the mouse wheel to resize it. "Customise…" holds the skins and visualisers: preview, favourite, and drop new files on it to add them. "Browse Spotify…", or the Browse tab of a large skin playlist, searches all of Spotify and your library, and plays or queues from it. "Lock windows" moves all of a skin's windows together. The skin used last opens at the next start. See `ENGINE-NOTES.md`.

## Build and run
Needs the .NET 10 SDK on Windows 10 (19041) or later.

    dotnet run --project src\SkinPlayer

## How it talks to Spotify
- **Windows media controls** (local, no sign-in): title, artist, album, art, play/pause, next, previous, seek, position.
  Also shuffle/repeat if Spotify exposes them there.
- **Spotify Web API** (after "Sign in to Spotify"): like/unlike, shuffle and repeat (incl. repeat one), volume, up-next queue.
  Also the songs of the playing album or playlist (to tell queued songs apart) and starting a given song.
  Called on track change, button press, and by slow polls (every 2 min while playing here, 15 s elsewhere, 60 s idle): the Personal tier has quotas.

Everyone uses a Spotify app ID of their own (setup explains how); none is in the program. Without one the basics work: play, pause, skip, skins, visualisers, your own music.
Sign-in uses PKCE with redirect `http://127.0.0.1:8888/callback`. The refresh token is DPAPI-encrypted in
`%LOCALAPPDATA%\SkinPlayer\spotify-token.bin`; the log is next to it in `log.txt`.

## What is in here
- `src/SkinPlayer`: the program (C#, WPF). `Engine` holds the skin engine (JavaScript, shown in WebView2), `ThirdParty` the work of others.
- `tools/Installer`: `bash tools/Installer/build.sh` builds `dist/SMP-Setup.exe`.
- `tools/SkinLab`: a development tool that presses everything in a skin and reports what doesn't work.
- `ENGINE-NOTES.md`: how the skin engine works, and why.

No skins are included: they belong to the people who made them. The setup guide in the program links to sites that have them.
Microsoft's own visualisers aren't included either. Alchemy is used from the user's own copy of Windows.

## Privacy
SMP has no accounts, adverts or tracking. It talks to Spotify (only after linking), to GitHub for the update check (can be
switched off) and otherwise to nobody. Settings, the log and the encrypted sign-in stay in `%LOCALAPPDATA%\SkinPlayer`.

## Credits
- butterchurn, butterchurn-presets and milkdrop-preset-converter by Jordan Berg (MIT), and the many makers of the MilkDrop presets.
- Microsoft Edge WebView2. Licences: `THIRD-PARTY-NOTICES.txt`.
- Song details and cover pictures of Spotify songs: content from Spotify.

SMP is made by a fan. It isn't made or endorsed by Spotify or Microsoft.
