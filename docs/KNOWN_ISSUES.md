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

## KI-003 - Cold unload verification can be unverified (limitation)
- **Observed:** 2026-12-08 (S2.2/S3)
- **Severity:** Low (evidence limitation)
- **Description:** Cold residency verification uses Ollama `/api/ps` best-effort evidence. A model may remain listed after unload request, producing `unverified` cold evidence even when inference still completes.
- **Impact:** Cold comparisons require explicit per-run observed residency evidence; unverified cold reps must not be counted as verified-cold.
- **Resolution/mitigation:** Keep per-measured-run residency observation and observed-state-separated aggregates (S2.2). Do not claim verified-cold without explicit evidence.

## KI-004 - Streaming reasoning live path not exercised by baseline model (limitation)
- **Observed:** 2026-12-08 (S4); re-observed 2026-12-09 (S4.1)
- **Severity:** Low (evidence limitation)
- **Description:** S4/S4.1 live verification used the baseline `qwen2.5:7b`, which did not emit reasoning/thinking stream fragments. The reasoning-delta path (`ChatStreamDelta.Reasoning` -> `ConversationDelta.Reasoning`, time-to-first reasoning) is covered by deterministic fake-provider/Ollama record tests but was not observed live.
- **Impact:** Live evidence does not confirm reasoning separation with a reasoning-capable model.
- **Resolution/mitigation:** Optionally verify with a reasoning-capable installed model in a later authorized slice; keep the deterministic coverage as the primary evidence. Server-side Ollama cancellation is likewise not claimed beyond client/transport cancellation.

## KI-005 - SQLite conversation database is not encrypted at rest (limitation)
- **Observed:** 2026-12-09 (S5)
- **Severity:** Low/Medium (deployment-dependent)
- **Description:** S5 stores conversations in a local SQLite database. The database and WAL/SHM files are protected by the local OS account/filesystem, not by application-level encryption.
- **Impact:** Anyone with access to the database files may read persisted prompts and responses. Deleting rows or files does not guarantee secure forensic erasure on all storage media.
- **Resolution/mitigation:** Keep database files outside Git/backups unless approved; restrict local filesystem access; document the limitation. Encryption-at-rest, key management, retention/erasure policy, and any synchronization are deferred to a future authorized slice.

## KI-006 - Full solution build blocked by restricted Windows SDK metadata access (RESOLVED)
- **Observed:** 2026-12-09 (S6.1)
- **Resolved:** 2026-12-09 (S6.2)
- **Description:** Un-elevated solution builds failed with `MSB4184` while `ToolLocationHelper.GetPlatformSDKDisplayName(Windows, 7.0)` accessed `C:\Users\AnthonyWintergerst\AppData\Local\Microsoft SDKs`.
- **Resolution:** Approved elevated execution completed restore and Debug/Release solution builds successfully. No filesystem permissions, security controls, or SDK targets were changed.

## KI-007 - WPF manual/live verification pending
- **Observed:** 2026-12-09 (S7)
- **Severity:** Medium (evidence limitation)
- **Description:** Automated ViewModel coverage does not establish desktop rendering, Ollama availability, or end-to-end WPF behavior. The Release executable was attempted directly and through Computer Use, but no targetable WPF window appeared, so the interactive checks could not run.
- **Impact:** S7 remains pending external review until developer and user manual checks are recorded. No GUI result is inferred from builds or unit tests.
