# TidyMemo

**Organize, understand, transform, and revisit your photo and video memories — locally.**

TidyMemo is a free, open-source desktop application for maintaining personal
photo and video collections. It renames and arranges photos from their dates and
metadata, processes videos in batches, and turns a sequence of images into an
MP4 slideshow. Files stay on your computer: no account, no advertising, no cloud
upload, no hosted media library.

TidyMemo runs on Windows, macOS, and Linux and is licensed under the MIT License.

## Features

### Photo renaming and organization

- Add one or several folders and optionally scan their subfolders.
- Rename JPEG, PNG, GIF, BMP, TIFF, HEIC, and HEIF images.
- Base names on the photo-taken EXIF date, file creation date, or modification
  date, with automatic fallback to the creation date when the capture date is
  unavailable.
- Choose built-in date and date-time patterns, enter a custom date format, or
  compose a name from any metadata fields found in the selected images.
- Preview source name, destination name, and destination folder before changing
  anything.
- Automatically disambiguate duplicate names with a numeric suffix; existing
  files are never overwritten.
- Optionally arrange images in a generated folder hierarchy such as
  `%year%/%month%`, using date tokens and image metadata tokens.

Useful custom tokens include `%datetaken%`, `%datecreated%`,
`%datemodified%`, `%year%`, `%month%`, and `%monthname%`. A date token
can include a format after a comma, for example
`%datetaken,YYYY-MM-DD_HHMMSS%`.

### EXIF Explorer

Browse the metadata of the current image collection, and list and insert the
additional naming tokens it exposes directly into the rename pattern.

### Video toolkit

Add individual files or entire folders, optionally including subfolders.
TidyMemo recognizes MP4, MOV, AVI, MKV, WMV, FLV, M4V, and WebM inputs and
offers five operations:

- **Compress** with ready-made quality/size presets, per-file preset selection,
  optional H.264 or H.265 encoding, or advanced CRF and encoder-speed controls.
- **Speed up** a video by 1.25x, 1.5x, 2x, 3x, or 4x while keeping audio in
  sync.
- **Convert** to MP4, MKV, MOV, WebM, or AVI.
- **Export GIF** with a selectable width and frame rate.
- **Speed up and export GIF** in one operation.

Jobs run sequentially and report state, output size, and space reduction.
Processing can be cancelled. Originals remain untouched: results are written to
a configurable subfolder (named `Final` by default) with an optional filename
suffix, and a completed result can be opened from the application.

### SlideTune slideshow creator

- Add supported images individually or from a folder, including subfolders.
- Reorder images manually or sort them by filename, capture date, creation date,
  or modification date.
- Create an MP4 with a configurable duration per image and frame rate, in Full
  HD or HD landscape, Full HD portrait, square, or 4K landscape.
- Use a blurred fill, solid color, gradient, or image behind fitted photos, or a
  simple crop-to-fill mode; add an optional border and drop shadow.
- Add looping MP3, WAV, M4A, AAC, OGG, or FLAC background music and set its
  volume.
- Add Photo Motion: a native FFmpeg motion effect applied to slides.
- Add FFmpeg transitions between slides: one transition for the whole show,
  Random without immediate repetitions, or None for plain cuts. Transition time
  is an overlap and shortens the final duration; see
  [docs/slideshow-transitions.md](docs/slideshow-transitions.md).
- Adjust H.264 CRF quality and encoding speed, monitor progress, cancel an
  export, and open the completed file.
- Save projects as `.slidetune` files and render them later without the
  graphical interface.
- Optionally use ImageMagick for enhanced background preparation.

### Headless export

A saved `.slidetune` project can be rendered without starting the GUI:

```powershell
TidyMemo.exe "C:\projects\holiday.slidetune"
TidyMemo.exe --render "C:\projects\holiday.slidetune" --output "C:\bench\run-01.mp4"
```

FFmpeg is read from the existing TidyMemo settings. Progress and elapsed time
are written to standard output. Exit code 0 means success, 1 export failure, 2
invalid command line or configuration, and 130 cancellation with Ctrl+C.
Starting TidyMemo without arguments opens the graphical interface.

## Privacy and requirements

Photo renaming and metadata inspection work without FFmpeg. The video toolkit
and SlideTune require FFmpeg: provide an existing executable in Settings or use
TidyMemo's platform-aware downloader, stored in the user's local
application-data directory. ImageMagick is optional and used only for
SlideTune's enhanced background processing. No media is sent to TidyMemo or to
any cloud service.

## Screenshots

The website in [docs/](docs/) contains current illustrative views of the main
workspaces.

## Install

Download the latest build from
[GitHub Releases](https://github.com/agailloty/TidyMemo/releases/latest):

- Windows x64: per-user NSIS installer or portable ZIP;
- macOS Intel and Apple Silicon: DMG or ZIP containing the application bundle;
- Linux x64: Debian package or portable TAR.GZ.

Current packages do not establish a verified publisher identity; release
artifacts include SHA-256 checksums.

## Technical details

TidyMemo is built with C#, .NET, and Avalonia UI, and relies on FFmpeg for
video processing and slideshow rendering.

```shell
dotnet restore TidyMemo/TidyMemo.csproj
dotnet run --project TidyMemo/TidyMemo.csproj
```

Requirements: .NET 10 SDK, FFmpeg for the video toolkit and SlideTune, and
ImageMagick only for SlideTune's optional enhanced background processing.

The repository also contains:

- `TidyMemo.Tests/`: unit tests plus opt-in performance scenarios (basic
  pipeline, effects plus transitions, Photo Motion plus transitions), enabled
  with `TIDYMEMO_RUN_PERF_TESTS=1`;
- `docs/`: the static French-language product site (preview with
  `python -m http.server 8080 --directory docs`), which deploys to GitHub
  Pages through the `Deploy landing page` workflow;
- CI: pushes and pull requests targeting `master` build the packages; an exact
  `vMAJOR.MINOR.PATCH` tag publishes them in a GitHub Release.

## Contributing

Bug reports, feature proposals, design feedback, documentation improvements,
and code contributions are welcome through the
[issue tracker](https://github.com/agailloty/TidyMemo/issues). When proposing a
feature, explain how it helps people organize, preserve, revisit, or reduce the
storage footprint of personal media.

## License

TidyMemo is available under the [MIT License](LICENSE).
