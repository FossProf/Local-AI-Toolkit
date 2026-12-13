# Testing - LocalAI Toolkit

## Prerequisites
- .NET 10 SDK matching `global.json` (`10.0.100`, roll-forward latestFeature).
- On this machine (2026-12-07) a local SDK is installed at `.\.dotnet\` (gitignored); use `.\.dotnet\dotnet.exe` in commands below if no system .NET 10 SDK is present.

## S16 controlled execution coverage

`ToolExecutionTests` exercises the actual `ToolExecutionCoordinator` and host `ToolHandlerRegistry` paths: successful read-only execution and output-schema validation, atomic single-use modification approval, revoked/expired approval rejection, destructive/system fail-closed classification, stale and cross-registry handler rejection, cancellation before and during noncooperative execution, handler failure and malformed correlation, nonqueued busy admission, and independent coordinator ownership. Handlers are synthetic in-memory delegates; no provider, model, filesystem, process, UI, or persistence integration is used.

Execution retains ownership until the handler returns, even after caller cancellation. A cancelled or timed-out operation cannot publish a successful result, and a later operation is admitted only after cleanup. Output-schema validation is reported separately from handler invocation status.

## S16.1 admission and lifecycle coverage

Focused `ToolExecutionTests` cover current policy replacement, shared-authority invocation/execution replay, registration replacement with stale binding cleanup, analysis/proposal execution, deadline status/error consistency, and the prior S16 cancellation, approval, handler-failure, schema, and busy-admission paths. Synthetic handlers are in-memory; no filesystem, process, network, or provider integration is used.

`ToolAuthorizationAuthority` snapshots are trusted host state and are replaced atomically. `ToolExecutionAuthority` is the lifetime boundary for replay reservations; sharing it across coordinators is required when they compose one host. Approval resolution remains historical, while consumption is single-use and uses one captured final-deadline timestamp.

## S16.2 trust-boundary coverage

The focused execution suite now requires a non-null authority and covers failed-admission replay preservation, replay-capacity fail-closed behavior, actual expired-approval rejection, shared coordinator replay, stale registration replacement, trusted policy replacement, and synthetic approved state modification. No authority-free coordinator path remains.

## S16.3 handler identity coverage

Focused execution regressions cover initial and duplicate binding, remove-then-rebind rejection while the registration remains current, new-registration binding, stale cleanup after registry removal, cross-registry identity conflict under one authority, and composition failure without partial attachment. S16.3.1 added deterministic coverage for concurrent conflicting composition, concurrent handler mutation during attachment, and old-approval rejection after replacement. S16.3.2 adds approval mutation/consumption versus composition coverage. S16.4 adds unrelated cancellation-exception classification, caller cancellation after handler evidence, and cancellation-after-validation precedence. The handler identity metadata limit is bounded; no handler code executes during composition or admission.

### S16.5.1 closure

- .NET SDK 10.0.405. Solution restore and Debug/Release builds passed with zero errors. Debug and Release each reported 693 warnings. The ordinary restore attempt encountered Windows SDK metadata access denial. Final restore, builds, and tests ran with approved SDK access.
- The focused Release execution and approval regression run passed 63/63. Controlled tests fire the sole one-shot timer, cancel while schema validation is in progress, recover after timer creation failure, and verify ownership while a noncooperative handler is outstanding and during terminal result construction. A throwing callback completes the handler inline and holds the drain open while the test verifies ownership and live cancellation resources, including when timer disposal faults.
- The projection regression checks the allowed property set and serialized successful and failed results using input, output, scope, policy, diagnostic, and exception canaries. Operational successful output remains available.
- Approval regressions cover failed consumption preserving both replay identities, exact replay exhaustion across coordinators, concurrent consumption with one winner, the expiry boundary at publication, irreversible expiration after a backward clock adjustment, exact one-record replacement at full retention, and full-active rejection until capacity becomes available.
- The deterministic Release suite uses `Category!=Live`. Live inference was outside this run.

| Project | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Core | 173 | 0 | 0 |
| Ollama | 84 | 0 | 0 |
| Benchmarks | 15 | 0 | 0 |
| Storage | 47 | 0 | 0 |
| WPF | 57 | 0 | 0 |
| **Total** | **376** | **0** | **0** |

## S17 persistent audit verification

- .NET SDK 10.0.405. Solution restore and full non-incremental Debug and Release builds passed with approved Windows SDK access. Each configuration reported 690 warnings and zero errors. The S16.5.1 baseline recorded 693 warnings per configuration. Analyzer and style warning debt remains.
- `SqliteToolExecutionAuditTests` provides 14 focused Release cases against isolated SQLite databases and synthetic tool handlers. The migration case creates a database at the S6 schema and verifies conversation, turn, and profile data through the upgraded store.
- Execution cases cover successful and rejected attempts, approval correlation, cancellation, timeout, handler faults and reported failures, typed cleanup errors, durable admission before an approved handler, fail-closed modification, and best-effort read-only auditing.
- Persistence cases inject failure both before a terminal commit and after a commit whose acknowledgment fails. They verify preserved execution evidence, exact-record retries, no handler retries, concurrent idempotent writes, bounded pagination and filters, restart restoration, and append-only interruption recovery under exclusive ownership.
- The privacy case inspects SQLite audit rows and the exact column allowlist using synthetic argument, output, scope, message, diagnostic, and exception canaries. The operational result still exposes successful output. Live inference was excluded with `Category!=Live`.

| Project | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Core | 173 | 0 | 0 |
| Ollama | 84 | 0 | 0 |
| Benchmarks | 15 | 0 | 0 |
| Storage | 61 | 0 | 0 |
| WPF | 57 | 0 | 0 |
| **Total** | **390** | **0** | **0** |

## S17.1 audit verification

- The conditionally accepted S17 baseline was 390/390 deterministic Release tests. S17.1 restore and full non-incremental Debug and Release builds passed on .NET SDK 10.0.405 with approved Windows SDK access. Each build reported 690 warnings and zero errors, matching the S17 baseline warning count.
- The focused Release run passed 68/68 (Core 45, Storage 23). Core and SQLite regressions exercise explicit unaudited configuration, enforcement through both execution methods and alternate coordinators, rejection of contradictory audit fields and event order, and legitimate exceptional outcomes.
- Controlled-clock and synchronization tests cover caller-independent cancellation, cooperative persistence timeout, exact monotonic deadline classification, and ownership through a noncooperative terminal write. SQLite regressions simulate failure before and after admission or terminal commit, retry exact evidence, and verify that reconciliation never reruns a handler or inserts admission after terminal history.
- The full Release suite used `Category!=Live`. No live inference was run.

| Project | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Core | 179 | 0 | 0 |
| Ollama | 84 | 0 | 0 |
| Benchmarks | 15 | 0 | 0 |
| Storage | 70 | 0 | 0 |
| WPF | 57 | 0 | 0 |
| **Total** | **405** | **0** | **0** |

## S18.1 local attachment verification

- Restore and full Debug and Release builds passed on .NET SDK 10.0.405. Each build reported 691 warnings and zero errors.
- The focused Release runs passed 25 Core attachment cases and 18 WPF chat cases. Synthetic files verify supported formats, DOCX paragraph and table relationships, malformed and unsupported inputs, bounded streaming and archive expansion, resource limits, cancellation and recovery, and attributed excerpts.
- WPF regressions verify explicit one-request inclusion, combined context-budget rejection before consuming the draft, removal, shared coordinator admission, conversation isolation, unchanged source content, and exclusion of absolute paths. The full Release run used `Category!=Live`.
- The Release Standalone and SampleHost processes each exposed the expected, responding top-level window. No inference was submitted. Interactive picker and visual layout checks were unavailable because the computer-use helper requires Node 22.22 or later and the installed runtime is 22.16.

| Project | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Core | 204 | 0 | 0 |
| Ollama | 84 | 0 | 0 |
| Benchmarks | 15 | 0 | 0 |
| Storage | 70 | 0 | 0 |
| WPF | 61 | 0 | 0 |
| **Total** | **434** | **0** | **0** |

## Commands

```powershell
# From repo root
$dotnet = if (Test-Path .\.dotnet\dotnet.exe) { ".\.dotnet\dotnet.exe" } else { "dotnet" }

& $dotnet --info
& $dotnet restore LocalAI.Toolkit.sln
& $dotnet build LocalAI.Toolkit.sln -c Debug --no-restore
& $dotnet build LocalAI.Toolkit.sln -c Release --no-restore
& $dotnet test LocalAI.Toolkit.sln -c Release --no-build --filter "Category!=Live"
```

## S13 tool contract and registry verification

- Confirmed the pre-S13 deterministic baseline at **277/277** (Core 74, Ollama 84, Benchmarks 15, Storage 47, WPF 57).
- Added focused `ToolRegistryTests`: **14/14 passed**. Coverage includes valid metadata discovery, identifier and schema rejection, duplicate registration/removal, registry isolation, immutable snapshots, concurrent access, argument validation, invalid invocation contracts, and correlation/status preservation.
- S13 verification remains deterministic only; no live inference is required or claimed. The registry exposes metadata and validated invocation contracts but does not execute tools or grant authorization.

## S13.1 tool contract integrity

- Focused `ToolRegistryTests`: **18/18 passed**. Added coverage for the public construction boundary, cross-registry rejection, stale registration identities after removal/re-registration, identifier minimum/maximum and control-character boundaries, oversized metadata/arguments, contradictory result states, correlation mismatch, and defensive diagnostics/discovery snapshots.
- `ValidatedToolInvocation` has no public constructor and is created only by registry validation. Future execution must call `ToolRegistry.IsCurrent` at admission; validation remains distinct from authorization.
- Tool metadata, argument JSON, and result JSON are bounded. Output-schema enforcement is intentionally deferred to the future execution slice.

## S14 permission enforcement verification

- The pre-S14 baseline was reported as 295 deterministic tests; the initial full-suite confirmation was blocked by a repeatable WPF test-host hang during the baseline command. The last completed S13.1 verification was 295/295. S14 focused Core tests pass **33/33** combined (`ToolRegistryTests` 18 and `ToolPermissionTests` 15).
- Permission coverage includes deny-by-default, exact grants for read/analysis/proposal, modification approval-required, destructive/system denial, explicit denial precedence, unknown/stale/cross-registry invocations, scope isolation, independent policy snapshots, decision correlation, invalid inputs, and concurrent evaluation.
- No live inference, provider change, tool execution, approval workflow, permission UI, filesystem operation, or process operation was run or added.

## S14.1 permission integrity and hang recovery

- Added focused regressions for same invocation GUID with different arguments, policy replacement identity, malformed registration identities, default/oversized scopes, explicit classification behavior, and decision correlation. Combined tool tests pass **36/36**.
- The final completed full deterministic run passed **313/313**: Core 110, Ollama 84, Benchmarks 15, Storage 47, WPF 57. Restore, Debug, and Release builds passed with zero errors.
- The earlier WPF hang was intermittent. A bounded `--blame-hang --blame-hang-timeout 30s` run completed all **57/57** WPF tests in **12.0557 seconds**; no test lifecycle defect or blame dump was produced. No test was removed, skipped, weakened, or retried.

## S15 human approval workflow verification

- Focused `ToolApprovalTests`, `ToolPermissionTests`, and `ToolRegistryTests` pass **57/57**. Coverage includes current ApprovalRequired admission, Allowed/Denied rejection, approval/rejection/cancellation/invalidation/expiry, approved-request expiry eligibility, exact deadline publication, premature explicit-expiration rejection, changed argument/registration/policy/scope invalidation, fresh permission recheck, immutable snapshots, independent coordinators, bounded previews and terminal retention, protected pending/unexpired approvals, exact-capacity eviction, expired cleanup, deterministic clocks, duplicate and concurrent duplicate admission, concurrent single-winner resolution, and non-executing admission eligibility.
- Approval tests use an injectable manual `TimeProvider`; no sleeps, background timer, persistent approval store, UI, provider, model, handler, filesystem, or process operation is involved.

## Opt-in live Ollama smoke test (not required for normal unit tests)
Requires a running local Ollama instance and model `qwen2.5:7b` already installed. Does not install models.

```powershell
$env:LOCALAI_RUN_LIVE_TESTS = "1"
dotnet test tests/LocalAI.Providers.Ollama.Tests/LocalAI.Providers.Ollama.Tests.csproj -c Release --no-build --filter "Category=Live" --logger "console;verbosity=detailed"
Remove-Item Env:\LOCALAI_RUN_LIVE_TESTS
```

Live tests are `[SkippableFact]` and skip when `LOCALAI_RUN_LIVE_TESTS!=1`; default deterministic runs exclude `Category=Live`.

## S12.2 host-integrity verification
- Focused `SampleHostIntegrationTests`: 19 passed / 0 failed. Added coverage for source edits during active review, failed-review proposal clearing, duplicate identity rejection, mismatched conversation rejection, conflicting acceptance, shutdown during review, cancellation/disposal, noncooperative completion, revision publication, and conflicting rejection.
- Full deterministic baseline before this slice was 267 tests (263 accepted baseline plus four S12.1 regressions); six S12.2 regressions bring the expected suite to 273.
- Review publication records inference, schema validation, deserialization, and application publication separately; cancellation and source-revision checks precede proposal publication.

## S12.2.1 host review lifecycle stabilization
- Added controlled regressions `CancelReview_ConcurrentWithCancellationSourceDisposal_IsSafe`, `NonCooperativeProviderCompletionAfterCancellation_CannotPublishProposal`, `ConcurrentSourceEditAndPublication_UsesOneRevisionSnapshot`, and `RejectDuringActiveReview_IsRejectedAndDoesNotClearReviewState`.
- Documentation records the actual SampleHost path, malformed identity rejection, the exceptional navigation recovery limitation, and the remaining S11 structured timeout/array/numeric-boundary review debt.

## S12.3 acceptance and scrolling
- User acceptance recorded as PASS: application launch; Project A conversational accuracy; Project B conversational accuracy; project isolation; structured extraction; missing-information preservation; reject review; accept review; source revision integrity; review cancellation.
- User acceptance remains NOT TESTED for cancellation recovery, restart restoration, shutdown during inference, and Standalone regression. Inference speed was acceptable but slow; overall AI output quality was not assessed.
- `ChatControl` scrolling is implemented in `ChatControl.xaml.cs`: prompt insertion and restored/reset history force one deferred scroll-to-end; content/status changes coalesce a follow-up while follow mode is active; upward user scrolling disables follow mode until the bottom is reached or a new prompt is submitted. No provider or persistence behavior changed.
- No additional live inference was required; the accepted deterministic baseline remains 277/277.

## S12.1 host-integrity verification
- Focused `SampleHostIntegrationTests` cover current observation revision/context, stale proposal rejection, stable project/profile identity restoration through a second store instance, cancellation followed by recovery, project marker isolation, source-preserving rejection, validated acceptance, and invalid structured output handling.
- Identity persistence is tested with an isolated temporary SQLite database and separate `identity.json`; the test verifies the same project conversation GUIDs and inspection profile GUID after reopening. The identity file uses explicit JSON property names and malformed identity is treated as a rebuildable host index without destructive database reset.
- The cancellation regression uses a controlled provider gate rather than a timing sleep. It verifies `Cancelled` before any proposal is published, then verifies a subsequent structured review completes successfully and publishes a proposal.
- S12.1 desktop/live workflow verification remains environment-dependent. No live qwen2.5:7b or GUI result is claimed unless separately observed; previous S12 launch limitation remains historical evidence.

## Manual runtime verification (S0)
User-confirmed desktop launch verification completed for both shells (KI-002 resolved).

## S7.1 WPF acceptance verification (2026-12-09)
- Initial direct launches exited `-532462766` (`0xE0434352`). Startup diagnostics captured a `XamlParseException` wrapping `AiProviderException: InferenceTimeout must be greater than zero`; the host used an incomplete copied options record. Complete explicit Ollama options corrected the failure.
- Release Standalone and SampleHost were launched in the approved desktop environment and both exposed interactive windows. No startup exception log was produced after correction.
- Standalone used only `qwen2.5:7b`. Synthetic `Reply with exactly: S7_1_OK` completed with visible exact output; UI showed `Reachable / model Available`, `Completed`, 56 total tokens and 5.6598381s.
- A synthetic long persistence prompt was cancelled; UI showed `Cancelled` and `Incomplete — cancelled` with partial content. A subsequent `Reply with exactly: S7_1_AFTER_CANCEL` completed with visible exact output, 99 total tokens and 5.7619703s.
- The first close attempt exposed a `SetVisibility` shutdown race; the closing path now awaits view-model cleanup and schedules final close. Two-profile GUI switching and forced unavailable-runtime interaction were not performed: profile CRUD is S8 scope and the session did not stop the user's Ollama service.
- Baseline qwen2.5:7b emitted no reasoning fragments; reasoning separation remains deterministic-only. No benchmark rerun or model installation was performed.

## S7.2 final lifecycle verification (pending external review)
- Focused deterministic WPF lifecycle/default tests: 11 passed / 0 failed in Debug (including admission, repeated disposal, shutdown during initialization, failed-send incompleteness, selected-model readiness, and revised defaults). Focused Ollama deterministic tests: 83 passed / 0 failed in Debug.
- Final deterministic Release suite: 181 passed / 0 failed (Core 38, Ollama 83, Benchmarks 15, Storage 38, WPF 7).
- User acceptance evidence retained: 10/11 checklist items passed with no failed items; persistent history restoration was unverified. The UI was smooth, inference was acceptable but slow, report quality required substantial editing, report generation was interrupted by the prior inference deadline, cross-conversation memory is not implemented, and the saved conversation browser remains S8 scope.
- The revised source defaults are endpoint `http://127.0.0.1:11434`, model `qwen2.5:7b`, context 4096, max output 2048, temperature 0.1, keep-alive 15 minutes, concurrency 1, health deadline 10 seconds, and inference deadline 600 seconds. Explicit deadline overrides remain covered by timeout/cancellation tests.
- Actual desktop launch, restart/restore, profile-switching, and synthetic inspection-report observations are recorded below after the final Release build. Unperformed checks are explicitly labeled; no Ollama service was stopped and no model was installed.
- Final desktop observation: Release Standalone and SampleHost both opened interactive windows. Standalone restored prior persisted history and displayed saved profile provenance `11111111-1111-1111-1111-111111111111`, revision 0, with provider `Reachable` and the selected `qwen2.5:7b` model `Available`. SampleHost opened independently with its own empty host state. Both windows were closed through the window lifecycle and were absent from the final desktop inventory.
- Final live inspection request (actual, local Ollama, `qwen2.5:7b`): prompt was `Synthetic inspection data: Breaker B-17 is warm, makes a faint hum, and shows no visible damage. Provide a concise inspection report with sections Observations, Result, and Recommendation. State that this is synthetic and avoid repair instructions or code claims.` Outcome was `Completed`; visible output contained the requested sections, identified the water-stop deviation and Breaker B-17 observation, and ended with the synthetic/no-repair-instructions note. UI metrics showed 413 total tokens and `00:02:54.7456812`. The output was observed as usable but required normal editorial review; no quality claim beyond that observation is made.
- Manual profile switching across two selectable profiles was not available in the host UI and therefore remains unverified. Persistent restoration was observed on restart for the existing saved conversation; the S7.1 user checklist still records persistent history restoration as the one unverified item. No unavailable-runtime check was forced because doing so would require stopping or altering the user's Ollama service.

## S8 standalone management verification (pending external review)
- Phase A evidence: the accepted S7.2 lifecycle admission, persistence recovery, owner-release, authoritative-commit, and reset/finalization regression suites were preserved. S8 adds host management-operation admission and idempotent host shutdown; settings/default round-trip tests were added.
- Deterministic Release suite: 183 passed / 0 failed (Core 38, Ollama 83, Benchmarks 15, Storage 38, WPF/Standalone 9). Debug and Release solution builds passed with 0 errors; warnings remain pre-existing/analyzer-related.
- Actual desktop observation: the rebuilt Release Standalone opened interactively. The sidebar listed saved conversations with recent activity and turn counts; the active chat restored persisted history and showed `qwen2.5:7b` selected/available. The Profiles tab visibly exposed create, synthetic example, duplicate, delete, import, export, edit, save, and default controls. The Settings tab visibly exposed endpoint, model, 600-second inference deadline, 10-second health deadline, context 4096, max output 2048, temperature 0.1, and keep-alive 15 minutes. The window closed and disappeared from the desktop inventory.
- Full live management sequences (two newly created conversations with switching/restoration, two profile generations, profile edit snapshot check, settings restart persistence, and a fresh S8 inspection request) were not executed. No model installation, benchmark rerun, or Ollama service stop occurred. S7.2 waterstop evidence is available in the preceding section and was not reconstructed.

## What is tested (S1.1)
- `LocalAI.Core.Tests`: model/contract behavior (status/metrics/defaults) + architecture rule (Core references no other `LocalAI.*` projects / no UI framework refs).
- `LocalAI.Providers.Ollama.Tests`: mocked-HTTP deterministic tests for request serialization/message ordering, option precedence (partial override inherits provider defaults), configurable options/model, success mapping, model discovery, token/duration metrics, natural stop vs length truncation, HTTP/connection failures, invalid/incomplete response, missing model, malformed/non-JSON/array error bodies, null/missing model inventory, cancellation, loopback/remote/credential/scheme endpoint rejection, redirect rejection, instance concurrency limit + cancelled-wait slot release, reasoning-content separation, and dependency boundaries. Opt-in live smoke/cancellation tests (gated by `LOCALAI_RUN_LIVE_TESTS=1`).

## Verification policy
- Do not claim tests/builds passed unless the command was executed and exit code observed.
- Report environment-limited checks as pending with reason.
- Never fabricate results.

## S2.1 benchmark harness verification (2026-12-08)
- Restore: PASS (dotnet restore LocalAI.Toolkit.sln)
- Build: PASS Debug/Release (dotnet build LocalAI.Toolkit.sln -c Debug --no-restore; -c Release --no-restore)
- Tests (deterministic): PASS
  - LocalAI.Core.Tests: 7 passed
  - LocalAI.Providers.Ollama.Tests (--filter "Category!=Live"): 35 passed
  - LocalAI.Benchmarks.Tests: 10 passed
- CLI help: PASS (dotnet run --project tools/LocalAI.Benchmarks/LocalAI.Benchmarks.csproj -- --help)
- Live compact benchmark (actual, qwen2.5:7b, warm 1 warmup + 2 measured reps): 15 measured, 10 pass / 2 fail / 2 manual review / 1 unsupported / 0 unevaluated / 0 infra / 0 cancelled / 0 timeout. Sanitized summary: docs/benchmarks/2026-12-08-s2.1-qwen2.5-7b-warm-summary.md.
- Live cold probe (actual): verified-cold, load 11287.1309ms, total 12860.3871ms, 4.735 tok/s, pass.
- Infra failure checks (actual): unavailable endpoint -> exit 1, timed-out unevaluated result persisted; missing model -> exit 1, infrastructure failure persisted.
- Exit codes: 0 executed (incl. model-quality failures), 1 infrastructure/execution failure, 2 invalid config, 130 cancelled.

## S3 provider hardening verification (2026-12-08)
- Restore: PASS (`dotnet restore LocalAI.Toolkit.sln`)
- Build: PASS Debug/Release (`dotnet build LocalAI.Toolkit.sln -c Debug --no-restore`; `-c Release --no-restore`)
- Tests (deterministic): PASS
  - `LocalAI.Core.Tests` (Release): 7 passed
  - `LocalAI.Providers.Ollama.Tests` (`--filter "Category!=Live"`, Release): 48 passed
  - `LocalAI.Benchmarks.Tests` (Release): 13 passed
- Live targeted S3 checks (actual, local Ollama, `qwen2.5:7b`): health/readiness ready (version 0.40.21); exact-echo completed (`Local AI operational.`); missing-model readiness reachable/not-ready; unavailable endpoint timeout/unreachable classification; 1ms inference deadline classified timeout; 1ms caller cancellation raised `TaskCanceledException`.
- Limitation: cold unload verification is best-effort via `/api/ps` and may report unverified when model remains listed.

## S3.1 provider reliability review corrections (2026-12-08)
- Restore: PASS (`dotnet restore LocalAI.Toolkit.sln`)
- Build: PASS Debug/Release (`dotnet build LocalAI.Toolkit.sln -c Debug --no-restore`; `-c Release --no-restore`), 0 errors (pre-existing analyzer warnings remain).
- Tests (deterministic, Release): PASS
  - `LocalAI.Core.Tests`: 7 passed
  - `LocalAI.Providers.Ollama.Tests` (`--filter "Category!=Live"`): 57 passed
  - `LocalAI.Benchmarks.Tests`: 15 passed
- Added coverage: exact disposal outcome for active/queued/concurrent admissions, deterministic post-dispose rejection, deferred resource release, caller-cancellation precedence over disposal; health partial failures (inventory failure preserves reachability, malformed version rejected, missing-model category, deadline-before-reachability timeout, caller cancellation); diagnostics completion/length-limited/failed/transport classification + readable enum serialization; benchmark provider-timeout classification/continuation/persisted results and exit code 1 (not 130).
- Live targeted S3.1 checks (actual, local Ollama, `qwen2.5:7b`, temp harness not committed): ready health `0.40.21`; missing-model `ModelUnavailable`; exact-echo completed (`Local AI operational.`); 1ms inference deadline `Timeout`; 1ms caller cancellation `TaskCanceledException`. No full benchmark rerun; no model installs.

## S4 streaming + conversation verification (2026-12-08)
- Restore: PASS (`dotnet restore LocalAI.Toolkit.sln`, local .NET 10 SDK 10.0.100).
- Build: PASS Debug/Release (`dotnet build -c Debug --no-restore`; `-c Release --no-restore`), 0 errors (pre-existing analyzer warnings remain in Release).
- Tests (deterministic, Release, `--filter "Category!=Live"`): PASS
  - `LocalAI.Core.Tests`: 22 passed (7 prior + 15 conversation)
  - `LocalAI.Providers.Ollama.Tests`: 77 passed (57 prior + 20 streaming)
  - `LocalAI.Benchmarks.Tests`: 15 passed
  - Total: 114 passed / 0 failed
- Added coverage (Core conversation): completed-turn commit (user+assistant), length-limited/failed/cancelled/provider-error/no-terminal outcomes, partial content not promoted, user message retained on non-completion, overlap rejection, reset cancels/clears and restores system instruction, conversation isolation, empty-fragment skipping, client metrics (elapsed/first content/first reasoning), missing provider timing, idle default state.
- Added coverage (Ollama streaming): incremental yield before completion (gated stream; no full buffering), `"stream":true` payload, content/reasoning separation, terminal model/status/finish/usage/timing, length-limited, empty-fragment skipping, malformed record, premature EOF, provider `error` record, HTTP error classification, caller cancellation precedence, deadline during stream, deadline while queued (queue-inclusive), early-dispose releases gate + single `early-exit` diagnostic + subsequent request succeeds, provider disposal during stream (`Disposed`), subsequent request after failure, single terminal diagnostic per stream, unenumerated stream acquires no admission, invalid request eager rejection, admission held until enumeration completes, and `IStreamingChatProvider` compatibility.
- Live targeted S4 checks (actual, local Ollama, `qwen2.5:7b`, temp harness not committed): ready health; streamed exact-echo completed (`Local AI operational.`, finish=stop; first-content 15753ms, total 16794ms); follow-up turn recalled phrase via history (promptTokens=77, 4111ms); caller cancellation after first content → conversation `Cancelled`, user retained, assistant not committed, provider diagnostic `chat-stream`/`cancelled`; subsequent conversation completed (`recovered`) confirming gate recovery. Reasoning separation covered deterministically only (baseline model emitted none). No model installs, no Ollama stop, no full benchmark rerun; server-side cancellation not claimed.

## S4.1 streaming and conversation integrity verification (2026-12-09)
- Restore: PASS (`dotnet restore LocalAI.Toolkit.sln`, local .NET 10 SDK 10.0.100).
- Build: PASS Debug/Release (`dotnet build -c Debug --no-restore`; `-c Release --no-restore`), 0 errors (pre-existing analyzer warnings remain in Release).
- Tests (deterministic, Release, `--filter "Category!=Live"`): PASS
  - `LocalAI.Core.Tests`: 35 passed (22 prior + 13 S4.1)
  - `LocalAI.Providers.Ollama.Tests`: 82 passed (77 prior + 5 S4.1)
  - `LocalAI.Benchmarks.Tests`: 15 passed
  - Total: 132 passed / 0 failed
- Added coverage (Core conversation): R01 enumeration-token and combined method/enumerator cancellation with subsequent success; R02 throwing/throwing-`OperationCanceledException` provider disposal classified without commit, state restored, next turn succeeds; R03 provider resources released before terminal, no duplicate terminal/disposal when stopping at terminal, early abandonment cleans up; R04 gated provider cleanup with Reset/Cancel before boundary invalidates completion without commit; R05 active/idle/repeated cancel preserves history/partial output and allows subsequent turns.
- Added coverage (Ollama): R01 enumeration-only cancellation, combined method/enumerator tokens, pre-canceled caller precedence over deadline; disposal regression proving the owned CTS is not disposed while cancellation signaling is still running (resources released only after signaling completes; active operation classifies `Disposed`).
- Live targeted R06 inspection-summary (actual, local Ollama, `qwen2.5:7b`, temp harness not committed): health ready (version `0.40.21`, model available); streaming completed/committed (`finish=stop`; promptTokens=134, completionTokens=45; first-content 24393ms, total 35854ms; load 13041ms). Output preserved 3-bullet Reason/Observations/Result structure, Breaker 12, and "Further electrical evaluation is needed before repair"; no dates or code-compliance claim observed. Manual review remains required for observation-vs-conclusion/completeness; reasoning path still not exercised by the baseline model (KI-004). No model installs, no Ollama stop, no full benchmark rerun.

## S5 conversation persistence verification (2026-12-09)
- Restore: PASS (`dotnet restore LocalAI.Toolkit.sln`, local .NET 10 SDK 10.0.100; EF Core SQLite/Design 10.0.16).
- Build: PASS Debug/Release (`dotnet build -c Debug --no-restore`; `-c Release --no-restore`), 0 errors (pre-existing Release analyzer warnings remain).
- Tests (deterministic, Release, `--filter "Category!=Live"`): PASS
  - `LocalAI.Core.Tests`: 35 passed
  - `LocalAI.Providers.Ollama.Tests`: 82 passed
  - `LocalAI.Benchmarks.Tests`: 15 passed
  - `LocalAI.Storage.Tests`: 14 passed
  - Total: 146 passed / 0 failed
- Added coverage (Storage): create/get/list/rename/delete round trip; persisted metadata/options; ordered turn evidence; failed-turn partial evidence without assistant commit; interrupted recovery; duplicate active-turn/finalize rejection; reset clears turns but keeps metadata/system instruction; persistent create/send/restore history; persistent `ResetAsync`; sync reset rejection; rename; persistent cancellation evidence; finalization failure returns `PersistenceFailed` without promoting assistant content; cancellation during an already-decided successful finalization keeps DB and in-memory history consistent.
- Live targeted S5 checks (actual, local Ollama, `qwen2.5:7b`, temporary SQLite DB and temp harness not committed): ready health `0.40.21`; two turns completed/persisted (`stored`, `ORCHID`); rename persisted; new store/provider restored system + two exchanges; third turn recalled `ORCHID`; an unfinalized turn recovered as `Interrupted` without assistant commit; list returned one conversation with four turns. No model installs, no Ollama stop, no full benchmark rerun.
- Privacy/limitation: SQLite is local but not encrypted at rest by S5; database/WAL/SHM files are gitignored; no content logging or automatic replay/sync.

## S5.1 persistence integrity verification (2026-12-09)
- Deterministic tests (Release, no-build): PASS, 157 passed / 0 failed across Core 35, Ollama 82, Benchmarks 15, Storage 25.
- Coverage includes exclusive ownership and restart recovery, active-turn protection, revision/stale-instance conflicts, begin persistence failure, real SQLite rollback, finalize failure plus explicit recovery, early stream abandonment with partial evidence, reset/finalization coordination, cancellation/disposal races, store disposal during initialization, duplicate commit/finalization rejection, metadata round-trip, conversation isolation, explicit deletion, and architecture boundaries.
- Integrity classification correction: SQLite busy/locked (5/6) is treated as concurrency conflict; constraint/trigger failures (19) remain storage failures and roll back the transaction.
- Required solution-level build was verified after granting the build process access to Windows SDK metadata: Debug and Release both passed with 0 errors. Pre-existing analyzer/style warnings remain in Debug; Release completed with 0 warnings.
- No full benchmark rerun. No new model was installed.
- Live S5.1 isolation/deletion check (actual, 2026-12-09, local Ollama `0.40.21`, model `qwen2.5:7b`, temporary SQLite DB): conversation A prompt=`Reply with the marker ALPHA-ISOLATED and no other marker.` output=`ALPHA-ISOLATED`, model=`qwen2.5:7b`, status=`Completed`, usage=`34/6/40` prompt/completion/total tokens; conversation B prompt=`Reply with the marker BETA-ISOLATED and no other marker.` output=`BETA-ISOLATED`, model=`qwen2.5:7b`, status=`Completed`, usage=`35/6/41`. Both persisted title/model/system metadata; A history contained no B marker and B history contained no A marker. Deleting B left exactly A in the list and B became not found. No new model, Ollama stop, or benchmark rerun.

## S5.2 final persistence consistency verification
- Targeted deterministic regressions pass: restore during another instance's live inference cannot recover the active turn; reset after successful DB finalization does not downgrade the returned committed result; dual abandonment finalization/recovery failure enters `PersistenceFaulted` and recovers explicitly; disposal after turn admission cancels the published turn and rejects new operations; store mutation serialization protects active-turn checks and mutations.
- Full deterministic Release verification passed: 160 passed / 0 failed across Core 35, Ollama 82, Benchmarks 15, and Storage 28. No new live inference was required; S5/S5.1 live evidence is retained. No benchmark rerun or model installation.
- S4.1 inspection evidence could not be reconstructed from the repository/session and is explicitly unavailable beyond the existing recorded evidence.

## S6 configurable AI profile verification
- Storage deterministic profile suite: PASS, 33 passed / 0 failed in Debug, including built-in default creation, CRUD, duplication, default selection/deletion behavior, stale revisions, validation, precedence, JSON round-trip/invalid imports, migration-backed persistence, profile snapshot immutability after edit/delete, and in-memory/persistent profile construction.
- Full solution verification passed: restore; Debug and Release builds with 0 errors; Release deterministic tests 165 passed / 0 failed (Core 35, Ollama 82, Benchmarks 15, Storage 33).
- Live S6 profile verification passed (actual, 2026-12-09, local Ollama `0.40.21`, model `qwen2.5:7b`): Alpha instruction=`Always answer exactly PROFILE_ALPHA.`, Beta instruction=`Always answer exactly PROFILE_BETA.`; identical prompt=`What is your profile marker?`; Alpha output=`PROFILE_ALPHA`, status Completed, settings `temperature=0.1`, `context=4096`, `max_output_tokens=16`, `keep_alive=15m`, usage `25/3/28`; Beta output=`PROFILE_BETA`, status Completed, same settings, usage `26/4/30`. Alpha persisted profile provenance and resolved snapshot (`profileId=bf363e18-233f-43c3-a15a-ddfc279daaab`, revision 0, model `qwen2.5:7b`, instruction/options preserved) and restored with the original instruction after the profile was edited. No model installation or benchmark rerun.
- S6.1 focused verification: Core/Storage Debug builds passed; Storage tests passed 33/33. The solution-level build was blocked in this restricted session by denied Windows SDK metadata access. No new live inference was required; S6 live evidence is retained.
- S6.2 verification: `dotnet restore LocalAI.Toolkit.sln` passed. Approved elevated solution Debug and Release builds passed with 0 errors/0 warnings. Full deterministic Release tests passed 170/170: Core 35, Ollama 82, Benchmarks 15, Storage 38. No new live inference or benchmark rerun.
# S7/S7.1 verification (pending external review)

- Phase A focused tests: model fallback, null host defaults, persistence ownership/recovery regressions.
- WPF deterministic tests: 3 passed (streamed reasoning separation, overlap/cancellation, and explicit profile snapshot selection).
- S7.1 baseline verification: restore passed; Debug and Release solution builds passed with 0 errors; the pre-S7.2 Release deterministic suite passed 176/176 (Core 38, Ollama 82, Benchmarks 15, Storage 38, WPF 3). Interactive results are reported separately and are never inferred.
- Manual verification: both rebuilt hosts exposed interactive windows. Standalone streamed `S7_1_OK` with qwen2.5:7b, showed Reachable/Available, visibly marked a cancelled partial response incomplete, and completed `S7_1_AFTER_CANCEL` afterward. Startup root cause, timings, and unavailable checks are recorded above. KI-007 is resolved for the developer gate; user acceptance remains external review.
# S8.2 verification (pending external review)

- `FinalizationPublication_IsCommittedHistoryAndIdleTogether` uses a controlled finalization barrier and verifies committed assistant history, revision, persisted state, and `Idle` after the authoritative database commit.
- `DisposedDuringFaultedFinalization_ReleasesOwnerForSubsequentRecovery` injects a blocked finalization failure, disposes during the active turn, verifies `PersistenceFaulted`, then restores and recovers the persisted evidence. Exact owner identity protects other live owners.
- `FailedReset_PreservesMemoryAndPersistedHistory` and `CancelledReset_PreservesMemoryAndPersistedHistory` verify that failed or cancelled reset does not publish an uncommitted in-memory mutation or alter persisted history.
- Existing controlled regressions cover active-owner protection and competing reset/finalization operations. No timing-only sleeps or source-text assertions were added.
- Focused S8.2 regressions: 4 passed / 0 failed. Approved elevated restore passed; Debug and Release solution builds passed with 0 errors; full deterministic Release suite passed 191/191 (Core 39, Ollama 83, Benchmarks 15, Storage 43, WPF 11). Existing analyzer/style warnings remain.
- No desktop automation, live inference, benchmark rerun, or model installation was performed for this Core-only slice.

# S8.3 verification (pending external review)

- Operation coordination: `ProfileSelectionIsRejectedDuringGeneration` verifies that a profile replacement is rejected while generation owns the chat operation; `BusyProbeRejectsMutationWithoutQueueingIt` verifies standalone management rejects a busy mutation without queueing it. `SendAsync` now rejects overlapping generation calls explicitly.
- Selection/replacement: `FailedReplacementRetainsExistingSelection` verifies a failed chat replacement leaves the existing selected conversation intact. Standalone replacement selection is published only after chat creation succeeds.
- Profile refresh: `RefreshProfilesDoesNotCreateOrReplaceConversation` verifies profile refresh preserves the active conversation identity and does not create a conversation.
- Deletion/navigation safety: the host captures the deletion target before confirmation and persists deletion before disposing the active chat, so a failed delete retains a usable chat. Refresh-driven selection events are suppressed while the management collection is refreshed.
- Focused WPF/Standalone behavioral tests: 15 passed / 0 failed.
- Approved elevated verification: restore passed; Debug and Release solution builds passed with 0 errors; full deterministic Release suite passed 195/195 (Core 39, Ollama 83, Benchmarks 15, Storage 43, WPF 15). Existing analyzer/style warnings remain.
- Desktop launch was not repeated for S8.3; no result is inferred. User verification of the S8.1 basic launch gap is recorded as PASS: application opens, saved conversations display, and application closes normally. The complete management workflow remains unverified.
- No live inference, benchmark rerun, or model installation was performed.

# S8.4 verification (pending external review)

- Shared coordinator source: `src/LocalAI.Chat.Wpf/OperationCoordinator.cs`. Standalone management and ChatViewModel receive the same instance; replacement leases remain active through host publication and cleanup. Borrowed leases reject foreign and released ownership, and ViewModels observe admission/release/shutdown on the UI context.
- New behavioral coverage: `BorrowedLeasesRejectReleasedAndForeignOwnership`, `ReplacementPublishesUnderSharedOwnershipAndCleansUnpublishedChat`, `CoordinatorStateNotifiesChatAndManagementOnAdmissionAndRelease`, `HostNavigationCallbacksOwnNewConversationAndProfileSelection`, `Settings_RejectsNonFiniteTemperature`, `Settings_RejectsUnsupportedNumericRanges`, and `Settings_InvalidReplacementLeavesExistingFileIntact`. Focused WPF run: 30/30 passed.
- Restore passed. Debug and Release solution builds passed with 0 errors (existing analyzer/style warnings remain). Full deterministic Release suite: **210/210 passed** (Core 39, Ollama 83, Benchmarks 15, Storage 43, WPF 30).
- Release desktop: Standalone opened, displayed persisted conversations, restored saved profile provenance, reported provider reachable/model available for `qwen2.5:7b`, completed the fresh synthetic inspection request, and closed normally. SampleHost launched and closed after Standalone released the exclusive SQLite owner. Running both against the default database concurrently correctly reports the ownership conflict.
- Fresh prompt: `Synthetic isolated inspection: Breaker B-17 is warm, hums faintly, and has no visible damage. Return exactly three concise sections: Observations, Result, Recommendation. State synthetic data and make no repair or code-compliance claims.` Settings shown: model `qwen2.5:7b`, context 4096, max output 2048, temperature 0.1, keep-alive 15m, loopback endpoint, 600s inference deadline. Outcome `Completed`; output: `Observations: Breaker B-17 is warm to the touch and emits a faint hum. There is no visible damage noted. Result: The breaker is operating within expected parameters based on the observed conditions. Recommendation: Continue routine monitoring.` Usage 125 tokens; elapsed 00:00:57.7739143. This records completion and metrics, not factual-quality approval.
- The complete ten-step S8.4 management workflow (two new conversations/switch/restore, two synthetic profiles and edit snapshot, settings restart, cancellation recovery, rename/delete) was not rerun end-to-end in this slice and remains a user acceptance item; no evidence is fabricated.

# S8.3.1 verification (externally accepted)

- Coordinator source: `src/LocalAI.Chat.Wpf/OperationCoordinator.cs`. `LocalAI.Standalone.MainWindow` injects one instance into both `StandaloneViewModel` and its `ChatViewModel`; `SampleHost.MainWindow` creates its own independent instance.
- Admission is atomic and nonqueued. A lease owns generation, navigation, replacement preparation/publication/cleanup, cancellation, and failure release. Shutdown closes admission, cancels the shared token, drains admitted work, and repeated shutdown calls return the same completion task.
- Required behavioral regressions passed 7/7 with the actual composed coordinator and controlled barriers: `GenerationBlocksNavigationThroughTheSharedCoordinator`, `NavigationBlocksGenerationThroughTheSharedCoordinator`, `CompetingReplacementsAreRejectedImmediately`, `ShutdownDuringReplacementCancelsAndPreventsPublication`, `RepeatedShutdownSharesCompletion`, `CancellationReleasesSharedOperationOwnership`, and `FailedOperationReleasesSharedOperationOwnership`.
- Approved elevated restore passed; Debug and Release solution builds passed with 0 errors (existing analyzer/style warnings remain); the full deterministic Release suite passed 202/202 (Core 39, Ollama 83, Benchmarks 15, Storage 43, WPF 22). No desktop or live inference was required.

# S8.1 verification (pending external review)

- Source corrections: new standalone conversations use the selected/default profile plus complete host defaults; persisted configuration remains a snapshot. Navigation and destructive mutations are admitted through the standalone lifecycle gate and use captured IDs. Profile refresh does not rewrite an active conversation. Settings validation is loopback-only and persistence uses atomic same-directory replacement. Both WPF hosts share a single idempotent shutdown task; ChatControl has an explicit readiness refresh.
- Focused deterministic settings tests: 4/4 passed in Debug, including isolated round-trip, invalid JSON, and non-loopback rejection. The accepted Core/Storage persistence regressions remain the foundation-closure evidence; no source-text-only replacement was used.
- Debug solution build: PASS with approved elevated SDK metadata access, 0 errors. Release solution build: PASS, 0 errors. Full deterministic Release suite: PASS, 187/187 (Core 39, Ollama 83, Benchmarks 15, Storage 39, WPF 11).
- Desktop attempt (2026-12-09): both isolated and normal Release Standalone processes were started, but each remained without a top-level window (`MainWindowHandle=0`) and no WPF window appeared in the desktop inventory; no startup log was produced. The required fresh S8.1 workflow and inspection-report inference are therefore unavailable and are not claimed.
# S8.5 cancellation integrity (pending external review)

- Restore passed. Debug and Release solution builds passed with 0 errors; existing analyzer/style warnings remain where applicable.
- Full deterministic Release suite after the S8.5 changes: **214 passed / 0 failed** — Core 41, Ollama 83, Benchmarks 15, Storage 44, WPF 31.
- New controlled regressions: `CancelledTurn_IsExcludedFromSubsequentInferenceRequest`, `LateProviderFragmentsAfterCancellationAreNotPublished`, `RestoredConversation_ExcludesCancelledTurnFromInferenceContext`, and `SendRemainsRejectedUntilCancellationCleanupCompletes`. Fakes capture actual `ChatRequest` boundaries; no prompt/response content is written to diagnostics.
- Root cause confirmed by source tracing and controlled tests: the ViewModel published `Generating` before publishing its per-send CTS, creating a cancellation-admission race, and `ChatConversation` built later requests from display history, replaying cancelled user input. Core also accepted a provider delta after cancellation had been observed. The provider/operation lease was already retained through stream disposal; the failure was not a queued overlap.
- Policy: all user input and available partial assistant evidence remains in display/persisted records. Only the system instruction and completed assistant exchanges (plus legacy records without an outcome) are included in later inference. Cancelled, failed, timed-out, interrupted, length-limited, and persistence-failed exchanges are excluded without deleting history. Restore applies the same rule.
- Live desktop check (actual, qwen2.5:7b, Release Standalone): synthetic long prompt `Begin long synthetic response with unique marker S85_MARKER_A. Repeat the marker many times and continue streaming for a long response.` visibly streamed `S85_MARKER_A`; cancellation produced a separate partial assistant item marked `Incomplete — cancelled`. Recovery prompt `Reply with exactly: S85_RECOVERY_OK` produced a distinct assistant item with exact output `S85_RECOVERY_OK`, and the cancelled stream did not continue. A patched relaunch was attempted to inspect restored partial evidence, but the desktop session exited before the restored item and repeated recovery could be captured; that restore-specific live check remains unverified. Developer observed clean close during the completed run; settings persistence was not retested. No model installation, Ollama stop, benchmark rerun, or live prompt-content logging was performed.
- Live limitation: the desktop surface does not expose raw outgoing message arrays, so request exclusion is evidenced by the controlled captured-request tests rather than by logging live content. Server-side cancellation is not claimed.

## S8.5 addendum: chat message identification

- `ChatMessageItem` now exposes explicit role-derived speaker identity (`You`, `Assistant`, or `Reasoning`) plus nullable model, profile, and persisted timestamp metadata. `ChatControl` binds directly to these properties rather than inferring content.
- User cards are right-aligned with a distinct background; assistant cards are left-aligned; reasoning cards remain separate and visually distinct. Long content wraps in selectable read-only text boxes, and copy remains available.
- Persistent restoration maps `ConversationTurnRecord.CreatedAtUtc`, `CompletedAtUtc`, and `Model` when present. Missing historical metadata remains blank; no values are fabricated. Cancelled/failed partial evidence retains its incomplete status.
- The new presentation regression `MessagePresentationUsesExplicitRoleAndResponseMetadata` passed. WPF tests passed 32/32; full deterministic Release tests passed **215/215** (Core 41, Ollama 83, Benchmarks 15, Storage 44, WPF 32). Debug/Release builds passed with 0 errors. A separate desktop visual acceptance run was not performed for this addendum.

## S9 host context injection

- Restore: PASS in the approved elevated environment.
- Debug/Release solution builds: PASS, 0 errors. Un-elevated build reproduced KI-017 (`MSB4184`, denied access to `C:\Users\AnthonyWintergerst\AppData\Local\Microsoft SDKs`).
- Deterministic Release suite: PASS 227/227: Core 47, Ollama 83, Benchmarks 15, Storage 46, WPF 36.
- New Core regressions: `NoContextPreservesExistingRequestShape`, `ContextIsOrderedAndComposedAfterCompletedHistory`, `RequestContextExpiresAndConversationContextCanBeReplacedOrRemoved`, `ContextSnapshotIsImmutableForCapturedRequest`, `ContextIsIsolatedAcrossConversations`, and `ContextBudgetRejectsOverflowWithoutOmission` (6/6). Storage coverage adds `InjectedContextIsNotPersistedOrReplayedAfterRestore`.
- Request capture verifies deterministic system/history/context/current-input ordering. Context replacement/removal, isolation, in-flight immutability, budget rejection, and persistence exclusion are behavioral tests; no source-text substitutes are used.
- No qwen2.5:7b live inference or desktop context demonstration was run in this verification pass; no live evidence is claimed. SampleHost contains the synthetic HOST_ALPHA/HOST_BETA demonstration for external/manual verification.

## S9.1 host context integrity

- Focused regressions: Core context suite **8/8**, WPF request-scoped send integration **1/1**, and SQLite derived-information persistence **1/1**. The full deterministic Release suite passed **232/232**: Core 50, Ollama 83, Benchmarks 15, Storage 47, WPF 37.
- Coverage includes rendered framing overhead, combined conversation/request budget overflow, null/invalid/duplicate context rejection, reserved-marker escaping, request-context expiration, cancellation/recovery without request-context leakage, WPF forwarding under shared admission, and persistence/replay of assistant-derived marker information without persisting the injected payload.
- Restore and Debug/Release builds passed in the approved elevated environment. The un-elevated SDK metadata access limitation remains KI-017.
- Release SampleHost launched with `qwen2.5:7b`, showed Reachable/Available and HOST_ALPHA/HOST_BETA controls, and completed both synthetic marker checks. With HOST_ALPHA, the exact displayed prompt was `What is the current project marker?`; the output was `The current project marker is "HOST_ALPHA".`, outcome `Completed`, elapsed `00:01:16.3345565`, and displayed usage `315` tokens. With HOST_BETA, the manual entry sequence duplicated the prompt, so the exact submitted prompt was `What is the current project marker?What is the current project marker?`; the output was `The current project marker is \`HOST_BETA\`.`, outcome `Completed`, elapsed `00:00:25.8896157`, and displayed usage `350` tokens. The GUI does not expose raw ChatRequest arrays; deterministic request-capture tests cover exact composition. The app was closed without stopping Ollama.

## S10 headless programmatic AI requests

- Restore passed in the approved elevated environment. Debug and Release solution builds passed with 0 errors; the un-elevated SDK metadata access limitation remains KI-017.
- Deterministic Release suite passed **239/239**: Core 56, Ollama 83, Benchmarks 15, Storage 47, WPF 38. New focused headless Core coverage passed 15/15 and WPF context-clearing coverage passed 1/1.
- Behavioral coverage includes stateless request isolation, profile/default/override resolution, actual request capture, context composition/budget, immutable snapshots, no persistence, streaming/non-streaming outcomes, cancellation/timeout/provider classification, length-limited completion, reasoning separation, borrowed-provider ownership, empty-context handling, and WPF clearing.
- Opt-in live headless run passed through `HeadlessAiService` using local qwen2.5:7b. A: input `Respond with exactly: HEADLESS_OK`; output `HEADLESS_OK`; Completed; 36 prompt / 4 completion tokens; provider total `43200.6185 ms`; wall `43991.3676 ms`. B: synthetic reinforcement observation input; output recommended at least 10 mm bars at spacing not exceeding 600 mm, explicitly caveated as non-code advice; Completed; 69/77 tokens; provider total `36444.9455 ms`; wall `36470.6285 ms`. C: input `What synthetic host marker is authorized for this request?` with request context `HOST_HEADLESS_ALPHA`; output identified `HOST_HEADLESS_ALPHA`; Completed; 123/16 tokens; provider total `21347.0639 ms`; wall `21386.3963 ms`.
- Live results demonstrate execution and request-scoped composition; they do not establish structured-output validation, factual engineering correctness, or general model instruction-following quality. No model installation, persistence, remote dependency, or Ollama shutdown was used.

## S10.1 headless execution lifecycle integrity

- Focused lifecycle regressions passed **12/12** in `HeadlessAiServiceTests`: early abandonment disposal and recovery, cleanup-before-terminal ordering, consumer stop after terminal, cleanup failure downgrade with partial content, cancellation/late-fragment rejection and subsequent recovery, disposed acquisition, malformed EOF, streaming snapshot mutation isolation, and borrowed-provider non-disposal.
- Full deterministic Release suite passed **245/245**: Core 62, Ollama 83, Benchmarks 15, Storage 47, WPF 38. Restore and approved elevated Debug/Release solution builds passed with 0 errors. The un-elevated SDK metadata limitation remains KI-017.
- Corrected opt-in live run through `HeadlessAiService` with qwen2.5:7b: A input `Respond with exactly: HEADLESS_OK`; output `HEADLESS_OK`; Completed; 36 prompt / 4 completion tokens; provider total `1831.8087 ms`; wall `2271.7495 ms`; content-quality flag `True`.
- B system instruction was `Extract only explicitly supplied facts. Do not recommend reinforcement or invent missing information.` Input `Vertical reinforcement consisted of #5 bars spaced at 12 inches on center. State the observed bar size and spacing.` Output `The observed bar size is #5, and the spacing is 12 inches on center.`; Completed; 52/20 tokens; provider total `5755.279 ms`; wall `5761.2326 ms`; content-quality flag `True`. No unsupported addition was observed.
- C input `What synthetic host marker is authorized for this request?` with request context `HOST_HEADLESS_ALPHA`; output identified `HOST_HEADLESS_ALPHA`; Completed; 124/16 tokens; provider total `12392.8308 ms`; wall `12425.4361 ms`; content-quality flag `True`.
- Streaming input `Respond with exactly: HEADLESS_STREAM_OK` produced `HEADLESS_STREAM_OK`; Completed; 37/5 tokens; provider total `2623.4191 ms`; wall `2653.2556 ms`. Subsequent recovery input `Respond with exactly: HEADLESS_RECOVERY_OK` produced `HEADLESS_RECOVERY_OK`; Completed; 38/6 tokens; provider total `2831.2332 ms`; wall `2834.2544 ms`.
- All live checks used synthetic data and qwen2.5:7b. Completion status is treated as infrastructure evidence; content-quality flags are reported separately. No model installation, benchmark rerun, Ollama shutdown, or structured-output claim was made.

## S11.2 exact numeric validation

- Focused structured Core regressions: PASS **11/11** after adding exact exponent equivalence, precision/underflow/overflow rejection, nested unconstrained numeric rejection, duplicate response-property rejection, and typed-deserialization failure coverage. Existing cancellation, timeout, malformed-EOF, and cleanup lifecycle tests remain green.
- Numeric contract exercised by tests: exact normalized decimal values with at most 29 significant digits and scale 0-28; exponent growth is bounded before expansion. Equivalent exponent/decimal forms compare equal; values requiring rounding, underflow, overflow, or unsupported exponent growth are rejected as `InvalidSchema` for schema values or explicit response diagnostics. No provider call occurs for malformed numeric schemas.
- No live inference was run for S11.2; S11.1 qwen2.5:7b A/B/C evidence is retained above and remains valid.
- `LastStreamCleanupFailure` is covered as service-level diagnostic evidence. It is not correlated to a request result; request-correlated cleanup diagnostics remain deferred.
- Final S11.2 verification: Restore PASS; Debug/Release solution builds PASS with 0 errors; full deterministic Release suite PASS **258/258**: Core 74, Ollama 84 plus 4 opt-in live tests skipped, Benchmarks 15, Storage 47 plus 2 opt-in live tests skipped, WPF 38. Existing analyzer warnings remain unchanged.

## S11.1 structured validation integrity

- Restore: PASS. Sequential Debug and Release solution builds: PASS, 0 errors (existing analyzer warnings remain). The first un-elevated full-test attempt reproduced the known Windows SDK metadata access denial; the approved elevated rerun passed.
- Full deterministic Release suite: PASS **255/255**: Core 71, Ollama 84 plus 4 opt-in live tests skipped, Benchmarks 15, Storage 47 plus 2 opt-in live tests skipped, WPF 38. Five added Core regressions cover recursive malformed-keyword/duplicate-property preflight, semantic numeric/object/Unicode validation, response resource outcome preservation, configured-limit rejection, and abandoned cleanup-failure visibility.
- Focused structured Core tests: PASS **8/8**. No new dependency was added.
- Opt-in live structured verification with qwen2.5:7b: A returned `{"marker": "STRUCTURED_OK"}` — Completed/Valid/deserialized, 45 prompt / 9 completion tokens, provider 29190.3625 ms, wall 29526.5645 ms. B returned `#5`, `12`, `inches`, `true` — Completed/Valid/deserialized, 69/34, provider 15876.5533 ms, wall 15881.2209 ms. C used nullable `spacing`, `unit`, and `onCenter` and explicitly requested null for every omitted fact; output was `barSize="#5"`, `spacing=null`, `unit=null`, `onCenter=null` — Completed/Valid/deserialized, 86/31, provider 16490.2608 ms, wall 16503.3908 ms, semantic-quality flag True.
- Live evidence records exact prompts, schemas, outputs, completion/validation/deserialization results, model, usage, and timings. Semantic quality remains separate from validator/infrastructure success. No model installation, benchmark rerun, Ollama shutdown, external schema retrieval, or S12 work occurred.

## S11 structured AI output

- Focused deterministic tests pass **5/5** across Core and Ollama: valid response and typed deserialization, raw malformed/schema-invalid preservation, invalid schema pre-inference, unsupported-provider behavior, length-limited rejection, and native Ollama `format` serialization. An existing lifecycle regression also asserts cleanup-failure evidence preservation.
- Restore passed; sequential Debug/Release solution builds passed with 0 errors. Full deterministic Release suite passed **250/250**: Core 66, Ollama 84, Benchmarks 15, Storage 47, WPF 38. Six opt-in live tests were skipped in that suite.
- Opt-in qwen2.5:7b structured A/B/C completed with Completed/Valid/deserialization success. A output `{"marker": "STRUCTURED_OK"}` (45/9 tokens; provider 38899.7672 ms; wall 39236.3799 ms). B output `{\"barSize\":\"#5\",\"spacing\":12,\"unit\":\"inches\",\"onCenter\":true}` (69/34; provider 16521.6492 ms; wall 16527.4242 ms). C output included `spacing: null` (73/31; provider 13697.1512 ms; wall 13707.9795 ms); model-filled omitted `unit` and `onCenter` are semantic-quality limitations, not validation failures.
# S8.6 verification

- Restore: PASS.
- Debug and Release solution builds: PASS, 0 errors (pre-existing warnings remain).
- Deterministic Release suite: PASS 218/218: Core 41, Ollama 83, Benchmarks 15, Storage 45, WPF 34.
- New/retained coverage includes `PersistentTurnEvidenceUpdatesOnFinalizeRestoreAndReset`, `FailedDeleteBeforeCommitPreservesActiveSelection`, `CommittedDeleteDoesNotRetainDeletedSelectionWhenReplacementFails`, explicit role/metadata presentation, and late-fragment cancellation protection.
- Release Standalone opened. The message surface showed right-aligned user and left-aligned assistant cards, labels, wrapping, model/profile/timestamp metadata, incomplete restored status, fixed-size ellipsis actions, and a native `Copy message` context menu. Clipboard verification copied and pasted the complete short message `what is your primary focus?`.
- Settings save/restart was not rerun through the desktop workflow for S8.6. Existing isolated settings tests remain green; no fresh desktop settings evidence is claimed. SampleHost was not rerun.

# S8.6.1 verification

- Debug and Release solution builds: PASS, 0 errors through the approved elevated environment.
- Deterministic Release suite: PASS 220/220: Core 41, Ollama 83, Benchmarks 15, Storage 45, WPF 36.
- Behavioral coverage: `DeleteReplacementPublishesUnderActiveSharedLease`, `ShutdownDuringDeleteReplacementPreventsPublicationAndReportsCommittedFailure`, precommit deletion preservation, committed deletion replacement failure, and rejected navigation selection restoration.
- An un-elevated build attempt reproduced KI-006's existing `MSB4184` access denial for `C:\Users\AnthonyWintergerst\AppData\Local\Microsoft SDKs`; elevated verification passed without changing permissions or SDK targets.

## S8.6.1 message action styling addendum

- Focused Debug/Release `LocalAI.Chat.Wpf` builds: PASS, 0 errors.
- Focused deterministic WPF tests: PASS 36/36.
- The action uses a native Grid overlay and minimal button template: fixed 26x24 hit area, transparent normal state, three horizontal dots, bubble inset through existing padding, subtle hover/focus feedback, and header-only clearance. Context menu, clipboard, selection, and accessibility bindings are unchanged.

## S12 independent application integration

- Added `SampleHostIntegrationTests`: `Workflow_InitializesIndependentPersistedProjectConversations`, `ContextFor_UsesDistinctProjectMarkers`, `RejectedReview_DoesNotModifySourceObservations`, `Review_RequiresValidatedStructuredResultBeforeAccept`, and `Review_InvalidJson_IsNotPresentedAsApplicationData`.
- Release deterministic suite after S12 changes: PASS **263/263** (Core 74, Ollama 84, Benchmarks 15, Storage 47, WPF 43). Opt-in live tests remain excluded.
- Debug and Release solution builds: PASS, 0 errors through approved elevated execution; existing analyzer warnings remain. The first un-elevated build reproduced the documented SDK metadata access denial.
- No live SampleHost inference or desktop workflow was executed in this slice; qwen2.5:7b live evidence from prior accepted slices is retained and no new live result is claimed.
