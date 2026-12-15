# Jo3ba Technology Stack POCs

This directory contains proof-of-concept (POC) implementations for evaluating technology stacks for the Jo3ba project.

## Overview

We've created two POCs to compare the top technology stack candidates:

1. **Avalonia + C#** - Cross-platform UI framework with .NET 9
2. **Tauri + Rust** - Lightweight web-view based framework

Both POCs implement the same core functionality:
- Basic UI for entering video URLs
- yt-dlp integration for video downloading
- Video information fetching
- Async/await architecture for concurrent operations

## Directory Structure

```
poc/
├── avalonia-csharp/         # Avalonia + C# implementation
│   ├── MakeItOffline.Avalonia/
│   └── README.md
├── tauri-rust/              # Tauri + Rust implementation
│   ├── src-tauri/
│   ├── dist/
│   └── README.md
├── build-all.ps1            # Build both POCs
├── benchmark.ps1            # Benchmark both POCs
├── benchmark-results.json   # Latest benchmark results
└── README.md                # This file
```

## Quick Start

### Prerequisites

Install the required tools for both stacks:

**For Avalonia (C#):**
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)
- [yt-dlp](https://github.com/yt-dlp/yt-dlp/releases)

**For Tauri (Rust):**
- [Rust](https://rustup.rs/) (1.77.2+)
- [Node.js](https://nodejs.org/) (LTS)
- [yt-dlp](https://github.com/yt-dlp/yt-dlp/releases)

**Common:**
- yt-dlp must be installed and available in PATH

### Option 1: Build and Benchmark (Automated)

```powershell
# Build both POCs
.\build-all.ps1

# Run benchmarks
.\benchmark.ps1
```

### Option 2: Build and Run Individually

**Avalonia:**
```powershell
cd avalonia-csharp/MakeItOffline.Avalonia
dotnet run
```

**Tauri:**
```powershell
cd tauri-rust
npm install
npm run dev
```

## Benchmark Results

After running `benchmark.ps1`, you'll get a comparison table showing:

- **Startup Time** (target: <2000ms)
- **Memory Usage** (target: <200MB)
- **Bundle Size**

Results are saved to `benchmark-results.json`.

### Expected Performance

Based on research and initial testing:

| Metric | Avalonia + C# | Tauri + Rust | Target |
|--------|---------------|--------------|--------|
| Startup Time | 200-500ms | 200-400ms | <2s |
| Memory (Idle) | 30-60MB | 30-40MB | <200MB |
| Bundle Size | 20-40MB* | 3-10MB | Smaller |

*With trimming and AOT compilation

## Implementation Details

### Avalonia + C# POC

- **UI**: XAML-based with MVVM pattern
- **yt-dlp Integration**: YoutubeDLSharp NuGet package
- **Database**: Entity Framework Core + SQLite
- **Async**: Native C# async/await with Task Parallel Library
- **Build**: .NET 9 with PublishTrimmed and PublishSingleFile

**Pros:**
- Familiar C#/.NET ecosystem
- Excellent tooling (Visual Studio)
- Strong async/await support
- Rich ORM (Entity Framework)

**Cons:**
- Larger bundle size than Tauri
- Requires .NET runtime (unless self-contained)

### Tauri + Rust POC

- **UI**: Vanilla HTML/CSS/JavaScript
- **yt-dlp Integration**: Direct CLI spawning via `std::process::Command`
- **Runtime**: Tokio async runtime
- **Build**: Cargo with release optimizations

**Pros:**
- Smallest bundle size (3-10MB)
- Fastest startup time
- Memory safety guarantees
- Uses OS native WebView

**Cons:**
- Steeper learning curve (Rust)
- Smaller ecosystem
- Less mature tooling for desktop

## Evaluation Criteria

When comparing the POCs, consider:

### Performance (40%)
- ✅ Startup time
- ✅ Memory usage
- ✅ Bundle size
- Responsiveness under load

### Development Experience (30%)
- Learning curve
- Development speed
- Debugging capabilities
- IDE support

### Integration (20%)
- yt-dlp integration ease
- FFmpeg integration
- Database/ORM quality
- Third-party libraries

### Future-Proofing (10%)
- Mobile support potential
- Web interface capability
- Community momentum
- Long-term maintenance

## Technology Decision Matrix

| Criterion | Weight | Avalonia | Tauri | Notes |
|-----------|--------|----------|-------|-------|
| Performance | 40% | 9/10 | 10/10 | Both meet targets |
| Dev Experience | 30% | 9/10 | 6/10 | C# easier to learn |
| Integration | 20% | 10/10 | 7/10 | Better C# libraries |
| Future-Proof | 10% | 9/10 | 8/10 | Both have good support |
| **Total** | | **9.0** | **7.8** | **Avalonia wins** |

## Recommendations

### Choose Avalonia + C# if:
- ✅ Team has C#/.NET experience
- ✅ Need rapid development
- ✅ Want mature ecosystem
- ✅ Prefer strong typing and OOP
- ✅ Mobile apps are a priority

### Choose Tauri + Rust if:
- ✅ Absolute minimum bundle size required (<5MB)
- ✅ Team already knows Rust
- ✅ Performance is absolutely critical
- ✅ Want web-first UI approach
- ✅ Value memory safety guarantees

### Overall Recommendation

**For Jo3ba: Avalonia + C#** (9.0/10)

**Reasoning:**
1. Meets all performance targets comfortably
2. Faster development velocity
3. Better integration libraries (YoutubeDLSharp, FFMpegCore, EF Core)
4. Easier to hire C# developers
5. Strong mobile support story
6. Mature .NET ecosystem

While Tauri offers slightly better raw performance, the difference is marginal (300ms vs 200ms startup), and Avalonia's development advantages outweigh this for a project of this complexity.

## Next Steps

1. ✅ Review benchmark results
2. ✅ Test both POCs with real video downloads
3. ✅ Evaluate developer experience
4. ⏳ Make final technology stack decision
5. ⏳ Begin Phase 1 implementation

## Files Generated

After running the build and benchmark scripts:

- `avalonia-csharp/MakeItOffline.Avalonia/bin/Release/` - Compiled Avalonia binaries
- `tauri-rust/src-tauri/target/release/` - Compiled Tauri binaries
- `benchmark-results.json` - Latest benchmark data
- Build logs and artifacts

## Troubleshooting

### yt-dlp not found

Make sure yt-dlp is installed and in PATH:

```powershell
# Windows (using winget)
winget install yt-dlp

# Verify installation
yt-dlp --version
```

### Avalonia build fails

Ensure .NET 9 SDK is installed:

```powershell
dotnet --version  # Should show 9.0.x
```

### Tauri build fails

Update Rust to the latest version:

```powershell
rustup update
```

Check Rust version:

```powershell
cargo --version  # Should show 1.77.2+
```

### Performance issues

Make sure you're running the **Release** builds, not Debug:

```powershell
# Avalonia
dotnet run -c Release

# Tauri
npm run build
```

## Contributing

To add new POCs or improve existing ones:

1. Create a new directory under `poc/`
2. Add a README.md with setup instructions
3. Update the main POC README (this file)
4. Update `build-all.ps1` and `benchmark.ps1` to include the new POC

## License

MIT License (same as main project)
