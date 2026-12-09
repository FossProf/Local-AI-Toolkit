using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LocalAI.Storage.Migrations
{
    /// <inheritdoc />
    public partial class AddConversationRevision : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "Revision",
                table: "Conversations",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Revision",
                table: "Conversations");
        }
    }
}
