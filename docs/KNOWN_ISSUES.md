# Known Issues - LocalAI Toolkit

## KI-001 - .NET 10 SDK not installed system-wide (environment)
- **Observed:** 2026-12-07
- **Severity:** Medium (environment)
- **Description:** Machine has .NET SDKs 9.0.306/9.0.321 and .NET 10 runtimes installed, but no .NET 10 SDK. `global.json` pins `10.0.100`.
- **Impact:** System `dotnet` cannot build this solution without the pinned SDK. A local SDK was installed to `.dotnet/` (gitignored) as a workaround.
- **Resolution:** Install .NET 10 SDK system-wide, or use `.\.dotnet\dotnet.exe` from the repo root.

## KI-002 - WPF shell runtime launch not verified (RESOLVED)
- **Observed:** 2026-12-07
- **Resolved:** 2026-12-07
- **Description:** `LocalAI.Standalone` and `LocalAI.SampleHost` were built but not runtime-verified in the agent session.
- **Resolution:** User manually confirmed both WPF shells launch on desktop (S0.1 external review / pre-S1).
