using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using LocalAI.Storage;

#nullable disable

namespace LocalAI.Storage.Migrations;

[Migration("20261209120000_AddAiProfiles")]
[DbContext(typeof(ConversationDbContext))]
public partial class AddAiProfiles : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>("ProfileId", "Conversations", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<long>("ProfileRevision", "Conversations", type: "INTEGER", nullable: true);
        migrationBuilder.CreateTable(
            name: "AiProfiles",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", nullable: false),
                Description = table.Column<string>(type: "TEXT", nullable: true),
                SystemInstruction = table.Column<string>(type: "TEXT", nullable: true),
                Model = table.Column<string>(type: "TEXT", nullable: true),
                OptionsJson = table.Column<string>(type: "TEXT", nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                Revision = table.Column<long>(type: "INTEGER", nullable: false),
                IsDefault = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_AiProfiles", x => x.Id));
        migrationBuilder.CreateIndex("IX_AiProfiles_IsDefault", "AiProfiles", "IsDefault", unique: true, filter: "\"IsDefault\" = 1");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("AiProfiles");
        migrationBuilder.DropColumn("ProfileId", "Conversations");
        migrationBuilder.DropColumn("ProfileRevision", "Conversations");
    }
}
