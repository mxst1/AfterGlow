# Afterglow 1.11.1

Afterglow turns the current song into the whole screen. Its cover becomes slow, soft light behind every view, and timed lyrics fill in as they are sung.

- **Nightfall** rests on a clock, the cover, and a small transport. When lyrics start, the cover moves to the corner and the words take over.
  - **Rush:** words wait in the distance, come forward as they are sung, then streak past in a trail of light. Sparks stream by, the scene answers each word, and the cover drifts in and out of focus behind them.
  - **Constellation:** every word lights a star, joined to the one before it, reading left to right as you drift through the night sky.
  - **Neon:** each line is a neon sign on a brick wall. Words flicker on as they are sung, over their reflection in a wet street.
  - **Orbit:** words circle the album cover, passing behind it and swinging to the front as they are sung.
  - **Embers:** words form from sparks, cool, then burn away in the wind.
  - **Rain:** words are wiped into a foggy window, and drip.
  - **Skyline:** words light up in the windows of a city at night.
  - **Lines:** calm scrolling lines.
  - When nobody is singing, each scene plays to the music instead: a spectrum, drum hits, and how full the song is.
  - **Pick a style for each song** chooses from the song's pace and switches for the chorus. Press **F** to keep a style for a song.
  - Press **C** to switch, or use Scene settings. Light runs around the window's edge in all of them. Songs without word timing get estimated word times in every style but Lines. Reduce motion always shows Lines.
- **Lyrics** puts the cover beside the full scrolling lyrics. Click a line to jump to it.
- **Turntable** slides a record out of the cover and turns it at 33⅓ rpm.

A track with no cover gets abstract art in the selected palette, never art from the previous track. The original **Night Signal** demo and diner artwork are included. Afterglow does not replace or modify the Windows lock screen.

## Run

Extract the Windows ZIP and open `Afterglow.exe` inside the extracted `Afterglow` folder. Leave its companion files in place. This x64 app uses the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0), already available on the Windows PC used to build it.

- Afterglow opens on whatever this PC is playing, or waits for a song to start.
- **Space** plays or pauses. **Play demo** in Scene opens the original Night Signal demo, which works offline. Its word choreography is timed to the instrumental.
- **F11** fills the display and keeps it awake while music plays. **Esc** exits fullscreen. Move the pointer to reveal controls during playback.
- **V** toggles Nightfall and Studio. **L / T** select the Lyrics or Turntable view; **I** opens the floating mini-player. **S** opens Scene controls and **M** selects the next monitor.
- **Source → Windows audio** follows media metadata from another player, such as Spotify or a browser. Playback stays in that app. Play, pause, previous, next, and the timeline control it when the player allows that; **N / P** skip tracks. When the player shares cover art, the artwork updates with the track. Some players do not share artwork or a usable position. Or use **Source → Open a local track** for local audio. Nightfall can use embedded MP3 cover art or a matching JPG, JPEG, or PNG beside the track.
- A timed **.lrc** file can be imported in the Lyrics menu. Standard LRC displays line-timed lyrics; enhanced LRC supplies actual word timing. **[ / ]** nudge the timing. **Find lyrics automatically** is on by default: for each new track, Afterglow sends its title, artist, and duration to [LRCLIB](https://lrclib.net/docs) and uses word timing when available. Turn it off in Scene to send nothing; **Find synced lyrics** then asks before each lookup.
- **Sync lyrics to the music** is on by default. While a song plays, Afterglow listens to that player's own sound, recognizes the words on this PC with [whisper.cpp](https://github.com/ggml-org/whisper.cpp), and moves the lyrics to match. The sound is held in memory only and nothing is sent anywhere. The timing it learns is saved in `%LOCALAPPDATA%\Afterglow\timing`, so the song starts in sync next time. It needs some clear singing first, and leaves the timing alone when it is not sure.
- Found and imported lyrics are saved in `%LOCALAPPDATA%\Afterglow\lyrics` and return with the track, including offline. **Remove lyrics for this track** in the Lyrics menu clears a wrong match and stops it being looked up automatically again.
- Use **Reduce motion** in Scene for steady visuals. Afterglow never uses the microphone.
- **React to the music** reads drum hits and the spectrum from the player's own sound, in memory, on this PC.
- **Live wallpaper** plays the scene behind the desktop icons while Afterglow is open, without changing the Windows wallpaper. **Show when I'm away** fills the screen after 3 minutes without input while music plays. Both are off until switched on.

## Build

Open `Afterglow.csproj` with the .NET 10 Windows SDK or run `.\Package.ps1`. The package is written under `dist\1.11.1`. Previous releases are left in place. No third-party NuGet packages are required. Lyric syncing needs the `Listen` folder: the command-line program and libraries from whisper.cpp's `whisper-bin-x64.zip` (release b5907) and the `ggml-base-q5_1.bin` model. It is not tracked by Git. Without it, everything else still works.

