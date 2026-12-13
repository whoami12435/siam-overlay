# SiamOverlay (ThaiWindowTranslator)

Real-time native Windows screen OCR and click-through Thai translation overlay built with **C# / .NET 9 WPF**, Win32 API interop, and Windows Media OCR.

## Highlights
- **Win32 Interop & High-DPI Overlay:** Tracks target application windows in real time with Per-Monitor V2 DPI awareness, click-through transparent WPF overlays, region selection, and global hotkeys.
- **Vision & Thai Typography Engine:** Modular services for speech-balloon detection (`BalloonDetectorService`), text block tracking (`BlockTracker`), paragraph merging (`ParagraphMerger`), sanitization, and Thai word segmentation (`ThaiWordSegmenter`).
- **Concurrent Translation Pipeline:** Uses pooled `SocketsHttpHandler`, disk-backed `ConcurrentDictionary` caching, and `SemaphoreSlim` concurrency throttling to minimize latency.
- **Synthetic Benchmark Suite:** Includes `SyntheticMangaBenchmark` for evaluating OCR accuracy, garbage filtering, balloon detection, and Thai line-wrapping.

## Build & Run (Windows)
Requires **.NET 9 SDK** on Windows 10/11:
```powershell
dotnet build ThaiWindowTranslator.csproj
dotnet run --project ThaiWindowTranslator.csproj
```
