using LocalAI.Core.Conversation;
using LocalAI.Core.Persistence;
using LocalAI.Providers.Ollama;
using Xunit;

namespace LocalAI.Storage.Tests;

public sealed class ConversationPersistenceLiveTests
{
    [SkippableFact]
    [Trait("Category", "Live")]
    public async Task LiveConversationIsolationAndDeletion_WhenOptedIn()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("LOCALAI_RUN_LIVE_TESTS") == "1",
            "Set LOCALAI_RUN_LIVE_TESTS=1 and run with --filter Category=Live.");

        var directory = Path.Combine(Path.GetTempPath(), "localai-s5-1-live", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, "conversations.db");

        try
        {
            using var store = new SqliteConversationStore(databasePath);
            using var provider = new OllamaChatProvider(new OllamaOptions { DefaultModel = "qwen2.5:7b" });
            using var first = await ChatConversation.CreateAsync(
                provider,
                store,
                new CreateConversationRequest
                {
                    Title = "S5.1 live first",
                    Model = "qwen2.5:7b",
                    SystemInstruction = "Reply briefly and preserve the requested marker."
                });
            using var second = await ChatConversation.CreateAsync(
                provider,
                store,
                new CreateConversationRequest
                {
                    Title = "S5.1 live second",
                    Model = "qwen2.5:7b",
                    SystemInstruction = "Reply briefly and preserve the requested marker."
                });

            var firstResult = await first.SendAsync(
                "Reply with the marker ALPHA-ISOLATED and no other marker.");
            var secondResult = await second.SendAsync(
                "Reply with the marker BETA-ISOLATED and no other marker.");

            var firstRecord = await store.GetConversationAsync(first.ConversationId!.Value);
            var secondRecord = await store.GetConversationAsync(second.ConversationId!.Value);
            Console.WriteLine($"LIVE_FIRST_PROMPT={firstResult.UserMessage}");
            Console.WriteLine($"LIVE_FIRST_OUTPUT={firstResult.CommittedAssistantMessage?.Content}");
            Console.WriteLine($"LIVE_FIRST_MODEL={firstResult.Model}");
            Console.WriteLine($"LIVE_FIRST_STATUS={firstResult.CompletionStatus}");
            Console.WriteLine($"LIVE_FIRST_USAGE={firstResult.Usage}");
            Console.WriteLine($"LIVE_SECOND_PROMPT={secondResult.UserMessage}");
            Console.WriteLine($"LIVE_SECOND_OUTPUT={secondResult.CommittedAssistantMessage?.Content}");
            Console.WriteLine($"LIVE_SECOND_MODEL={secondResult.Model}");
            Console.WriteLine($"LIVE_SECOND_STATUS={secondResult.CompletionStatus}");
            Console.WriteLine($"LIVE_SECOND_USAGE={secondResult.Usage}");
            Console.WriteLine($"LIVE_METADATA_FIRST={firstRecord.Title}|{firstRecord.Model}|{firstRecord.SystemInstruction}|{firstRecord.RequestOptions}");
            Console.WriteLine($"LIVE_METADATA_SECOND={secondRecord.Title}|{secondRecord.Model}|{secondRecord.SystemInstruction}|{secondRecord.RequestOptions}");

            Assert.Equal(ConversationTurnOutcome.Completed, firstResult.Outcome);
            Assert.Equal(ConversationTurnOutcome.Completed, secondResult.Outcome);
            Assert.DoesNotContain("BETA-ISOLATED", first.History.Select(message => message.Content));
            Assert.DoesNotContain("ALPHA-ISOLATED", second.History.Select(message => message.Content));
            Assert.Equal("S5.1 live first", firstRecord.Title);
            Assert.Equal("qwen2.5:7b", firstRecord.Model);
            Assert.Equal("S5.1 live second", secondRecord.Title);
            Assert.Equal("qwen2.5:7b", secondRecord.Model);

            await store.DeleteConversationAsync(second.ConversationId.Value);
            Assert.Single(await store.ListConversationsAsync());
            await Assert.ThrowsAsync<ConversationNotFoundException>(
                () => store.GetConversationAsync(second.ConversationId.Value));
            Assert.Equal(first.ConversationId, (await store.ListConversationsAsync()).Single().Id);
        }
        finally
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
