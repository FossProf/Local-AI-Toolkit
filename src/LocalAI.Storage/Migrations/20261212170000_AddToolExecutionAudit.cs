using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace LocalAI.Storage.Migrations;

[Migration("20261212170000_AddToolExecutionAudit")]
[DbContext(typeof(ConversationDbContext))]
public sealed class AddToolExecutionAudit : Migration
{
    private static readonly string[] AttemptKind = ["AttemptId", "Kind"];
    private static readonly string[] ExecutionSequence = ["ExecutionId", "Sequence"];
    private static readonly string[] ToolSequence = ["ToolId", "Sequence"];
    private static readonly string[] RegistrationSequence = ["RegistryId", "RegistrationId", "Sequence"];
    private static readonly string[] StatusSequence = ["FinalStatus", "Sequence"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ToolAuditEvents",
            columns: table => new
            {
                Sequence = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                RecordId = table.Column<Guid>(type: "TEXT", nullable: false),
                AttemptId = table.Column<Guid>(type: "TEXT", nullable: false),
                ExecutionId = table.Column<Guid>(type: "TEXT", nullable: false),
                InvocationId = table.Column<Guid>(type: "TEXT", nullable: false),
                RegistryId = table.Column<Guid>(type: "TEXT", nullable: false),
                RegistrationId = table.Column<Guid>(type: "TEXT", nullable: false),
                ToolId = table.Column<string>(type: "TEXT", nullable: false),
                ApprovalRequestId = table.Column<Guid>(type: "TEXT", nullable: true),
                EventUtcTicks = table.Column<long>(type: "INTEGER", nullable: false),
                Kind = table.Column<int>(type: "INTEGER", nullable: false),
                AdmissionReason = table.Column<int>(type: "INTEGER", nullable: false),
                HandlerInvoked = table.Column<bool>(type: "INTEGER", nullable: true),
                HandlerCompletion = table.Column<int>(type: "INTEGER", nullable: true),
                HandlerReportedStatus = table.Column<int>(type: "INTEGER", nullable: true),
                OutputValidationApplicable = table.Column<bool>(type: "INTEGER", nullable: true),
                OutputValidationSucceeded = table.Column<bool>(type: "INTEGER", nullable: true),
                FinalStatus = table.Column<int>(type: "INTEGER", nullable: true),
                ErrorKind = table.Column<int>(type: "INTEGER", nullable: true),
                CleanupErrorKind = table.Column<int>(type: "INTEGER", nullable: true),
                ElapsedTicks = table.Column<long>(type: "INTEGER", nullable: true),
                SideEffectsMayHaveOccurred = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_ToolAuditEvents", item => item.Sequence));

        migrationBuilder.CreateIndex("IX_ToolAuditEvents_RecordId", "ToolAuditEvents",
            "RecordId", unique: true);
        migrationBuilder.CreateIndex("IX_ToolAuditEvents_AttemptId_Kind", "ToolAuditEvents",
            AttemptKind, unique: true);
        migrationBuilder.CreateIndex("IX_ToolAuditEvents_AttemptId", "ToolAuditEvents",
            "AttemptId", unique: true, filter: "\"Kind\" <> 0");
        migrationBuilder.CreateIndex("IX_ToolAuditEvents_ExecutionId_Sequence", "ToolAuditEvents",
            ExecutionSequence);
        migrationBuilder.CreateIndex("IX_ToolAuditEvents_ToolId_Sequence", "ToolAuditEvents",
            ToolSequence);
        migrationBuilder.CreateIndex("IX_ToolAuditEvents_RegistryId_RegistrationId_Sequence", "ToolAuditEvents",
            RegistrationSequence);
        migrationBuilder.CreateIndex("IX_ToolAuditEvents_FinalStatus_Sequence", "ToolAuditEvents",
            StatusSequence);
        migrationBuilder.CreateIndex("IX_ToolAuditEvents_EventUtcTicks", "ToolAuditEvents",
            "EventUtcTicks");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("ToolAuditEvents");
    }
}
