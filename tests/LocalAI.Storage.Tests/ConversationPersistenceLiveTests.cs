using LocalAI.Core.Conversation;
using LocalAI.Core.Persistence;
using LocalAI.Core.Profiles;
using LocalAI.Core.Models;
using LocalAI.Providers.Ollama;
using Xunit;

namespace LocalAI.Storage.Tests;

public sealed class ConversationPersistenceLiveTests
{
    [SkippableFact]
    [Trait("Category", "Live")]
    public async Task LiveProfiles_DistinguishIdenticalPromptAndRestoreSnapshot_WhenOptedIn()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("LOCALAI_RUN_LIVE_TESTS") == "1",
            "Set LOCALAI_RUN_LIVE_TESTS=1 and run with --filter Category=Live.");

        var directory = Path.Combine(Path.GetTempPath(), "localai-s6-live", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var store = new SqliteConversationStore(Path.Combine(directory, "profiles.db"));
            using var provider = new OllamaChatProvider(new OllamaOptions { DefaultModel = "qwen2.5:7b" });
            await store.InitializeAsync();
            var alpha = await store.CreateProfileAsync(new CreateAiProfileRequest
            {
                Name = "S6 Alpha", SystemInstruction = "Always answer exactly PROFILE_ALPHA.", Model = "qwen2.5:7b",
                Options = new ChatRequestOptions { Temperature = 0.1, ContextWindow = 4096, MaxOutputTokens = 16, KeepAlive = TimeSpan.FromMinutes(15) }
            });
            var beta = await store.CreateProfileAsync(new CreateAiProfileRequest
            {
                Name = "S6 Beta", SystemInstruction = "Always answer exactly PROFILE_BETA.", Model = "qwen2.5:7b",
                Options = new ChatRequestOptions { Temperature = 0.1, ContextWindow = 4096, MaxOutputTokens = 16, KeepAlive = TimeSpan.FromMinutes(15) }
            });
            var defaults = new ProfileResolutionDefaults
            {
                Model = "qwen2.5:7b",
                Options = new ChatRequestOptions { Temperature = 0.1, ContextWindow = 4096, MaxOutputTokens = 16, KeepAlive = TimeSpan.FromMinutes(15) }
            };
            using var alphaConversation = await ChatConversation.CreateFromProfileAsync(provider, store, store, alpha.Id, providerDefaults: defaults);
            using var betaConversation = await ChatConversation.CreateFromProfileAsync(provider, store, store, beta.Id, providerDefaults: defaults);
            const string prompt = "What is your profile marker?";
            var alphaResult = await alphaConversation.SendAsync(prompt);
            var betaResult = await betaConversation.SendAsync(prompt);
            Console.WriteLine($"S6_ALPHA_INSTRUCTION={alpha.SystemInstruction}");
            Console.WriteLine($"S6_ALPHA_PROMPT={prompt}");
            Console.WriteLine($"S6_ALPHA_OUTPUT={alphaResult.CommittedAssistantMessage?.Content}");
            Console.WriteLine($"S6_ALPHA_SETTINGS={alpha.Options}");
            Console.WriteLine($"S6_ALPHA_USAGE={alphaResult.Usage}");
            Console.WriteLine($"S6_BETA_INSTRUCTION={beta.SystemInstruction}");
            Console.WriteLine($"S6_BETA_PROMPT={prompt}");
            Console.WriteLine($"S6_BETA_OUTPUT={betaResult.CommittedAssistantMessage?.Content}");
            Console.WriteLine($"S6_BETA_SETTINGS={beta.Options}");
            Console.WriteLine($"S6_BETA_USAGE={betaResult.Usage}");
            Assert.Equal(ConversationTurnOutcome.Completed, alphaResult.Outcome);
            Assert.Equal(ConversationTurnOutcome.Completed, betaResult.Outcome);
            Assert.Contains("PROFILE_ALPHA", alphaResult.CommittedAssistantMessage?.Content, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("PROFILE_BETA", betaResult.CommittedAssistantMessage?.Content, StringComparison.OrdinalIgnoreCase);

            var alphaRecord = await store.GetConversationAsync(alphaConversation.ConversationId!.Value);
            await store.UpdateProfileAsync(alpha.Id, alpha.Revision, new UpdateAiProfileRequest
            {
                Name = "S6 Alpha Edited", SystemInstruction = "Changed later.", Model = "qwen2.5:7b", Options = alpha.Options
            });
            using var restored = await ChatConversation.RestoreAsync(provider, store, alphaRecord.Id);
            Assert.Equal(alpha.SystemInstruction, restored.History.First().Content);
            Assert.Equal(alphaRecord.ProfileId, restored.ProfileId);
            Console.WriteLine($"S6_RESTORED_METADATA={alphaRecord.ProfileId}|{alphaRecord.ProfileRevision}|{alphaRecord.Model}|{alphaRecord.SystemInstruction}|{alphaRecord.RequestOptions}");
        }
        finally
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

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
