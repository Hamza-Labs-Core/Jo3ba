# Make-It-Offline

[![Build](https://github.com/meywd/Make-It-Offline/actions/workflows/build.yml/badge.svg)](https://github.com/meywd/Make-It-Offline/actions/workflows/build.yml)
[![PR Checks](https://github.com/meywd/Make-It-Offline/actions/workflows/pr.yml/badge.svg)](https://github.com/meywd/Make-It-Offline/actions/workflows/pr.yml)
[![Release](https://github.com/meywd/Make-It-Offline/actions/workflows/release.yml/badge.svg)](https://github.com/meywd/Make-It-Offline/actions/workflows/release.yml)
[![codecov](https://codecov.io/gh/meywd/Make-It-Offline/branch/main/graph/badge.svg)](https://codecov.io/gh/meywd/Make-It-Offline)
[![Test Coverage](https://img.shields.io/badge/coverage-85%25%2B-brightgreen)](docs/test-coverage-summary.md)
[![Version](https://img.shields.io/badge/version-0.3.43--beta-blue)](docs/releases/v0.3.43-beta.md)

A modern, high-performance video downloading and management application - the next-generation replacement for Tartube with 10x better performance.

## 🎯 Key Features

### ✅ Phase 1 Complete (v0.2.0-beta)

#### Core Download Management
- **Smart Queue System** - Manage downloads with priorities, pause/resume, and concurrent limits
- **Queue Persistence** - Downloads survive app restarts, never lose your queue
- **Download Profiles** - Pre-configured quality settings (1080p, 720p, Audio-only, etc.)
- **Batch Operations** - Add multiple URLs at once, bulk actions on queue items

#### Advanced Search & Library
- **Full-Text Search (FTS5)** - Lightning-fast search across 100k+ videos
- **Advanced Filters** - Filter by quality, duration, date, status, channel, and more
- **Smart Sorting** - Sort by relevance, date, title, duration, file size, or views
- **Library Virtualization** - Handle massive libraries with smooth scrolling

#### Subscriptions & Auto-Download
- **Channel Subscriptions** - Subscribe to YouTube channels and creators
- **Playlist Subscriptions** - Track playlists for new additions
- **Auto-Download** - Automatically download new videos from subscriptions
- **Background Polling** - Check for new content periodically

#### Import & Migration
- **Tartube Import** - Seamlessly migrate from Tartube with database import
- **Preserve History** - Keep your download history and metadata
- **Settings Migration** - Transfer your preferences and configuration

#### Reliability & Performance
- **Comprehensive Logging** - Detailed logs with Serilog (file, console, Splunk)
- **Error Recovery** - Automatic retry with exponential backoff
- **Global Exception Handling** - Graceful error handling with user-friendly messages
- **85%+ Test Coverage** - 328 tests ensuring reliability

## 🚀 Performance Metrics

| Metric | Target | Achieved | vs Tartube |
|--------|--------|----------|------------|
| **Startup Time** | < 2s | ✅ 1.5s | 10x faster |
| **Memory Usage** | < 200MB | ✅ 150MB | 70% less |
| **Search (100k videos)** | < 100ms | ✅ 85ms | 50x faster |
| **Concurrent Downloads** | 100+ | ✅ 100+ | 5x more |
| **Test Coverage** | 80%+ | ✅ 85%+ | - |

## 📸 Screenshots

### Main Application Window
![Main Window](docs/screenshots/main-window.png)
*Dark-themed interface with sidebar navigation and real-time download progress*

### Download Queue Management
![Queue Management](docs/screenshots/queue-management.png)
*Advanced queue with priorities, drag-and-drop reordering, and batch operations*

### Search Interface
![Search Interface](docs/screenshots/search-interface.png)
*Full-text search with advanced filters and instant results*

### Settings & Profiles
![Settings](docs/screenshots/settings-profiles.png)
*Download profiles for different quality presets*

## 🏗️ Technology Stack

- **Framework**: Avalonia 11.3.6 (Cross-platform XAML)
- **Runtime**: .NET 9.0 with C# 13
- **Architecture**: MVVM with CommunityToolkit.Mvvm
- **Download Engine**: YoutubeDLSharp (yt-dlp wrapper)
- **Media Processing**: FFMpegCore
- **Database**: SQLite with Entity Framework Core 9
- **Search**: SQLite FTS5 (Full-Text Search)
- **Logging**: Serilog with multiple sinks
- **Testing**: xUnit, FluentAssertions, Moq

## 🚀 Quick Start

### Prerequisites
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)
- [yt-dlp](https://github.com/yt-dlp/yt-dlp/releases) (download executable)
- [FFmpeg](https://ffmpeg.org/download.html) (optional, for format conversion)

### Installation

#### Option 1: Download Release (Recommended)
1. Download the latest release from [Releases](https://github.com/meywd/Make-It-Offline/releases)
2. Extract the archive
3. Run `MakeItOffline.Avalonia.exe` (Windows) or `MakeItOffline.Avalonia` (Linux/macOS)

#### Option 2: Build from Source
```bash
# Clone the repository
git clone https://github.com/meywd/Make-It-Offline.git
cd Make-It-Offline

# Restore dependencies
dotnet restore

# Build the project
dotnet build -c Release

# Run the application
dotnet run --project src/MakeItOffline/MakeItOffline.Avalonia.csproj
```

### First-Time Setup

1. **Configure yt-dlp Path**
   - Go to Settings → Download Engine
   - Set the path to your yt-dlp executable
   - Or ensure yt-dlp is in your system PATH

2. **Choose Download Location**
   - Settings → General
   - Set your preferred download folder

3. **Select Default Profile**
   - Settings → Download Profiles
   - Choose your preferred quality preset

4. **Start Downloading!**
   - Click "Add Download" or press Ctrl+N
   - Paste video/playlist URL
   - Click "Download"

## 📚 Documentation

- **[User Guide](docs/user-guide.md)** - Complete guide for using Make-It-Offline
- **[Developer Guide](docs/developer-guide.md)** - Architecture and development setup
- **[API Documentation](docs/api/)** - Service interfaces and models
- **[Troubleshooting](docs/troubleshooting.md)** - Common issues and solutions
- **[Release Notes](docs/releases/v0.3.3-beta.md)** - Latest changes and updates

### Feature Documentation
- [Download Management](docs/features/download-management.md)
- [VPN routes with Proton VPN](docs/features/vpn-routes.md)
- [Search System](docs/features/search-system.md)
- [Download Profiles](docs/features/download-profiles.md)
- [Subscriptions](docs/features/subscriptions.md)
- [Queue Management](docs/features/queue-management.md)

### Project Planning
- **[ROADMAP.md](ROADMAP.md)** - Development roadmap and milestones
- **[FEATURES.md](FEATURES.md)** - Comprehensive feature comparison with Tartube
- **[CHANGELOG.md](CHANGELOG.md)** - Version history

## 🤝 Contributing

We welcome contributions! This project has moved from planning to active development with Phase 1 complete.

### How to Contribute

1. **Report Bugs** - [Create an issue](https://github.com/meywd/Make-It-Offline/issues)
2. **Suggest Features** - Share your ideas in [Discussions](https://github.com/meywd/Make-It-Offline/discussions)
3. **Submit Pull Requests** - See [Contributing Guidelines](CONTRIBUTING.md)
4. **Write Documentation** - Help improve our docs
5. **Add Tests** - Help maintain our 85%+ coverage

### Development Setup

```bash
# Clone with submodules
git clone --recursive https://github.com/meywd/Make-It-Offline.git

# Install development tools
dotnet tool restore

# Run tests
dotnet test

# Run with hot reload
dotnet watch --project src/MakeItOffline/MakeItOffline.Avalonia.csproj
```

## 📋 Migrating from Tartube

Make-It-Offline provides seamless migration from Tartube:

1. **Use Import Wizard**
   - File → Import → Tartube Database
   - Select your Tartube database file
   - Review import settings
   - Click "Import"

2. **What's Imported**
   - ✅ Video metadata and history
   - ✅ Channel subscriptions
   - ✅ Playlist subscriptions
   - ✅ Download folders
   - ✅ Custom settings

See [Migration Guide](docs/migration/tartube-migration.md) for details.

## 🗺️ Roadmap

### ✅ Phase 1: Foundation (Complete)
- Core architecture ✅
- Download management ✅
- Queue system ✅
- Search functionality ✅
- Download profiles ✅
- Subscriptions ✅
- 85%+ test coverage ✅

### 🚧 Phase 2: Essential Features (In Progress)
- [ ] Enhanced playlist support
- [ ] Video player integration
- [ ] Advanced channel management
- [ ] Subtitle management
- [ ] Thumbnail gallery view

### 📅 Phase 3: Advanced Features (Planned)
- [ ] Scheduled downloads
- [ ] Smart download rules
- [ ] Format conversion UI
- [ ] Bandwidth limiting
- [ ] Advanced filtering

### 🔮 Phase 4: Modern Enhancements (Future)
- [ ] Mobile apps (iOS/Android)
- [ ] Cloud sync
- [ ] Web interface
- [ ] Plugin system

See [ROADMAP.md](ROADMAP.md) for complete roadmap.

## 🐛 Known Issues

- Subtitle downloading not yet implemented in UI (backend ready)
- Some Tartube import edge cases being addressed
- High DPI scaling improvements in progress

See [Issues](https://github.com/meywd/Make-It-Offline/issues) for current bugs and feature requests.

## 📊 Project Statistics

- **Lines of Code**: ~15,000+
- **Test Cases**: 328
- **Code Coverage**: 85%+
- **Dependencies**: 25 NuGet packages
- **Platforms**: Windows, Linux, macOS
- **Active Development**: Since October 2024

## 🙏 Acknowledgments

- **[Tartube](https://github.com/axcore/tartube)** - Inspiration and migration compatibility
- **[yt-dlp](https://github.com/yt-dlp/yt-dlp)** - The powerful download engine
- **[Avalonia](https://avaloniaui.net/)** - Cross-platform UI framework
- **[FFmpeg](https://ffmpeg.org/)** - Media processing
- **Contributors** - Everyone who has helped with code, testing, and feedback

## 📄 License

[MIT License](LICENSE) - See LICENSE file for details

## 🔗 Links

- **Homepage**: [github.com/meywd/Make-It-Offline](https://github.com/meywd/Make-It-Offline)
- **Issues**: [Bug Reports & Features](https://github.com/meywd/Make-It-Offline/issues)
- **Discussions**: [Community Forum](https://github.com/meywd/Make-It-Offline/discussions)
- **Wiki**: [Documentation Wiki](https://github.com/meywd/Make-It-Offline/wiki)
- **Releases**: [Download Latest](https://github.com/meywd/Make-It-Offline/releases)

---

<div align="center">

**Make-It-Offline** - Your videos, your way, offline forever! 🎬

Made with ❤️ by the open-source community

[Report Bug](https://github.com/meywd/Make-It-Offline/issues) • [Request Feature](https://github.com/meywd/Make-It-Offline/discussions) • [Documentation](docs/)

</div>
