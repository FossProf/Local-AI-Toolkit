namespace LocalAI.Storage;

public sealed record SqliteConversationStoreOptions
{
    public string DatabasePath { get; init; } = DefaultDatabasePath;

    public static string DefaultDatabasePath
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(root))
            {
                root = Path.GetTempPath();
            }

            return Path.Combine(root, "LocalAI Toolkit", "conversations.db");
        }
    }
}
