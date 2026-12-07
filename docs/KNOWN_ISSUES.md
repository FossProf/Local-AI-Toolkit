# Known Issues - LocalAI Toolkit

## KI-001 - .NET 10 SDK not installed system-wide (environment)
- **Observed:** 2026-12-07
- **Severity:** Medium (environment)
- **Description:** Machine has .NET SDKs 9.0.306/9.0.321 and .NET 10 runtimes installed, but no .NET 10 SDK. `global.json` pins `10.0.100`.
- **Impact:** System `dotnet` cannot build this solution without the pinned SDK. A local SDK was installed to `.dotnet/` (gitignored) as a workaround.
- **Resolution:** Install .NET 10 SDK system-wide, or use `.\.dotnet\dotnet.exe` from the repo root.

## KI-002 - WPF shell runtime launch not verified
- **Observed:** 2026-12-07
- **Severity:** Low (verification gap)
- **Description:** `LocalAI.Standalone` and `LocalAI.SampleHost` build as WinExe WPF apps, but were not launched in this agent session (no interactive desktop smoke run performed).
- **Impact:** Runtime launch is pending manual verification on a Windows desktop session.
- **Resolution:** Run `dotnet run --project src/LocalAI.Standalone/LocalAI.Standalone.csproj` and `dotnet run --project src/LocalAI.SampleHost/LocalAI.SampleHost.csproj` on a Windows desktop and confirm windows appear with correct titles.
