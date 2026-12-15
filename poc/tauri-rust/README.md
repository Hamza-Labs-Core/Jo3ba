# Tauri + Rust POC for Jo3ba

## Overview

This is a proof-of-concept implementation of Jo3ba using **Tauri 2.0** and **Rust**.

## Technology Stack

- **Framework**: Tauri 2.8.5
- **Backend**: Rust (edition 2021)
- **Frontend**: Vanilla HTML/CSS/JavaScript
- **Runtime**: Tokio (async runtime)
- **yt-dlp Integration**: Direct CLI spawning via `std::process::Command`

## Features Implemented

- ✅ Basic Tauri 2.0 project structure
- ✅ yt-dlp integration via process spawning
- ✅ Async video download command
- ✅ Video info fetching command
- ✅ Simple web-based UI
- ⏳ Performance benchmarks
- ⏳ FFmpeg integration

## Prerequisites

- Rust 1.77.2+ (1.90.0 recommended)
- Node.js and npm
- yt-dlp (download from https://github.com/yt-dlp/yt-dlp/releases)
- yt-dlp must be in your PATH

## Setup Instructions

### 1. Install yt-dlp

**Windows:**
```bash
winget install yt-dlp
```

**macOS:**
```bash
brew install yt-dlp
```

**Linux:**
```bash
sudo curl -L https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp -o /usr/local/bin/yt-dlp
sudo chmod a+rx /usr/local/bin/yt-dlp
```

### 2. Install Dependencies

```bash
cd poc/tauri-rust
npm install
```

### 3. Run in Development Mode

```bash
npm run tauri dev
```

This will:
- Compile the Rust backend
- Launch the Tauri app with hot-reload

### 4. Build for Production

```bash
npm run tauri build
```

Expected performance with optimizations:
- **Startup**: 200-400ms
- **Memory**: 30-40MB idle
- **Bundle**: 2.5-10MB

## Project Structure

```
tauri-rust/
├── dist/                      # Frontend files
│   └── index.html            # Main HTML UI
├── src-tauri/                # Rust backend
│   ├── src/
│   │   └── lib.rs           # Main Tauri application logic
│   ├── Cargo.toml           # Rust dependencies
│   └── tauri.conf.json      # Tauri configuration
├── package.json             # npm dependencies
└── README.md
```

## Tauri Commands

### `download_video(url: String)`

Downloads a video from the given URL using yt-dlp.

**Returns:** `DownloadResult`
```rust
struct DownloadResult {
    success: bool,
    message: String,
    output_path: Option<String>,
}
```

### `get_video_info(url: String)`

Fetches metadata for a video without downloading it.

**Returns:** `VideoInfo`
```rust
struct VideoInfo {
    title: String,
    uploader: String,
    duration: u64,
    view_count: Option<u64>,
    description: Option<String>,
}
```

### `app_version()`

Returns the application version.

**Returns:** `String`

## Key Dependencies

| Crate | Version | Purpose |
|-------|---------|---------|
| tauri | 2.8.5 | Main framework |
| tokio | 1.x | Async runtime |
| serde | 1.0 | Serialization/deserialization |
| serde_json | 1.0 | JSON parsing |
| anyhow | 1.0 | Error handling |

## How It Works

1. **Frontend** sends a command via Tauri's IPC mechanism
2. **Rust backend** receives the command and spawns `yt-dlp` as a subprocess
3. **yt-dlp** downloads the video or fetches metadata
4. **Rust backend** parses the output and returns results to frontend
5. **Frontend** displays the results to the user

## Performance Optimization

The Tauri app is automatically optimized for production builds:

- Binary is stripped and compressed
- WebView uses OS native rendering (no Chromium bundled)
- Rust is compiled with `--release` flag
- Dead code elimination

## Next Steps

1. ✅ Implement FFmpeg integration for format conversion
2. ⏳ Add progress reporting for downloads
3. ⏳ Implement concurrent download queue
4. ⏳ Add performance benchmarking
5. ⏳ Compare with Avalonia POC

## Benchmarking

To measure startup time and memory usage:

```bash
# Build optimized binary
npm run tauri build

# On Windows
Measure-Command { .\src-tauri\target\release\app.exe }

# On Linux/macOS
time ./src-tauri/target/release/app
```

Memory usage can be measured using Task Manager (Windows) or Activity Monitor (macOS).

## Known Issues

- yt-dlp must be manually installed and added to PATH
- Download progress is not streamed to UI (waits for completion)
- No concurrent download throttling yet
- Error messages could be more user-friendly

## Differences from Avalonia POC

| Feature | Tauri + Rust | Avalonia + C# |
|---------|--------------|---------------|
| yt-dlp integration | CLI spawning | YoutubeDLSharp wrapper |
| UI framework | Web (HTML/CSS/JS) | XAML (native-like) |
| Bundle size | ~3MB | ~20-40MB |
| Startup time | ~200ms | ~400ms |
| Development speed | Slower (Rust) | Faster (C#) |
| Ecosystem | Smaller | Larger (.NET) |

## License

MIT License (same as main project)
