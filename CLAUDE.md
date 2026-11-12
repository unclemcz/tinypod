# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project

`tinypod` is a cross-platform desktop podcast app built on [Avalonia UI](https://avaloniaui.net) v12.1.4 targeting .NET 10. Its differentiator is speech-to-text (Whisper) plus a translation API that renders transcripts in a target language. The repository root holds a single project (`tinypod.csproj`) — there is no solution file and no test project. The tree is not a git repository, so `git` commands will fail until one is initialized.

`订阅管理` (ManagePage) and `已订阅` (SubscriptionsPage) are the two **finished** features. ManagePage searches the iTunes catalogue for podcasts and subscribes to a search result, loads real RSS feeds, adds and removes subscriptions, refreshes them, and persists the list to disk. SubscriptionsPage shows the subscribed podcasts, their episodes, downloads episode audio to disk and plays it. The remaining two screens (`SettingsPage`, `TranscriptPage`) are still mostly **static skeletons** — hard-coded markup with no view models or data binding. The 翻译 section of `SettingsPage` and the whole of `TranscriptPage` are the exceptions: they are bound and they work (see *The translation settings* and *The transcript page*). `HistoryPage` is bound as well (see *The history page*). Treat the rest of the settings page as the layout to be confirmed before its feature work begins.

Transcription and translation run now: the transcript page transcribes an episode with Whisper.net and sends the text to the translation API. The episode list still shows the download state where the design showed a transcription state — the transcription is started from the transcript page, not from the list.

MVVM is set up with `CommunityToolkit.Mvvm` 8.4.0 (source generators, `ObservableObject` + `[ObservableProperty]`/`[RelayCommand]`). There is no DI container: `App.axaml.cs` is the composition root and hands instances to the view models directly.

## Commands

```bash
dotnet build                # Debug build
dotnet build -c Release     # Release build
dotnet run                  # Launch the app (requires a display; $DISPLAY must be set)
dotnet restore              # Restore packages
dotnet clean
```

Output goes to `bin/<Config>/net10.0/`. There are currently no tests, so `dotnet test` has nothing to run — create a test project (`dotnet new xunit`) when test coverage is needed, and run a single test with `dotnet test --filter <FullyQualifiedName>`.

Use `dotnet build -t:Rebuild` when XAML changes: an incremental build can report success while the Avalonia XAML compiler has failed, leaving a stale binary that throws `XamlLoadException` at startup.

NuGet is pinned to the Huawei Cloud mirror in `nuget.config` (`<clear />` then one `huaweicloud` source), so nuget.org is **not** consulted. Any new package must be resolvable from that mirror.

## Architecture

The Avalonia startup chain, all inside the root project:

- `Program.cs` — `AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().WithDeveloperTools() (DEBUG only).LogToTrace()`, started via `StartWithClassicDesktopLifetime(args)`. No Avalonia, third-party, or SynchronizationContext-dependent code may run before `AppMain` is called.
- `App.axaml` — `RequestedThemeVariant="Default"` (follows the OS theme), `<FluentTheme />`, plus `Application.Resources` (palette) and `Application.Styles` (control styles).
- `App.axaml.cs` — `Initialize()` loads the app-level XAML via `AvaloniaXamlLoader.Load(this)` and then calls `SettingsService.Initialise()`, which applies the stored theme over the one the XAML asks for; `OnFrameworkInitializationCompleted()` assigns `desktop.MainWindow = new MainWindow()`. The constructor is also the composition root: it builds `SubscriptionService`, `CoverImageLoader`, `EpisodeDownloadService`, `AudioPlayerService` and the view models (`ManageViewModel`, `SubscriptionsViewModel`, `PlayerViewModel`) and exposes them as properties.
- `MainWindow.axaml` / `MainWindow.axaml.cs` — the app shell: left nav sidebar, a `ContentControl` page host, and a persistent player bar across the bottom. The code-behind's `Navigate(key)` swaps the hosted page and syncs the nav selection; pages are cached in a `Dictionary<string, UserControl>`. The window's `DataContext` is the `App` instance, so the player bar and the sidebar read from the view models; every page brings its own `DataContext`.
- `app.manifest` — Windows-only manifest wired up via `<ApplicationManifest>`. Do not remove it: it is required for window transparency and embedded controls.

### Data layer

`Models/` holds plain POCOs, `Services/` holds everything that touches the network or the disk:

| File | Role |
|---|---|
| `Models/PodcastSubscription.cs` | One subscription: title, feed URL, category, cover URL, episode counts, `LastError`. `HasCustomTitle` records a user rename so a refresh does not overwrite it. |
| `Models/PodcastEpisode.cs` | One episode: title, publish date, duration, audio URL, size, download/transcription flags and `LocalPath` — where the downloaded audio lives. |
| `Models/PodcastSearchResult.cs` | One hit from the iTunes search API: title, author, feed URL, artwork URL, genre, episode count. |
| `Services/ISubscriptionStore.cs` | Persistence contract + `JsonSubscriptionStore`. Writes `subscriptions.json` under `Environment.GetFolderPath(ApplicationData)/tinypod` (`~/.config/tinypod` on Linux) via a `.tmp` file and `File.Move(overwrite: true)`, so a crash cannot truncate the list. |
| `Services/PodcastFeedClient.cs` | Fetches and parses RSS 2.0 and Atom feeds into `FeedInfo`/`FeedEpisode` records. |
| `Services/ITunesSearchClient.cs` | Searches the iTunes Search API for podcasts (`media=podcast&entity=podcast`) and parses the JSON envelope. Drops hits without a `feedUrl`, because they cannot be subscribed to. |
| `Services/SubscriptionService.cs` | Owns the subscription list: load/save, add, remove, edit, refresh. Records feed failures on `LastError` instead of throwing, so one broken feed cannot abort a batch refresh. A refresh keeps the download state of the episodes it already knows. |
| `Services/CoverImageLoader.cs` | Caches downloaded cover images (`Avalonia.Media.IImage`) per URL. |
| `Services/EpisodeDownloadService.cs` | Downloads episode audio into `<LocalApplicationData>/tinypod/media/<podcast>/<hash>-<title>.<ext>`. Writes a `.part` file first and moves it into place afterwards, so an interrupted download never leaves a truncated file that looks complete. |
| `Services/AudioPlayerService.cs` | Plays a local audio file. .NET has no audio API and the cross-platform libraries cover one platform each, so the file is handed to a player program that is installed on the machine: **ffplay**, **mpv**, **vlc** or **afplay**. ffplay and mpv report the position they are at, which drives the seek bar; for the others the elapsed time is measured. |
| `Services/FeedText.cs` | Turns the HTML a feed puts in its description into plain text. `Shownote` keeps the paragraphs of the notes of an episode, so they can be read. |
| `Services/ShownoteService.cs` | Keeps the notes of the episodes: the details the feeds carry with them. They live in `shownotes.json` next to the subscriptions — there is one set of notes for every episode of every podcast, and the subscriptions are written every time a download finishes. |
| `Services/AudioDurationReader.cs` | Reads the exact length of an audio file: it counts the frames of an mp3 and reads the header box of an m4a. |
| `Services/AppTheme.cs` | The theme of the interface: `System`, `Light` or `Dark`. |
| `Services/SettingsService.cs` | Owns the settings of the app: the theme of the interface, the folder the episode audio is downloaded into, the folder the speech models are kept in, the settings of the translation (including how many requests may be on their way to the API at the same time), the engine and the model of the speech-to-text, the size of the text of the transcript, and the proxy (`ProxyMode`, `ProxyHost`, `ProxyPort`). They all live in `settings.json` next to the subscriptions, so changing one cannot overwrite the others. |
| `Services/HttpClientProvider.cs` | Builds the shared `HttpClient`. Every client it builds goes through the proxy that is configured now — see *The network settings*. |
| `Services/ProxyMode.cs` | How the app reaches the internet: `None`, `System` or `Custom`. |
| `Services/TranslationClient.cs` | Talks to a translation API that speaks the OpenAI chat completion protocol: a POST with the model, the messages and the key in the `Authorization` header. `CheckAsync` asks the API one short question, to find out whether the endpoint, the model and the key work together. A rate limit or a busy service is waited out and the request is made again. An answer that carries no message is reported with the reason the model gave (`finish_reason`), because that is what tells a cut short answer from a broken answer. |
| `Services/TranslationPresets.cs` | The translation services the settings offer: DeepSeek and a custom OpenAI-compatible one, each with the endpoint and the model it is known for. |
| `Services/TranslationLanguages.cs` | The languages the transcript can be translated into, in the order the picker shows them. |
| `Services/WhisperModelService.cs` | Keeps the Whisper models on disk and downloads the ones that are missing: the ggml files of whisper.cpp, from `huggingface.co/ggerganov/whisper.cpp`. |
| `Services/WhisperTranscriber.cs` | Transcribes audio with Whisper.net: the model is loaded with `WhisperFactory`, the audio is a 16 kHz mono WAV. |
| `Services/WhisperRuntime.cs` | Finds the CUDA runtime of the machine and loads it, so Whisper.net picks the CUDA build instead of the Vulkan one (which runs on the integrated graphics and is much slower). It also remembers the runtime that was picked and tells the interface about it (`RuntimeLoaded`). |
| `Services/AudioConverter.cs` | Turns the audio of an episode into the 16 kHz mono WAV that Whisper.net reads — with ffmpeg, which has to be installed on the machine. |
| `Services/TranscriptService.cs` | Keeps the transcript of an episode on disk: the audio file with a `.json` extension next to it. The text and the translation of every line are in that one file, so both are read back the next time the episode is played. `Read` tells what the file holds — the file is the truth about the state of an episode. |
| `Services/HistoryService.cs` | Keeps the record of what was listened to: one entry per episode and day, with the time that was heard. The file is `history.json` next to the subscriptions. |
| `Services/BatchService.cs` | Does the work of a batch: the audio of an episode is downloaded when it is not on the disk, the transcript is written, and the transcript is translated. |
| `Services/StorageService.cs` | Measures what the app has on the disk — the audio and the transcripts next to it — and deletes the downloaded audio. Only the audio is deleted: the transcript is the file with the same name and a `.json` extension, and it is left alone. |
| `Services/TranscriptTranslator.cs` | Translates a transcript with the API of the settings: the lines go in batches of fifteen, numbered, and the answer is read back by the number. The batches do not depend on each other, so several of them are on their way to the API at the same time — as many as the settings allow. A batch the model cannot answer is cut in half and the halves are sent. |

A fresh installation (empty store) is seeded with three live feeds — `feeds.megaphone.fm/darknetdiaries`, `rss.art19.com/apology-line`, `feeds.npr.org/500005/podcast.xml` — so the Manage page has content on first run. The list lives in `SubscriptionService.SeedFeeds`.

**Feed parsing is streaming, not DOM-based.** Podcast feeds run to tens of megabytes, so `PodcastFeedClient` walks them with an `XmlReader` and materialises only one `<item>` at a time. Three consequences:

- `XNode.ReadFrom(reader)` and `XmlReader.Skip()` **already advance the reader**. The parse loop must `continue` after calling them — an extra `reader.Read()` skips every second episode.
- **Every branch of the parse loop has to advance the reader, even when it has nothing left to record.** Writing `title ??= TextOf(reader)` skips the read when the value is already set, so the reader never moves — and a feed carrying both `<title>` and `<itunes:title>` (or `<subtitle>` and `<summary>`) then loops forever. Read the element first, assign afterwards.
- Namespace-prefixed names must not be passed to LINQ to XML (`parent.Element("itunes:image")` throws `XmlException`). `PodcastFeedClient.Element` matches on the local name and then checks `GetPrefixOfNamespace`.

**An iTunes duration is not a sum of its parts.** `<itunes:duration>` comes in three shapes: `HH:MM:SS`, `MM:SS` and a plain number of seconds. The parts are hours, minutes and seconds — adding them up as seconds turns `00:49:59` into 1:48, which looks plausible enough to survive a quick look. `PodcastFeedClient.ParseDuration` reads them in place instead.

**The duration a feed publishes is an estimate, and it can be minutes wrong.** Publishers compute it from the size of the file and the bitrate they aimed for. The Daily is an example: its `<enclosure length>` is about 1.9 MB short of the file it points at, so every episode looks exactly 120 seconds shorter than it is — the mp3s are fine, only the metadata is wrong. The m4a feeds publish the length of the media itself and are exact.

The file knows the real length, so the app measures it: `AudioDurationReader` counts the frames of an mp3 (each frame says how many samples it holds) or reads the header box of an m4a. The measurement is stored in `PodcastEpisode.MeasuredDuration` and survives a refresh of the feed; the list shows the measured length when there is one and the feed's length otherwise. `ffplay` reports the length of the file it opens as well, and that report wins over the feed's — so the seek bar of the player bar is right from the first second of a playback.

The parse runs on the thread pool (`Task.Run` in `FetchAsync`) — parsing a feed of tens of megabytes takes seconds and would freeze the window on the UI thread. `FetchAsync` also bounds download *and* parse with a 120-second token of its own, because `HttpClient.Timeout` no longer covers the body once the response is streamed.

**IPv6-first connects stall on some networks.** `HttpClientProvider` installs a `SocketsHttpHandler.ConnectCallback` that resolves the host, tries IPv4 addresses first, and gives each attempt 8 seconds. Without this, roughly two thirds of feeds time out.

**The user agent has to look like a browser.** `HttpClientProvider.UserAgent` is a plain Chrome signature. Podcast hosts and the WAFs in front of them answer with 403 for anything else — including a user agent that merely mentions the project's repository URL.

**Podcasts are found through the iTunes Search API**, not by pasting a feed URL: `https://itunes.apple.com/search?term=…&media=podcast&entity=podcast&limit=10`. The search takes a keyword and nothing else; the three remaining parameters are fixed. The API defaults to the US storefront. Not every hit has a `feedUrl`; those are dropped because they cannot be subscribed to. The artwork URLs end in a size segment (`…/100x100bb.jpg`), so a larger variant is the same URL with that segment swapped.

### Downloads and playback

Downloading an episode and playing it are two separate steps, and both of them reach outside the process:

- **Downloading** (`EpisodeDownloadService`) streams the audio into `<LocalApplicationData>/tinypod/media/<podcast>/<hash>-<title>.<ext>`. The length of the file is measured right after the download, so the episode shows its real length instead of the estimate the feed published. The file name carries a hash of the episode id, so two episodes with the same title do not collide. The episode keeps the path in `PodcastEpisode.LocalPath`, which is stored with the subscriptions, so the file is still found after a restart. A download is written to a `.part` file and moved into place at the end — an interrupted transfer must not leave a file behind that looks complete.
- **Playing** (`AudioPlayerService`) hands the file to a player program that is installed on the machine. .NET has no audio API of its own, and the libraries that do exist (`NAudio`) only cover Windows and macOS, so the service looks for **ffplay**, then **mpv**, then **vlc**, then **afplay** on the `PATH` and drives the first one it finds. When none is there, the episode cannot be played and the player bar says so.

Two consequences of driving an external player:

- **Pausing stops the player.** None of the players can be paused, so `Pause` kills the process, keeps the position and `Resume` starts the file again from there. Seeking works the same way (`-ss` for ffplay, `--start` for mpv).
- **The position comes from the player when it reports one.** ffplay prints its status line (`4.35 M-A: …`) and mpv prints the position on a line of its own; both are parsed as they arrive. **Both report the position within the file**: after a seek to 30 s ffplay starts printing 29.98, not 0 — so the offset must not be added again, or the position (and the seek bar) ends up at twice the real one. For the players that report nothing, the elapsed time since the start plus the offset is measured instead.

**The buttons next to the play button move the playback by 30 seconds.** They are not the previous and the next episode: they are `PlayerViewModel.BackCommand` and `ForwardCommand`, which seek 30 seconds back and on (`SkipAmount`). The number on the buttons is `PlayerViewModel.SkipSecondsText`, so the code and the label cannot drift apart. The commands of the previous and the next episode are still there (`PreviousCommand` / `NextCommand`), but nothing is bound to them any more.

**The pause is not part of the playback.** `AudioPlayerService.Pause` stops the clock of the service along with the process: the clock keeps running otherwise, and the position that is read when the playback continues is the one it would have without the pause — the time bar jumps over it. `Stop` and the end of the file stop the clock as well, so the position that is measured when nothing plays is the one that was kept.

**The player bar can hold an episode without playing it.** `PlayerViewModel.LoadEpisode` puts an episode into the bar (title, podcast, length) and stops whatever was playing; `TogglePlayPause` then starts it when the state is `Stopped`, so the play button of the bar plays the episode that is loaded. The length of the episode is known before the playback starts (`AudioPlayerService.SetDuration`), so the bar shows it right away — the player reports the real length only once it runs. The transcript page uses this: the episode that is picked in its picker is the one the bar plays (see *The transcript page*).

**The player does not outlive the app.** The player is a program of its own (ffplay, mpv, vlc, afplay), so it keeps playing when the app that started it is gone — the episode would carry on in the background with nothing to stop it. The app therefore stops it when it goes: `App.OnFrameworkInitializationCompleted` hooks the `Exit` of the lifetime (`Player.Dispose()` kills the process) and the `ProcessExit` of the runtime, which covers the paths where the app is told to stop (a signal, the end of the session). `Exit` is the right place and not `ShutdownRequested`: the latter can be cancelled, and the playback would be gone for nothing. A player that is killed with `SIGKILL` cannot be caught by anything — the process of the player is its own, and there is no way to make it die with the app on every platform.


### Cancelling a download

**A running download can be cancelled, and a finished download does not start the playback.**

- Every row of the episode list has a token of its own: `EpisodeListItemViewModel.DownloadAsync` links a new `CancellationTokenSource` to the one of the page and hands it to `EpisodeDownloadService.DownloadAsync`. Cancelling one download therefore does not touch the other downloads that are running — and the rows are kept when the selected podcast changes, so a download can still be cancelled after switching away and back.
- **The button of the row is the cancel button while the download runs.** `PrimaryActionAsync` branches on `IsDownloading`: it cancels the transfer instead of starting a new one, and the row shows the cross (`IconCancel`) instead of the download arrow. The button stays enabled while the download runs — that is the only way to cancel it.
- **The button carries a different command while the download runs.** `EpisodeListItemViewModel.ActionCommand` returns `CancelDownloadCommand` while `IsDownloading` and `PrimaryActionCommand` otherwise. The two cannot be the same command: the download *is* the pending execution of `PrimaryActionCommand`, and an `AsyncRelayCommand` refuses to run while an execution of it is pending — Avalonia therefore disables the button and the click never reaches the command (see the pitfall below).
- The service deletes the `.part` file when the transfer is aborted, so a cancelled download leaves nothing behind. The row catches the `OperationCanceledException` itself (a cancellation is not a failure, so the pill does not turn red) and resets its state in the `finally` block.
- **A finished download does not play the episode.** The first press of the button downloads, the next one plays. `PrimaryActionAsync` returns after the download instead of falling through to `PlayEpisode`.

### The speech-to-text settings

The 语音转写 section of the settings page configures Whisper. The engine is **Whisper.net** (`Whisper.net` 1.9.1 plus `Whisper.net.AllRuntimes`, which carries every native library) — the models are the ggml files of whisper.cpp, the format the library reads.

- **转写引擎** is the local engine (Whisper.net) or the Whisper API of OpenAI. There is no 自建兼容接口. The model row belongs to the local engine and is disabled for the other one.
- **模型** is one of the models of `WhisperModelService.Models` — the names, without "fastest" or "recommended" behind them. `turbo` is the `ggml-large-v3-turbo.bin` of whisper.cpp. The picker of the settings page lists them in the order of that list, and the view model looks the models up by name, so the two have to stay in step.
- **模型文件目录** is where the models are kept (`~/.local/share/tinypod/models`).
- **There is no compute device.** The section does not ask for CPU or GPU: `Whisper.net.AllRuntimes` ships every native library, and the loader picks one itself. It probes the CUDA runtimes first (CUDA 13, then CUDA 12, the driver being checked with `cudaRuntimeGetVersion`), then Vulkan, CoreML, OpenVino, and finally the CPU build — so a machine with only CUDA 12 drivers falls back to `Whisper.net.Runtime.Cuda12` without being asked anything. The app therefore sets nothing: `WhisperFactory.FromPath` loads whatever fits. `RuntimeOptions.RuntimeLibraryOrder` would change the order, but it is left alone.

**Picking a model that is not on disk asks whether it should be downloaded.** The question is a dialog; the answer starts the download. The download is written to a `.part` file and moved into place at the end, so an interrupted transfer leaves nothing behind that looks like a model. The progress is shown under the model row — the percentage like the episode list shows it, and a slim bar whose fill is sized in pixels (the width of the track is kept in the view model, the way the seek bar of the player bar does it).

**The models are downloaded by the app, not by `WhisperGgmlDownloader`.** Two reasons: the download has to report a percentage, and the library hands out a stream without the length of the file; and the CDNs in front of the models answer 403 to a client that does not look like a browser — the same rule the podcast feeds obey. The files come from `huggingface.co/ggerganov/whisper.cpp`.

`WhisperTranscriber` is the place that touches the library: it loads the model with `WhisperFactory.FromPath` and processes a 16 kHz mono WAV. The episode pipeline is what calls it — the audio of an episode has to be converted to that format first.

### The runtime of the transcription

**The CUDA runtime is a separate download, and the driver is not enough.** The NVIDIA driver only ships `libcuda.so.1`; the CUDA *runtime* (`libcudart`, `libcublas`, `libcublasLt`) is a separate download and is not installed system-wide by the driver. Whisper.net finds the CUDA build by loading `libcudart.so.13` (then `.so.12`) **by name** — so on a machine that has a perfectly good RTX 4070 but no CUDA runtime, the probe fails and the loader falls through to Vulkan.

**The Vulkan fallback is the slow one, and it uses the wrong GPU.** whisper.cpp's Vulkan backend takes `gpu_device = 0`, which is the *first* Vulkan device — on a laptop that is the Intel iGPU, not the NVIDIA card. The machine then looks idle: `nvidia-smi` shows nothing and the CPU is barely used, because the work sits on the integrated graphics.

`Services/WhisperRuntime.cs` is what keeps that from happening. It looks for the CUDA runtime where it usually is (`CUDA_PATH`/`CUDA_HOME`, `/usr/local/cuda*`, the copies the local model runners ship — `/usr/local/lib/ollama/cuda_v*` — and the NVIDIA packages of pip) and **loads the libraries by their full path** before the first model is loaded. glibc resolves an already-loaded library by its SONAME, so Whisper.net's own probe then finds `libcudart.so.13` by name and picks the CUDA build.

- `WhisperRuntime.Prepare()` runs before `WhisperFactory.FromPath` — the runtime is picked when the first model is loaded, and it does not change afterwards. The transcript page calls it in `InitialiseAsync`, so the page knows what it will run on before a transcription is started.
- The version of the driver decides the version of the runtime: `cuDriverGetVersion` answers 13020 for CUDA 13.2, so the major is `driver / 1000`. The delegate has to carry the `out int` — `cuDriverGetVersion` *writes* the version into a pointer, and a delegate without the parameter makes the driver write to a random address. The heap is corrupted, and the crash shows up much later, inside `whisper_backend_init_gpu`.
- `WhisperRuntime.LoadedLibrary` is what Whisper.net picked (`RuntimeOptions.LoadedLibrary`), and the transcript page shows it in its status bar: 运行在 CUDA / 运行在 Vulkan. When the driver is installed but the CUDA runtime is not, it says so instead — the transcription is then many times slower and the user should know why.

**The runtime that is used is shown while the transcription runs.** The runtime is only known once a model has been loaded — that is when Whisper.net loads the native library and picks one. `WhisperRuntime.NoteLoadedLibrary` therefore raises `WhisperRuntime.RuntimeLoaded`, and `TranscriptViewModel` listens to it: the name of the runtime appears in the status bar and under the progress bar while the work runs, not only when it is over. The names are the ones of Whisper.net, written out for the user: `Cuda` → CUDA, `Cuda12` → CUDA 12, `Vulkan` → Vulkan, `CoreML` → CoreML, `OpenVino` → OpenVINO, `Cpu` → CPU and `CpuNoAvx` → CPU (No AVX) — the last one is told apart, because a machine without AVX is a good deal slower.

**The line under the progress bar says what the work that runs does.** The runtime belongs to the transcription, so it is shown while the audio is transcribed — and the interface of the translation is shown while the text is translated. The view model knows which of the two runs (`IsTranscribing`, and `IsTranslating` for the other), and the page binds the two lines to them. The name of the interface is the service of the settings and the model that does the work (翻译接口：DeepSeek · deepseek-flash); a custom service has no name of its own, so its address is used instead — that is what says which API the transcript goes to.


On a machine with an RTX 4070 (driver 595.99, CUDA 13.2) the difference is large: ten minutes of audio take **4.3 s** on the CUDA build and **28.9 s** on the Vulkan build of the integrated graphics.

### The translation settings

The 翻译 section of the settings page configures the API the transcript is translated with. It is the first bound part of the page: it has the `SettingsViewModel` of the page as its data context.

The settings are in this order, and in this order only: **翻译服务 → 接口地址 → 模型 → API Key → 目标语言 → 并发请求数**. There is no source language — the transcript is in the language it was spoken in, and the API decides that for itself.

- **翻译服务** picks a preset (`TranslationPresets`): `DeepSeek` or a custom OpenAI-compatible one. Picking one fills in the endpoint and the model it is known for; both can be changed afterwards. The defaults are `https://api.deepseek.com/chat/completions` and the model `deepseek-flash`.
- **接口地址**, **模型** and **API Key** are the request itself. The key is a `TextBox` with a `PasswordChar` (there is no `PasswordBox` in Avalonia 12) and is stored in `settings.json` as it is — in plain text, like everything else in that file.
- **目标语言** is the language the transcript is rendered in. The codes are in `TranslationLanguages`, in the order the picker shows them.
- **并发请求数** is how many requests to the API may be on their way at the same time. It is between 1 and 100, and it is 10 when nothing is chosen. The field is a `NumericUpDown`, so the number cannot be anything else, and the setting clamps it again when it is read — a file that was written by hand cannot push the app out of the range. Every translation reads the setting when it starts, so a change applies to the next translation and not to the one that is running.

**The settings are stored when the user leaves a field, not on every keystroke.** The three boxes apply their value on Enter and on `LostFocus`; the two pickers apply it when the selection changes. `SettingsService.SetTranslation` writes the five values into `settings.json` and does nothing when none of them changed. The 并发请求数 field is the exception: it applies its value as soon as it changes, because it cannot hold anything but a number.

**验证 asks the API whether the settings work, and shows the answer in a dialog.** `TranslationClient.CheckAsync` sends a chat completion request with the model, the key in the `Authorization` header and one short message, and reads the reply out of `choices[0].message.content`. The dialog opens right away with 验证中, and the outcome replaces it: the text of the model when it works, the reason when it does not — the status of the answer and the message the API put into its `error`. The button carries an `AsyncRelayCommand`, so it is disabled while the request runs — which is what should happen here.

Two things are worth knowing about the restore: the pickers are bound two-way to the index properties of the view model, and the page puts them back on the stored values with the `_syncing` flag up — otherwise the selection would be reported as a change of the selection, and the endpoint and the model of the service would be written over the ones of the user.

**The `NumericUpDown` reports its change before the binding has put it into the view model.** Its `ValueChanged` runs first, and the two-way binding follows — so a handler that reads `SettingsViewModel.TranslationConcurrency` there reads the *old* number and stores that one. The handler therefore takes the number from the event (`e.NewValue`) and not from the view model. The `_syncing` flag covers the restore: the page puts the field on the stored number with the flag up, and the change it causes is not stored again.

The transcript itself is **not** translated yet: the client speaks the protocol, and the request that carries the transcript comes with the transcription pipeline.

### The network settings

The 网络 section of the settings page says how the app reaches the internet. It is read in the code-behind, like the 常规 and 下载 sections.

- **Three ways out: 无代理, 系统代理, 自定义代理.** The picker is `ProxySelector`; the tags are the names of `ProxyMode`. The address and the port are only of use with the proxy of the user, so they are greyed out for the other two.
- **The custom proxy is `127.0.0.1:7890` by default.** The address is a `TextBox` (it applies its value on Enter and on `LostFocus`), the port a `NumericUpDown` between 1 and 65535 (it applies its value as soon as it changes). An empty address falls back to `127.0.0.1`, and a port that is out of range falls back to the nearest one that is allowed — `SettingsService.SetProxy` does both, so a file that was written by hand cannot push the app out of range.
- **Every request that goes out follows the proxy.** The setting is in `settings.json` next to the rest, and `App` — the composition root — puts it into `HttpClientProvider` when the app starts and whenever it changes. All six clients are built by `HttpClientProvider.Create`, so the feeds, the search, the cover images, the episode downloads, the model downloads and the translation API all go through it.

**The proxy is asked for every request, not once per client.** `HttpClientProvider` hands its handler a `ConfiguredProxy` — an `IWebProxy` that answers with the proxy that is configured *now*. The clients are built once, when the app starts, and the setting is read again for every request, so a change takes effect right away without a restart. The answer with the address itself means that the request goes out directly: that is what 无代理 does, and it is also what the proxy of the system answers when the system has no proxy for that address.

**The proxy of the system is the one of the platform.** On Windows that is the setting of the system, on Linux the `http_proxy` / `https_proxy` / `all_proxy` variables of the environment — .NET does not read the proxy settings of the desktop there, so a proxy that is only configured in the settings of GNOME is not picked up.

### The storage settings

The 存储 section of the settings page shows what the app has on the disk and cleans the downloaded audio away. It is bound: the numbers come from the `SettingsViewModel` of the page, and `StorageService` does the measuring and the deleting.

- **Three rows: 音频, 转写缓存, 总占用.** The audio is what the downloads take, the transcripts are the `.json` files next to the audio, and the total is the two together. The numbers are read again every time the page is shown (`SettingsViewModel.RefreshStorageAsync`), because a download may have run while the page was closed.
- **The numbers count the files the app knows.** `StorageService.Measure` walks the episodes of the subscriptions and looks at their `LocalPath` — the audio file and the `.json` next to it. Files that are on the disk but that the app no longer knows (the same episode downloaded under a second id, say) are not counted and are not cleaned: the download folder can be pointed at any folder, and only the files the app itself downloaded are ever deleted.
- **清理 asks before it deletes.** The button opens the dialog of the page (`SettingsDialog.CleanUpConfirm`), which says how many files are deleted and how much they weigh, and that the texts are kept. Nothing is deleted before the question is answered; 取消 leaves everything alone.
- **Only the audio is deleted.** The transcript lives in the file with the same name and a `.json` extension, and it is not touched. The episode keeps its `LocalPath` — the transcript is found through it (`TranscriptService.PathFor`) — and only the flag `IsDownloaded` is cleared. The transcript page therefore still lists the episode and still shows its text and its translation, but the episode cannot be transcribed again: `TranscriptViewModel.CanTranscribe` asks whether the audio file is still there.
- **The flags are stored.** The clean-up writes the subscriptions back, so the episodes are not downloaded any more after a restart.

### View models

`ViewModels/` uses `CommunityToolkit.Mvvm`:

- `ManageViewModel` — drives the whole Manage page: `Subscriptions` (all rows) and `Filtered` (rows passing the current search + filter), the search box, the four filter chips, selection state, the two overlay dialogs (`ManageDialog.Edit` / `.ConfirmRemove`), and every command. It also drives the iTunes search: `SearchTerm`, `SearchResults`, `SearchStatus` and the foldable search area (`IsAddPanelExpanded`).
- `PodcastSubscriptionViewModel` — one table row: cover image, status pill, download summary, relative "last updated" text, selection flag, and the row-level edit command (which delegates to the parent view model). A row carries no refresh command: a single podcast is refreshed from the subscriptions page, not from this table.
- `PodcastSearchResultViewModel` — one hit in the iTunes search result list: cover image, the "author · genre · episodes" meta line, the "already subscribed" state, and the add command (which delegates to the parent view model).
- `SubscriptionsViewModel` — drives the subscriptions page: `Podcasts` (all rows) and `FilteredPodcasts` (rows passing the search), `SelectedPodcast`, the episode list and the three filter chips, the download and playback commands, the per-podcast refresh (`RefreshPodcastAsync`), and the `AddSubscriptionRequested` event. It keeps the episode rows in a dictionary keyed by podcast id *and* episode id, so a rebuild of the list does not throw away a download that is running. It also owns the search: `HasSearch`, `ShowSearchSummary`, `HeaderTitle` and `HeaderMeta` describe what the header shows while a keyword is typed. `RefreshStatus` is what the refresh is doing — it is shown next to the subtitle of the page.
- `PodcastListItemViewModel` — one podcast in the left column: cover image, initial, episode count, relative "updated" text, the description, and the command that reads the feed of this one podcast again.
- `EpisodeListItemViewModel` — one episode row: title, the meta line (date, length, download state, size), the status pill, and the button that downloads the episode when it is not on disk yet, plays it when it is, and cancels the download while one is running. `ShowPodcastName` puts the name of the podcast in front of the meta line, which a search result needs when it comes from several podcasts. `Shownote` and `HasShownote` are the notes of the episode, and `Details` is the text of the tooltip of the title — the title, the notes, and the lines not too long.
- `PlayerViewModel` — drives the player bar: what is playing, the position, the transport commands. It wraps `AudioPlayerService` and marshals its updates onto the UI thread, because the player reports from a background thread. `CurrentEpisode` is the episode that is loaded — the transcript page shows its transcript, and `LoadEpisode` is how the episode picked in the transcript page reaches the bar. `CurrentPodcastId` is the podcast of that episode: it tells two podcasts apart when they carry the same file, which the transcript page needs to find the episode again.
- `TranscriptViewModel` — drives the transcript page: the two-level picker (`Podcasts` and `Episodes`, the episodes of the selected podcast), the segments of the selected one, the transcription and the translation of it, and the size of the text (`FontSize`, with `IncreaseFontSizeCommand` / `DecreaseFontSizeCommand`). It also watches the player: it marks the segment the playback is at (`CurrentSegment`) and raises `SegmentChanged`, so the panes of the page follow the speech. `AutoScroll` is the switch of that following, and `NotifyUserScroll` is what the page tells it when the user has scrolled the panes away from the playback.
- `TranscriptPodcastViewModel` — one podcast in the first picker of the transcript page: its name and the number of its episodes that are on disk.
- `TranscriptEpisodeViewModel` — one episode in the second picker: its title, the length, and whether it has a transcript.
- `TranscriptSegmentViewModel` — one line of the transcript: the place in the audio, the text, the translation, the size of the text (`FontSize`, `LineHeight`, `MetaFontSize`), and `IsCurrent` — true while the playback is in that line.
- `BatchViewModel` — drives the batch page: the episodes of every podcast (`Episodes`), the ones that pass the search and the filter (`Filtered`), the ones that are picked, and the work that is done on them. `BatchEpisodeViewModel` is one row: the state of the episode, the stage of the work and its progress.
- `HistoryViewModel` — drives the history page: the time that was heard this week, this month, this year and in all, what was transcribed and translated, what was downloaded, and the chart of the listening time (the bars of the chart are `HistoryBarViewModel`).
- `SettingsViewModel` — drives the translation, the speech-to-text and the storage sections of the settings page: the six settings of the translation, the validation, the model of the transcription, the download of that model, the numbers of the storage section and the clean-up of the downloaded audio — and the dialogs with their outcomes. The other sections of the page are still read in the code-behind.
- `RelativeTime` — turns a timestamp into a localised "2 weeks ago".

Views get their view model from the `App` singleton: `ManagePage` reads `(App.Current as App)?.ManageViewModel` in its constructor and calls `_viewModel.InitialiseAsync()` from `OnAttachedToVisualTree` (loading is idempotent, so returning to the page does not refetch). `SubscriptionsPage` does the same with `SubscriptionsViewModel`, `SettingsPage` with `SettingsViewModel` (its `Initialise` puts the pickers on the stored settings — the settings are read after `SettingsService.Initialise()`, so the view model cannot read them in the constructor of the app), `TranscriptPage` with `TranscriptViewModel` (its `InitialiseAsync` reads the list of the downloaded episodes every time the page is shown).

### Views

`Views/` holds one `.axaml` + `.axaml.cs` pair per screen, all `UserControl`s in namespace `tinypod.Views`:

| Page | Purpose |
|---|---|
| `SubscriptionsPage` | Master-detail: podcast column (left) + episode list (right), with the per-podcast refresh, download and playback |
| `ManagePage` | Subscription table: search-and-add by keyword, categories, batch actions, per-podcast status |
| `HistoryPage` | The statistics of the subscriptions: the time that was listened to, what was transcribed and translated, what was downloaded, and the chart of the listening time |
| `BatchPage` | The batch page: the episodes of every podcast, the ones that are picked, and the download, the transcription and the translation that are done on them |
| `SettingsPage` | Left category nav + stacked form sections: 常规 / 下载 / 语音转写 / 翻译 / 存储 / 关于 |
| `TranscriptPage` | The differentiator: the picker of the downloaded episodes and the original/translation panes with their timestamps |

`TranscriptPage` raises a `BackRequested` event; `MainWindow` subscribes and returns to the subscriptions page. `SubscriptionsPage` raises an `AddSubscriptionRequested` event; `MainWindow` subscribes and shows the Manage page — the "添加订阅" button does not add anything itself.

### The batch page

The batch page does the work on many episodes at once: the audio is downloaded when it is not on the disk, the transcript is written, and the transcript is translated. It is bound to the `BatchViewModel` of the page.

- **The episodes of every podcast are in one list.** A search box and five chips (全部 / 已下载 / 未下载 / 已转写 / 未转写) narrow it down; the rows carry a checkbox, the podcast, the length, the state and the progress.
- **The state of a row follows the files on the disk.** Whether an episode is transcribed and whether it is translated is read from the file in the media folder (`TranscriptService.Read`), not from the flags in the subscriptions: a transcript that was removed by hand is gone, even when the subscriptions still say that it is there. The row reads the file when it is built and when it is reloaded, so the file is not read again for every update of the row.
- **The list is sorted by the date of the episode, newest first.** The list is not grouped by podcast: the episodes of every podcast stand next to each other, ordered by the date they were published, so the ones that were published last are at the top. An episode without a date goes to the end.
- **The page opens with 已下载.** That is the chip that is checked when the page is shown: the episodes whose audio is on the disk are the ones a batch can be run on right away. Turning the chip off puts the filter back to 全部, and the 全部 chip cannot be turned off — it is put back into its checked state (the rule the other pages follow).
- **The work runs one episode after the other.** The transcription takes the whole processor, so two of them at once would only make both slower. An episode that fails does not stop the ones after it: the failure is shown in the row and the batch goes on.
- **The audio is downloaded first when it is not on the disk.** The row shows 下载中 with the share of the file, and the transcription follows.
- **An episode that is not transcribed cannot be translated.** The batch skips those and says how many it skipped; the button in the row offers the transcription first and the translation afterwards.
- **The button in the row does the work of that episode alone** — the same pipeline, with only that one episode in it.

### The history page

The history page is the statistics of the subscriptions: the time that was listened to, what was transcribed and translated, what was downloaded, and the chart of the listening time. It is bound to the `HistoryViewModel` of the page.

- **The time that was heard is counted while the playback runs.** The player is stopped when it is paused, so the time between the start and the stop of the playback is what was heard (`PlayerViewModel.CountListening`). The time is written into the history every minute and when the app goes, so a crash does not lose more than that.
- **One record is one episode and one day.** `HistoryService.Record` adds the time to the record of today, so an episode that is listened to over several days has a record for each of them. The records live in `history.json` next to the subscriptions, and the oldest ones fall off the end when there are more than 5000 of them.
- **The chart is drawn by hand.** The bars are `Border`s in a `UniformGrid` — the Fluent progress bar does not keep the width of its track, so it cannot be used here. The four sizes of a bar are 按天 (30 days), 按周 (27 weeks), 按月 (36 months) and 按年 (12 years); the week starts on Monday. A day in which nothing was heard is a hairline, a day in which something was heard is a bar.
- **What was transcribed and translated is read from the subscriptions.** The flags of the episodes (`IsTranscribed`, `IsTranslated`, `IsDownloaded`) are stored with them, so the numbers are the state of the episodes and not a count of the tasks.
- **The room the downloads take is measured.** The length the feed publishes is not the length of the file, so the files on the disk are measured (`FileInfo.Length`).

### The transcript page

The transcript page shows the transcript of an episode and its translation. It is bound to the `TranscriptViewModel` of the page.

- **The picker is two-level.** The first combo box lists the podcasts that own at least one episode on disk (with the number of them), the second one the episodes of that podcast. Only a downloaded episode can be transcribed, so the episodes listed are the ones on disk and nothing else. The episode that is playing is picked when the 转写与译文 button of the player bar is pressed — the button is disabled when no episode is loaded (`PlayerViewModel.HasEpisode`).
- **The picker follows the player, but the player does not follow the picker back.** The page shows the episode that plays: when the player loads another episode, the picker moves to it (`FollowPlayer`). It does *not* work the other way round — a choice of the user in the picker is never overruled. That matters because the second combo box clears itself while its list is rebuilt (the two-way binding writes the empty selection back), and that is not a choice of the user. If the page followed the player there, picking a podcast would put the old podcast straight back: `ApplyPendingEpisode` moves the picker to the podcast that owns the episode of the player, and the episode list of the new podcast would never be shown.
- **The page follows the player; only a pick of the user leads it.** The two are not the same thing: the page changes its selection on its own in three places — it follows the player (`FollowPlayer`), it puts the episode that was asked for into the picker (`ApplyPendingEpisode`) and it rebuilds its lists when the page is shown (`RebuildPodcasts` / `RebuildEpisodes`). In all three the player is left alone: `Syncing` puts the flag `_syncingSelection` up around the change, and `OnSelectedEpisodeChanged` only hands the episode to the player when the flag is down. The flag is inherited by the rebuilds that follow from the change, so a list that is rebuilt because of it does not take the playback either. Without this, opening the page would take the episode that plays away from the player: `PlayerViewModel.LoadEpisode` stops the playback of the episode that is loaded when it is handed another one.
- **The episode of the player wins over the one that was shown before.** When the lists are built, the podcast and the episode that are wanted come first: the episode that was asked for (`_pendingEpisode`), then the one that plays (`PlayerViewModel.CurrentEpisode`), then the one that was shown before, and only then the first one of the list. The wanted episode is looked up by the file of the episode, and the podcast of the player (`PlayerViewModel.CurrentPodcastId`) tells two podcasts apart when they carry the same file.
- **The episode that is picked is the one the player bar plays.** A pick of the user in the picker hands the episode to the player (`PlayerViewModel.LoadEpisode`), so the play button of the bar plays the episode that is shown in the transcript. The bar and the sound therefore always belong to the same episode. The episode that is loaded already keeps playing — the 转写与译文 button of the bar does not interrupt the playback. Picking a *different* episode stops the playback of the old one: the bar would otherwise show one episode while another one is heard.
- **The episode that is asked for is remembered until the list can hold it.** The 转写与译文 button asks for the episode that plays before the page is shown, and the list of the episodes is built a moment later (`InitialiseAsync`, when the page is attached). `ApplyPendingEpisode` therefore keeps `_pendingEpisode` until the episode is really in the list — it is not dropped when the list is still empty.
- **转写 turns the audio into text.** The file is converted into the 16 kHz mono WAV that Whisper.net reads (ffmpeg, see `AudioConverter`), and the model writes the segments with their timestamps. The work runs on the thread pool: Whisper.net does its work on the thread it is called from, and that takes minutes.
- **The rows are read again after the translation.** The translator puts the translation into the *model* of a segment, so the setter of the row sees the value that is already there and tells nobody about it — the pane keeps showing the empty translation until the page is shown again. `TranscriptSegmentViewModel.Refresh` reads the text and the translation out of the model again and raises the change.
- **翻译 sends the segments to the API.** They go in batches of fifteen, numbered, and the answer is read back by the number. An answer with a different number of lines is refused instead of being put on the wrong segments.
- **A batch the model cannot answer is cut in half and the halves are sent.** `deepseek-flash` is a *reasoning* model: it spends tokens on thinking before it answers, and those tokens come out of the same budget (`max_tokens`, 4096). When the thinking uses the whole budget, the answer comes back **empty** — `content` is `""` and `finish_reason` is `length` — and the old code reported that as "The API answered without a message". The translator now cuts such a batch in half and sends the halves, one after the other, until it fits; a single line that does not fit is reported as it is ("The answer was cut short: the model ran out of room."). An answer with too few lines is cut up the same way. The halves are sent one after the other, so the number of requests on their way does not grow.
- **The batches travel in parallel — as many as the settings allow.** The batches do not depend on each other, so `TranscriptTranslator.TranslateAsync` hands them to a pool of workers instead of waiting for one answer before sending the next. The size of the pool is `SettingsService.TranslationConcurrency` (1 to 100, 10 by default), read when the translation starts. It is also the number of requests the app has on its way to the API in total, because the transcript of one episode is the only thing that is translated at a time — the batch page works through the episodes one after the other. Every batch has its own lines, so no two workers write to the same one.
- **A failed batch stops the ones that are still on their way, and the failure is what is reported.** The workers share a token that is cancelled when the first batch fails; the requests that are on their way are aborted with it. The cancellation is *not* what the caller sees — the original failure is raised, so a rate limit is reported as a rate limit and not as "cancelled".

**A rate limit is waited out, not given up on.** `TranslationClient.CompleteAsync` tries a request up to five times (`MaxAttempts`). A status that comes again when the request is repeated — 429, 408, 500, 502, 503, 504 — and a broken connection are waited out and tried again; a status that means the request itself is wrong (400 and the like) is not tried again. The wait is the `Retry-After` of the answer when the service sends one, and otherwise it grows twice as long every time (2 s, 4 s, 8 s, 16 s), with a spread of half of it so the fifty requests that are on their way do not come back in one wave. A wait of zero in the header means the request is made again right away. The work being cancelled is never retried: the caller cancels the token, and the client sees it and stops.
- **The transcript lives next to the audio.** The file is the audio file with a `.json` extension, so it is found again after a restart and the subscriptions file stays small. The translation is written into the same file, so the next playback reads both the text and the translation back from disk. There is no database in this project: the JSON file *is* the store.
- **The page follows the settings.** The target language, the language of the audio, the translation service and the speech model are settings, and they can be changed on the settings page while the transcript page is open. The texts that show them — the column headings, the header line and the status bar — are computed properties, so they have to be told that the setting changed: `TranscriptViewModel` listens to `SettingsService.Changed` and raises `PropertyChanged` for them (`NotifySettings`). Without that they keep the value they had when the page was built.

The panes are shown one at a time or side by side; the segmented control in the toolbar picks which, and the page sets the columns of the grid behind it. Both panes have their own scroll bar, so the user can scroll them by hand.

**The panes follow the playback, and the current line is marked.** `TranscriptViewModel` watches the player: on every change of the position it finds the segment the position falls into (`SegmentAt`), marks that row with `IsCurrent` (the row carries `Classes.selected="{Binding IsCurrent}"`) and raises `SegmentChanged`. The page scrolls both panes to that segment, so the text moves on with the speech. The 跟随播放滚动 checkbox turns the following off; the current line stays marked either way.

**The checkbox is the truth about the following.** It is bound two-way to `TranscriptViewModel.AutoScroll`, and the view model only asks the page to scroll the panes while the follow is on. A scroll of the user therefore does not stop the following behind the back of the checkbox — the checkbox is put off with it, and ticking it again gives the panes back to the playback.

- A scroll of the user that leaves a pane away from the end takes the pane over: the page tells the view model (`NotifyUserScroll`), and the view model puts the follow off (`AutoScroll = false`). The checkbox is unchecked with it, and the panes stay where the user put them while the playback moves on.
- Ticking the checkbox again puts the follow on: the page undoes the takeover of the user and jumps the panes onto the line of the playback (`TranscriptPage.OnAutoScrollChanged`).
- Scrolling the panes back to the end hands them to the playback again — but only when the *scroll* turned the follow off. A follow that the user put off with the checkbox itself stays off (`_scrollTurnedFollowOff`).

Things about the following:

- **The line is put a fifth down the pane**, not at the top edge and not in the middle: the lines around it stay in sight, and the text moves with the speech instead of jumping. The offset is computed from the place of the row in the content (`TranslatePoint` into the `ScrollViewer` plus its offset).
- **The two panes are put on the same line.** The pane with the original decides where the line stands; the pane with the translation is then scrolled to the *same height*, so the two lines of the segment that is being spoken stand side by side. The rows of the two panes have different heights (the English sentence and its Chinese translation do not wrap the same way), so scrolling each pane to its own fifth would put the two lines apart — the translation would drift further and further away from the original as the text goes on.
- **`SegmentAt` returns the last segment that had begun**, not the one that contains the position. A pause between two segments therefore keeps the line that was being spoken marked, instead of dropping the mark for a moment.
- **The page scrolls once it has a height.** The panes have no viewport until the page is laid out, so the first scroll waits for `LayoutUpdated` — otherwise the page would open at the top of the transcript even when the playback is already in the middle of it.
- **A scroll of the user takes the pane over.** The pane is then left where the user put it, until it is scrolled back to the end, which hands it to the playback again. The `ScrollChanged` event also fires when the *content* changes (a transcript is loaded, the extent grows) — and then the pane is moved as well, because the layout puts it back at the top while there is nothing to scroll. An event that carries a change of the **extent** while the pane stands at the top is therefore not a scroll of the user: the layout moved the pane, not the user. Without that rule the page takes the pane over when it is shown again, and the playback does not move it any more — switching to another page and back a second time makes it work, because by then the offset does not move any more.
- **The scroll of the page is not a scroll of the user.** The page remembers the offset it put the pane at, and a scroll that lands somewhere else was made by the user. The offset is remembered *before* the pane is moved (the event of the scroll may come right away), and the page sets a flag while it moves a pane itself (`_pageScroll`) — otherwise the scroll of the playback would look like a scroll of the user, and the follow would be put off by the playback itself.

**The pickers are put off while the work runs.** The podcast and the episode of the header are bound to `IsEnabled="{Binding !IsBusy}"`: the transcript is written for one episode, and a picker that changed in the middle of it would point at another one.


**The size of the text is a setting of the app.** The toolbar carries an `A−` / `A+` pair with the size in between; the size is stored in `settings.json` (`SettingsService.TranscriptFontSize`, 11 to 28, 13 by default) and read back when the page is shown. The rows carry the size themselves (`TranscriptSegmentViewModel.FontSize`), because the size cannot be inherited into the text: the implicit `TextBlock` style sets a `FontSize` of its own, and a style setter beats an inherited value. The line height grows with it (`FontSize * 1.6`), so the text does not overlap when it gets bigger. Changing the size moves the lines, so the page scrolls back onto the line of the playback once the new size is measured.

**The body of the page has to have a height of its own.** The root grid of the page gives the row of the panes a `*`, not an `Auto`: with an `Auto` the scroll viewer is as tall as its content, it has nothing to scroll, and the panes stay at the top of the transcript no matter what the playback does.

`ManagePage` is fully data-bound (`x:DataType="vm:ManageViewModel"`, with a `DataTemplate x:DataType="vm:PodcastSubscriptionViewModel"` for each table row and one for `vm:PodcastSearchResultViewModel` for each iTunes search hit). The search area folds away as a whole: the card header toggles `IsAddPanelExpanded` (collapsed by default, so the subscription table owns the screen) and the result list inside it stays open — there is no separate toggle for the list. A search opens the area by itself; the status line moves into the card header while the area is folded, so the outcome stays visible either way.

`SubscriptionsPage` is data-bound the same way (`x:DataType="vm:SubscriptionsViewModel"`, one `DataTemplate` per podcast row and one per episode row). The podcast rows are picked with `PointerPressed` in the page's code-behind — an `ItemsControl` has no `SelectedItem` — and the selected row is highlighted with `Classes.selected="{Binding IsSelected}"`. The button in an episode row shows the download icon while the episode is not on disk, the play icon when it is, and the cross while the download runs; all three are `PathIcon`s with an `IsVisible` binding, because a `PathIcon.Data` cannot be bound to a resource per state.

**A single podcast is refreshed from the subscriptions page.** Every row of the podcast column carries a small icon button (`IconRefresh`) that reads the feed of that one podcast again; it is disabled while the feed is being read. The row's `RefreshCommand` calls `SubscriptionsViewModel.RefreshPodcastAsync`, which re-reads the feed, reloads the row, saves the subscription and rebuilds the episode list. The subscription table of the Manage page has no such button — refreshing one podcast is done here, next to the episodes it belongs to. The Manage page keeps its two page-level refreshes (刷新全部 in the header, 批量刷新 for the selected rows); they are bulk operations, not the refresh of one podcast.

**What the refresh is doing is said next to the subtitle of the page.** Both refreshes — 刷新全部 and the one of a single podcast — put a pill to the right of the subtitle: while a feed is being read it names the podcast and how many podcasts are still waiting (正在更新The Daily，剩余5个播客待更新), and when the refresh is over it says 更新完成. The state is kept in the view model (`_refreshingPodcast`, `_refreshingRemaining`, `_refreshDone`) and the text is computed from it, so a change of the language rebuilds the message (`OnLanguageChanged` → `NotifyRefreshStatus`). `RefreshAllAsync` walks the podcasts one after the other and counts the ones that are still waiting; the refresh of a single podcast waits for none, so it says 剩余0. The pill is the one of the page: `Border.pill` with `.accent` while a feed is being read and `.success` when the refresh is done.

**The notes of an episode are shown when the pointer rests on it.** The title of the row carries a tooltip with the notes: the title of the episode and the notes of the feed, laid out as text that is easy to read — the markup is gone, the paragraphs are kept and the items of a list become bullets. The tooltip sits on the title and not on the row, because the row carries the buttons and a tooltip that covers the pointer cancels the click it explains. `ToolTip.ServiceEnabled` is bound to `HasShownote`, so an episode without notes shows nothing at all.

**The tip of the tooltip is a text, not a template.** The tooltip is shown in a window of its own, and the data context of that window is the one of the window — the `App`, not the row. A `DataTemplate` is therefore built with the wrong data, does not match, and Avalonia falls back to showing the template itself as text: the tooltip then reads "Avalonia.Markup.Xaml.Templates.DataTemplate" instead of the notes. A text is bound on the control that carries the tooltip, so it is put together where the row is the data context. The lines of it are broken by `FeedText.Wrap` (60 columns, a wide character counts as two), because a tooltip does not wrap its text by itself.

**The notes are kept in a file of their own.** `ShownoteService` reads them out of the feed (`<description>`, `<itunes:summary>` or `<content:encoded>`) and keeps them in `shownotes.json` next to the subscriptions, cut off at 600 characters. They are *not* part of the subscriptions file: that file is written every time a download finishes, and the notes of every episode of every podcast would make it twice as big. `PodcastEpisode.Shownote` carries them in the app (`[JsonIgnore]`, so the store leaves them alone) and `SubscriptionService.ApplyShownotes` puts them back into the episodes when the subscriptions are read. The notes of a podcast that is unsubscribed are forgotten with it.

**The rows of the episode list are cached by podcast *and* episode.** `SubscriptionsViewModel._episodeRows` is keyed by `<podcast id>:<episode id>`, and the rows of the other podcasts are kept when the selection changes. A row holds the state of the download that is running (the progress, the error), so a new row would lose it — and the download itself would keep running, without the user seeing it.

**The search box of the subscriptions page searches podcasts *and* episodes.** The keyword filters both columns at once:

- The **podcast column** keeps a podcast when its own name carries the keyword, and also when one of its episodes does — otherwise the episode that was found would belong to a podcast the user cannot see.
- The **episode column** lists every episode whose title carries the keyword, from every podcast that has one, newest first. Each row names its podcast (`ShowPodcastName`), because the header no longer names a single one. The chips (全部 / 未播放 / 已下载) still apply.
- The **header** shows the summary of the search (「the」的搜索结果 · 50 个单集 · 来自 2 个播客) instead of the cover and the name of a podcast. `ShowSearchSummary` is true while no podcast is picked.
- **Picking a podcast in the left column narrows the result down to it.** A podcast whose *own name* carries the keyword then shows all of its episodes — the keyword named the podcast, not one of its episodes. Typing again drops the narrowing and lists the matches of every podcast again.
- Only the *title* of an episode is searched. The name of a podcast belongs to the podcast: a search for it lists that podcast on the left, not every one of its episodes.

**A filter chip is turned off by going back to "all".** The chips are `ToggleButton`s bound two-way to `IsFilterAll` / `IsFilterUnplayed` / `IsFilterDownloaded` (and to the four of the Manage page). A setter that ignored `false` would leave the filter applied while the chip looks off, so turning a chip off puts the filter back to `All`, and the "all" chip puts itself back into its checked state (`OnPropertyChanged` on itself).

`SettingsPage` is still mostly hard-coded markup, but five of its controls work: 常规 → 界面主题 (`ThemeSelector`), 常规 → 界面语言 (`LanguageSelector`), 下载 → 下载目录 (`DownloadDirectoryBox`), 语音转写 → 模型文件目录 (`ModelFolderBox`) and 网络 → 代理 (`ProxySelector`, `ProxyHostBox`, `ProxyPortBox`). All five are read in the code-behind, not bound. The 翻译, the 语音转写 and the 存储 sections are bound: they have the `SettingsViewModel` of the page as their data context, and they are where the translation is configured and checked, where the Whisper model is downloaded, and where the downloaded audio is cleaned away (see *The storage settings*).

**The category nav of the settings page is a group, and it scrolls the form to the section that is picked.** The seven buttons of the left column carry a `Tag` naming their section (`general`, `network`, `downloads`, `transcription`, `translation`, `storage`, `about`) and each card of the form carries a name. Picking one marks it — the other six are put back — and scrolls the form to the card of that section.

Three things about the scroll:

- **The offset is the position of the card inside the content, not inside the viewport.** `card.TranslatePoint(new Point(0, 0), SettingsContent)` gives it: the card lies in the `StackPanel` that is the content of the `ScrollViewer`, and the transform between them is the layout offset of the card. The transform of the scroll viewer itself (the offset it applies) is above the content and therefore not part of it.
- **The offset is clamped to what the content allows.** `Extent.Height - Viewport.Height` is the largest offset there is, so the last card cannot reach the top of the viewport — there is more content below it than fits on the screen.
- **A `ToggleButton` turns itself off before its `Click` handler runs.** The handler therefore puts every button of the nav back where it belongs; without that, a second category would stay marked.

**The folders are shown as the user would type them.** `SettingsService.DisplayPath` replaces the home folder with `~`, and `SettingsService.Expand` turns it back into the full path when the value is stored. The 浏览 button opens Avalonia's folder picker (`IStorageProvider.OpenFolderPickerAsync`, and `TryGetLocalPath` on the item it returns); the boxes apply their value when Enter is pressed. Changing the download folder only affects later downloads — every episode keeps the path it was downloaded to.

**The default folders follow the platform.** Both are built from `SpecialFolder.LocalApplicationData`, so the download folder is `~/.local/share/tinypod/media` and the model folder `~/.local/share/tinypod/models` on Linux, and the matching `%LOCALAPPDATA%\tinypod\…` on Windows.

**A `ComboBox` that reads a setting must ignore the selection the XAML makes.** `SelectedIndex="0"` picks the first entry as soon as the items are added, and that is reported as a change of the selection — so a handler that applies the setting would undo whatever was restored at startup (the theme picker would put the app back to "follow system"). `SettingsPage` sets a flag while it puts the pickers on the settings that are in use, and the handlers do nothing while the flag is up.

The remaining pages are still hard-coded markup.

**The seek bar of the player bar is dragged, not only clicked.** `MainWindow` handles `PointerPressed`, `PointerMoved` and `PointerReleased` on the track and captures the pointer while it is down. During the drag the bar follows the pointer: `PlayerViewModel.BeginScrub` / `UpdateScrub` put the position the pointer is over into `DisplayPosition`, which is what the fill and the time text are built from. `EndScrub` lets the player jump to that position.

**Never put a `ToolTip` on a control the user has to click.** Avalonia anchors a tooltip to the pointer, so the tooltip window lands under the cursor; the owner then loses `:pointerover`, the tooltip closes, it reopens, and the button visibly jitters — and the click is cancelled, because the pointer is no longer over the button when it is released. The fold toggle and the select-all checkbox therefore carry an `AutomationProperties.Name` instead of a tooltip. A tooltip on a control that is only read (the podcast description in the header of the subscriptions page) is fine — there is no click to lose.

### Localisation

Avalonia 12 has no built-in i18n, so the app implements its own:

- `Locales/zh-CN.axaml` and `Locales/en-US.axaml` — `ResourceDictionary` files of `<x:String x:Key="L.…">` entries (263 keys). Both files must contain the **same key set**; a missing key renders as the raw key.
- `Services/LocalizationService.cs` — owns the active language. `Apply(language)` removes the previous locale `ResourceInclude` from `Application.Resources.MergedDictionaries`, adds the new one, then calls `NotifyHostedResourcesChanged` so every `DynamicResource` re-resolves. `SetLanguage(language)` is the no-op-if-unchanged variant. `Translate(key)` / `Format(key, args)` resolve a key against the active dictionary for view models, which cannot use `DynamicResource` for values derived from state.
- `Services/AppLanguage.cs` — the enum; each value needs a matching `Locales/<code>.axaml`.
- The 界面语言 dropdown in `SettingsPage` (`Name="LanguageSelector"`) drives the switch; each `ComboBoxItem` carries a `Tag` naming its `AppLanguage`, parsed in `OnLanguageChanged`.

**All user-visible UI text must go through `{DynamicResource L.…}`** — never a literal in a view. The only Chinese literals left in the views are sample content (podcast and episode names, transcript body) and the `日本語` language name, which are intentionally not translated. Strings that mix a label with a value (e.g. `时长 45:12`) are split into a localised label plus literal value `TextBlock`s rather than baked into one key.

Avalonia parses `.axaml` as XML, so a raw `&` is invalid, but its `x:String` values do **not** decode XML entities — `&amp;` renders literally. `&`, `<` and `>` therefore cannot appear in a locale value; reword the translation instead (e.g. "Transcripts", not "Transcript & translate").

English has no plural markers, so singular forms need their own keys (`L.Time.OneWeekAgo`, `L.Manage.RemoveMessageOne`) rather than reusing the plural string with a count of 1.

Key naming is `L.<Area>.<Name>` (`L.Nav.*`, `L.Subs.*`, `L.Manage.*`, `L.History.*`, `L.Settings.*`, `L.Common.*`, `L.Status.*`, `L.Time.*`, `L.Transcript.*`, `L.Storage.*`, `L.About.*`, `L.Language.*`).

Adding a language: create `Locales/<code>.axaml` with the full key set, add an `AppLanguage` value, map it in `LocalizationService.FileName`, and add a `ComboBoxItem` with the matching `Tag`.

Language is not persisted yet — it resets to 简体中文 on restart. The theme and the download folder are: `SettingsService` keeps them in `settings.json` (`%APPDATA%\tinypod\settings.json`, `~/.config/tinypod/settings.json` on Linux) and applies them in `App.Initialize()`.

### Styles

Two files, loaded differently on purpose:

- `Styles/Theme.axaml` — a `ResourceDictionary` merged into `Application.Resources`. Holds the light/dark palette (via `ResourceDictionary.ThemeDictionaries`) and the vector icon geometries (`IconPlay`, `IconPlus`, `IconDownload`, …) referenced with `{StaticResource}`. Also holds the `AppSwitch` control theme.
- `Styles/Common.axaml` — a `Styles` file included with `StyleInclude` into `Application.Styles`. Holds the typography and control styles (`.pageTitle`, `.itemTitle`, `.meta`, `.pill`, `.nav`, `.chip`, `.row`, …).

Colours are always referenced as `{DynamicResource …}` so both themes work; never hard-code a hex value in a view.

Conventions: both `x:Class` and the C# namespace use the lowercase `tinypod` root namespace (matching the assembly name); views under `Views/` use `tinypod.Views`. The Avalonia XAML namespace is `https://github.com/avaloniaui` — v12 kept the GitHub URI, so existing markup stays valid. The window sets `FontFamily="Inter, Microsoft YaHei UI, PingFang SC, Noto Sans CJK SC, WenQuanYi Zen Hei, DejaVu Sans"` so Latin text uses Inter and CJK falls back per platform.

## Avalonia v12 specifics

Verified against 12.1.4 — these cost real debugging time, so check here before assuming v11 behaviour:

- **Developer Tools**: `AvaloniaUI.DiagnosticsSupport` 2.2.3 supplies `Avalonia.DeveloperToolsExtensions.WithDeveloperTools(AppBuilder)` and `AttachDeveloperTools(Application)`. Both live in the plain `Avalonia` namespace, which is why `Program.cs` needs no extra `using`. `Program.cs` calls `WithDeveloperTools()`; the app-side bridge `AttachDeveloperTools()` is **not** yet wired into `App.Initialize()`, and without it the F12 shortcut will not connect to the DevTools process.
- The package reference is excluded outside Debug (`IncludeAssets=None`, `PrivateAssets=All`), so any use of its APIs must stay behind `#if DEBUG`.
- Never add the legacy `Avalonia.Diagnostics` package: the DiagnosticsSupport MSBuild targets raise a hard build error when it is referenced alongside, because it is incompatible with Avalonia v12.
- Debug builds get `MetricsSupport=true` and `Avalonia.Diagnostics.Diagnostic.IsEnabled=True` injected automatically by the package's MSBuild props.
- **No `PasswordBox`** control exists in Avalonia 12 — use `TextBox` with `PasswordChar` (and `RevealPassword`) for the API-key field.
- **`ToggleSwitch` mandates a template part** (`PART_MovingKnobs`) and its Fluent knob cannot be recoloured to match the accent. The settings switches therefore use a `ToggleButton` with the custom `AppSwitch` theme instead — `ToggleButton` has no required template parts.
- **Fluent `Slider` and `ProgressBar` ignore `MaxWidth`** — their templates size the track independently, so the track overflows its column and collides with neighbouring content. The player-bar seek bar and the history progress bars are hand-rolled from `Border`s instead.
- **Transforms need units**: `Rotate(45)` throws at startup; it must be `Rotate(45deg)`.
- **The Fluent theme scales a pressed button.** Its `Button` theme sets `RenderTransform` to `scale(0.98)` on `:pressed` and animates the change with a 75 ms `TransformOperationsTransition`. On a small button that is a subtle nudge; on a full-width one (the Manage page's fold bar) the bar visibly pulls in from both ends. `Styles/Common.axaml` pins `RenderTransform` to `none` for `Button:pressed` — the value then never changes, so the transition never fires and the button cannot move.
- **`TextBox.Watermark` is obsolete** — use `PlaceholderText`. `ComboBox` has `PlaceholderText` only, never `Watermark`.
- **A `ToolTip` on a clickable control cancels the click.** `ToolTip.Placement` defaults to `PlacementMode.Pointer`, so the tooltip window is placed under the cursor. The owner loses `:pointerover`, the tooltip closes and reopens — the control visibly jitters — and because the pointer is no longer over the control when the button is released, the `Click` never fires. `ToolTip.Placement="Top"` moves the popup above the control, but the safe fix is to leave the tooltip off and use `AutomationProperties.Name` instead.
- **XML comments cannot contain `--`**; use `====` for section separators inside `.axaml` files.
- Descendant selectors such as `Slider Thumb` do not match elements inside a control template — template-scoped elements are reached via `/template/`, and only through the theme's own part names.
- **Compiled bindings are the default.** A bound view must declare `x:DataType` (and its `DataTemplate`s their own), otherwise the binding silently fails to resolve.
- **There is no `ICollectionView` in Avalonia 12.** `ItemsControl.ItemsSource` cannot be filtered or sorted through a view — filter manually into an `ObservableCollection` and rebuild it when the criteria change.
- **A `[RelayCommand]` method bound in XAML must not take a `CancellationToken`.** Avalonia passes `null` as the `CommandParameter`, and the generated wrapper tries to unbox it. Keep the token in a private field instead. A command that *does* need a row (e.g. `Edit(PodcastSubscriptionViewModel? row)`) is fine — that is the `CommandParameter`.
- **An `AsyncRelayCommand` disables its button while it is running.** Concurrent executions are disallowed by default, so `CanExecute` is `false` while an execution is pending, and Avalonia disables the button that is bound to it — the click is swallowed before it reaches the command. A command that has to stay clickable while it is busy (the cancel button of a download, for example) must be a *different* command, or the busy one must allow concurrent executions (`[RelayCommand(AllowConcurrentExecutions = true)]`).
- `ResourceInclude` has no parameterless constructor: `new ResourceInclude(uri) { Source = uri }`.
- `Application.NotifyHostedResourcesChanged` is not public — call it through `((IResourceHost)app)`.

