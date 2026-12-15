# Avalonia + C# POC for Jo3ba

## Overview

This is a proof-of-concept implementation of Jo3ba using **Avalonia UI** and **C# .NET 9**.

## Technology Stack

- **Framework**: Avalonia 11.3.7 (Cross-platform UI)
- **Runtime**: .NET 9.0
- **yt-dlp Integration**: YoutubeDLSharp 1.1.2
- **FFmpeg Integration**: FFMpegCore 5.2.0
- **Database**: Entity Framework Core + SQLite 9.0.9
- **Architecture**: MVVM with ReactiveUI

## Features Implemented

- ✅ Basic Avalonia MVVM project structure
- ✅ yt-dlp integration via YoutubeDLSharp
- ✅ FFmpeg integration via FFMpegCore
- ✅ SQLite database support
- ✅ Async download service with concurrency throttling
- ⏳ Basic UI (to be completed)
- ⏳ Video library view
- ⏳ Performance benchmarks

## Prerequisites

- .NET 9.0 SDK
- yt-dlp.exe (download from https://github.com/yt-dlp/yt-dlp/releases)
- FFmpeg (download from https://ffmpeg.org/download.html)

## Setup Instructions

### 1. Install yt-dlp

Download `yt-dlp.exe` and place it in the project output directory or add it to your PATH.

### 2. Install FFmpeg

Download FFmpeg and ensure `ffmpeg.exe` is in your PATH.

### 3. Restore Dependencies

```bash
cd MakeItOffline.Avalonia
dotnet restore
```

### 4. Build the Project

```bash
dotnet build
```

### 5. Run the Application

```bash
dotnet run
```

## Performance Optimization

To enable AOT compilation and trimming for optimal performance:

```bash
dotnet publish -c Release -r win-x64 \
  -p:PublishAot=true \
  -p:PublishTrimmed=true \
  -p:PublishSingleFile=true
```

Expected performance with optimizations:
- **Startup**: 200-500ms
- **Memory**: 30-60MB idle
- **Bundle**: 16-37MB (trimmed)

## Project Structure

```
MakeItOffline.Avalonia/
├── App.axaml                 # Application entry point
├── ViewModels/               # MVVM ViewModels
│   └── MainViewModel.cs      # Main window ViewModel
├── Views/                    # XAML Views
│   └── MainWindow.axaml      # Main application window
├── Services/                 # Business logic services
│   └── DownloadService.cs    # yt-dlp download service
└── MakeItOffline.Avalonia.csproj
```

## Key Dependencies

| Package | Version | Purpose |
|---------|---------|---------|
| Avalonia | 11.3.7 | Cross-platform UI framework |
| YoutubeDLSharp | 1.1.2 | yt-dlp wrapper for .NET |
| FFMpegCore | 5.2.0 | FFmpeg wrapper for video processing |
| Microsoft.EntityFrameworkCore.Sqlite | 9.0.9 | SQLite database ORM |

## Next Steps

1. ✅ Complete basic UI with download functionality
2. ⏳ Implement video library view
3. ⏳ Add performance benchmarking
4. ⏳ Compare with Tauri POC
5. ⏳ Test on macOS and Linux

## Benchmarking

To benchmark this POC:

```bash
# Run the benchmark script (to be created)
dotnet run --configuration Release -- --benchmark
```

## Known Issues

- yt-dlp.exe must be manually downloaded and placed in the output directory
- FFmpeg must be in PATH
- AOT compilation may have compatibility issues with some dependencies

## License

MIT License (same as main project)
