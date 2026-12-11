# Independent host integration

S12.2 hardens the S12 composition boundary and separates inference, validation, deserialization, and application proposal publication. The example below is the host-owned composition shape; the host supplies identity, storage, coordinator, and context while reusable Core/Chat contracts remain application-agnostic.

```csharp
var coordinator = new OperationCoordinator();
var store = new SqliteConversationStore(sampleHostDatabasePath);
var provider = new OllamaChatProvider(options);
var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, defaults, identityPath);
await workflow.InitializeAsync(cancellationToken);
var context = workflow.ContextFor(workflow.Projects[0]);
await chat.InitializeAsync(workflow.Projects[0].ConversationId, cancellationToken, lease);
await chat.ReplaceContextAsync(context, lease);
```

The `lease` is the same borrowed `OperationCoordinator.OperationLease` retained by the host through restoration, context assignment, publication, and cleanup. A host can use the same pattern with its own context contracts without accessing private conversation state.

S12 demonstrates application-directed composition in `LocalAI.SampleHost` using public APIs only. The host owns one `OllamaChatProvider`, one `SqliteConversationStore`, one `OperationCoordinator`, one embedded `ChatViewModel`, and one `HeadlessAiService` over the same borrowed provider. The host disposes those resources once, after admission is closed and active operations drain.

## Composition

Persistent project conversations are created from a resolved profile and retain their profile provenance and complete configuration snapshot. Each project has a separate conversation identity and a conversation-scoped synthetic `HostContextItem`; context is never implicitly persisted as a user turn. The host switches the embedded chat to the selected project conversation and refreshes its context.

SampleHost stores its project-to-conversation/profile GUID mapping in a dedicated `identity.json` beside `%LOCALAPPDATA%\\Local AI Toolkit\\SampleHost\\conversations.db`. Display names are presentation only. Malformed or duplicate identity metadata is rejected without resetting the database; legacy S12 demo data is not imported automatically. Observation text, revisions, pending proposals, accepted derived reviews, and active selection are session-only.

The inspection review uses `HeadlessAiService.ExecuteStructuredAsync` with a dedicated synthetic profile, explicit project context, and a bounded JSON Schema. A result is application data only when inference completed, validation is `Valid`, and typed deserialization succeeds. Accept stores the derived review in the selected synthetic project; reject discards it. Neither operation changes the original observation text. Schema validity does not establish engineering accuracy or compliance.

Review and chat operations share the coordinator. Conflicting actions fail immediately; cancellation is preserved. Shutdown closes admission, drains active work, then disposes the chat, store, provider, and coordinator. Provider and storage failures are shown as actionable host errors.

Review proposals are valid only for the same project GUID, exact observation snapshot/revision, and execution identity captured at review start. A new review, source edit, failed/cancelled result, or shutdown clears stale publication. Reject preserves source observations; accept stores derived review data separately. Context is untrusted reference data and does not become privileged system instruction.

## User acceptance procedure

1. Start Ollama with `qwen2.5:7b` already available.
2. Launch `src/LocalAI.SampleHost/bin/Release/net10.0-windows/LocalAI.SampleHost.exe`.
3. Select Project A and Project B; verify the marker and chat history change independently.
4. Edit observations, run Review, inspect the validated JSON preview, then Reject and verify the source text is unchanged. Run again and Accept to retain only the derived result.
5. Send a short project-marker question in each embedded conversation and verify the selected project context.
6. Restart and verify each saved project conversation and profile provenance restore.
7. Start a long chat response, cancel it, send a short follow-up, and verify recovery.
8. Close the window during an operation and verify clean shutdown.

The host is a functional demonstration rather than a production inspection application. It has no automatic report generation, retrieval, agents, tools, or real project data.
