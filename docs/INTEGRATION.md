# Independent host integration

S12 demonstrates application-directed composition in `LocalAI.SampleHost` using public APIs only. The host owns one `OllamaChatProvider`, one `SqliteConversationStore`, one `OperationCoordinator`, one embedded `ChatViewModel`, and one `HeadlessAiService` over the same borrowed provider. The host disposes those resources once, after admission is closed and active operations drain.

## Composition

Persistent project conversations are created from a resolved profile and retain their profile provenance and complete configuration snapshot. Each project has a separate conversation identity and a conversation-scoped synthetic `HostContextItem`; context is never implicitly persisted as a user turn. The host switches the embedded chat to the selected project conversation and refreshes its context.

The inspection review uses `HeadlessAiService.ExecuteStructuredAsync` with a dedicated synthetic profile, explicit project context, and a bounded JSON Schema. A result is application data only when inference completed, validation is `Valid`, and typed deserialization succeeds. Accept stores the derived review in the selected synthetic project; reject discards it. Neither operation changes the original observation text. Schema validity does not establish engineering accuracy or compliance.

Review and chat operations share the coordinator. Conflicting actions fail immediately; cancellation is preserved. Shutdown closes admission, drains active work, then disposes the chat, store, provider, and coordinator. Provider and storage failures are shown as actionable host errors.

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
