# AGENTS.md — LocalAI Toolkit

Standing instructions for any agent working in this repository.

## Before work
- Read AGENTS.md and relevant docs in docs/ before implementation.
- Inspect the repository and environment before modifying. Preserve existing user changes.

## Scope and architecture
- Implement the authorized slice only. Do not advance slices without authorization.
- Preserve approved architecture and existing functionality.
- Keep reusable libraries application-agnostic and provider-independent where required.
- No provider-specific logic in LocalAI.Core or LocalAI.Chat.Wpf.
- No application-specific domain logic in reusable libraries.
- Prefer conventional, minimal, maintainable implementations. No unnecessary frameworks or placeholder abstractions.

## Dependencies and security
- No paid/cloud dependencies without authorization.
- No secrets, proprietary company data, or generated build artifacts in Git.
- Never suppress failures or fabricate verification results.

## Verification
- Build and test the affected solution before completion.
- Run (at minimum, when applicable): dotnet --info, dotnet restore, dotnet build -c Debug --no-restore, dotnet build -c Release --no-restore, dotnet test -c Release --no-build.
- Report deviations, blockers, and incomplete work. Distinguish verified results from unexecuted checks.

## Documentation and state
- Update docs/PROJECT_STATE.md, docs/CHANGELOG.md, and affected documentation when work is performed.
- Mark implemented slices pending external review; never self-approve.

## Git and output
- Do not push destructive changes or force-push.
- Commit only when explicitly requested or when the task instructions require it; use normal non-destructive workflow.
- Minimize output verbosity; report results rather than narrating implementation.
