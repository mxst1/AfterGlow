# Afterglow

A fullscreen now-playing display for Windows with synced lyrics. It picks up whatever is playing in Spotify, a browser or most other players, and colours the screen from the album art.

Written in C# and WPF, with no NuGet dependencies.

## Building

You need 64-bit Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/mxst1/Afterglow.git
cd Afterglow
dotnet run
```

`.\Package.ps1` builds a release zip into `dist\`. Running that only needs the .NET 10 Desktop Runtime.

### Lyric syncing (optional)

Afterglow can listen to the player's audio and correct lyric timing using [whisper.cpp](https://github.com/ggml-org/whisper.cpp). The files are too big for the repo, so put these in a `Listen` folder next to the `.csproj`:

- the command-line program and libraries from `whisper-bin-x64.zip` (release b5907)
- the `ggml-base-q5_1.bin` model

Everything else works without it.

## Usage

Start the app and play something. You can also open a local file from **Source > Open a local track**, or use **Play demo** in the Scene menu.

There are three views:

- **Nightfall**: clock and cover art, with animated lyrics when the singing starts
- **Lyrics**: cover next to scrolling lyrics; click a line to jump to it
- **Turntable**: the cover with a spinning record

Nightfall has eight lyric styles: Rush, Constellation, Neon, Orbit, Embers, Rain, Skyline and Lines. It can also pick one per song.

There's also a floating mini-player, a live wallpaper mode, and an option to fill the screen after 3 minutes idle while music plays.

### Shortcuts

| Key | Action |
| --- | --- |
| `Space` | Play / pause |
| `N` / `P` | Next / previous track |
| `F11` / `Esc` | Enter / exit fullscreen |
| `V` | Switch between Nightfall and Studio |
| `L` / `T` | Lyrics / Turntable view |
| `C` | Change lyric style |
| `F` | Keep the current style for this song |
| `[` / `]` | Nudge lyric timing |
| `I` | Mini-player |
| `S` | Scene settings |
| `M` | Move to the next monitor |

## Lyrics

Lyrics come from [LRCLIB](https://lrclib.net), or you can import your own `.lrc` file. Line-timed and word-timed files both work. If a song only has line timing, word timing is estimated.

If the wrong lyrics show up, use **Remove lyrics for this track** in the Lyrics menu.

Lyrics are saved in `%LOCALAPPDATA%\Afterglow\lyrics` and corrected timing in `%LOCALAPPDATA%\Afterglow\timing`.

## Privacy

Automatic lyric lookup is on by default and sends the track's title, artist and duration to LRCLIB. You can turn it off in Scene settings.

Audio is processed in memory on your PC and never uploaded. The microphone isn't used.

## Known issues

- Some players don't share cover art or playback position, so artwork or syncing may not work with them.
- Lyric syncing needs some clear vocals before it can correct the timing.
