using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SecureGate1.Data.Migrations
{
    /// <inheritdoc />
    public partial class EmployeeModuleAndIncidentWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_MfaResetRequests_Method",
                table: "MfaResetRequests");

            migrationBuilder.AddColumn<string>(
                name: "RequestType",
                table: "MfaResetRequests",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: false,
                defaultValue: "OfficerRecovery");

            migrationBuilder.CreateTable(
                name: "SecurityIncidents",
                columns: table => new
                {
                    IncidentId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    IncidentCode = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    EmployeeId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    RelatedAuditEventId = table.Column<long>(type: "bigint", nullable: true),
                    LinkedAlertId = table.Column<long>(type: "bigint", nullable: true),
                    Category = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    ActivityOccurredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Status = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    AssignedOfficerId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    EscalatedByOfficerId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    ResponsibleRole = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    AssessmentOutcome = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    InvestigationNotes = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    ResolutionRemarks = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    RequiredEmployeeAction = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    AdminDecisionNotes = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    AdminActionSummary = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    EscalatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ResolvedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastUpdatedById = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SecurityIncidents", x => x.IncidentId);
                    table.CheckConstraint("CK_SecurityIncidents_Assessment", "[AssessmentOutcome] IN ('None','FalseAlarm','SuspiciousRequiresAction','ConfirmedUnauthorizedAccess')");
                    table.CheckConstraint("CK_SecurityIncidents_Category", "[Category] IN ('UnrecognizedLogin','UnauthorizedAccountAccess','SuspiciousDevice','SuspiciousLoginLocation','OtherSecurityConcern')");
                    table.CheckConstraint("CK_SecurityIncidents_Status", "[Status] IN ('PendingInvestigation','UnderInvestigation','Escalated','ActionRequired','Resolved','ClosedFalseAlarm')");
                    table.ForeignKey(
                        name: "FK_SecurityIncidents_AspNetUsers_AssignedOfficerId",
                        column: x => x.AssignedOfficerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SecurityIncidents_AspNetUsers_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SecurityIncidents_AuthenticationAuditLogs_RelatedAuditEventId",
                        column: x => x.RelatedAuditEventId,
                        principalTable: "AuthenticationAuditLogs",
                        principalColumn: "EventId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SecurityIncidents_SecurityAlerts_LinkedAlertId",
                        column: x => x.LinkedAlertId,
                        principalTable: "SecurityAlerts",
                        principalColumn: "AlertId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "UserSessions",
                columns: table => new
                {
                    SessionId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    IpAddress = table.Column<string>(type: "nvarchar(45)", maxLength: 45, nullable: true),
                    UserAgent = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: true),
                    DeviceName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    BrowserName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    DeviceFingerprint = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastActivityAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    IsRevoked = table.Column<bool>(type: "bit", nullable: false),
                    RevokedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RevokedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    RevocationReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserSessions", x => x.SessionId);
                    table.ForeignKey(
                        name: "FK_UserSessions_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SecurityIncidentHistories",
                columns: table => new
                {
                    HistoryId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    IncidentId = table.Column<long>(type: "bigint", nullable: false),
                    PreviousStatus = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    NewStatus = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    ActionName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ChangedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ChangedByRole = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SecurityIncidentHistories", x => x.HistoryId);
                    table.ForeignKey(
                        name: "FK_SecurityIncidentHistories_AspNetUsers_ChangedByUserId",
                        column: x => x.ChangedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SecurityIncidentHistories_SecurityIncidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "SecurityIncidents",
                        principalColumn: "IncidentId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SecurityNotifications",
                columns: table => new
                {
                    NotificationId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Message = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Category = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Severity = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    LinkUrl = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    RelatedIncidentId = table.Column<long>(type: "bigint", nullable: true),
                    RelatedAuditEventId = table.Column<long>(type: "bigint", nullable: true),
                    IsRead = table.Column<bool>(type: "bit", nullable: false),
                    ReadAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SecurityNotifications", x => x.NotificationId);
                    table.ForeignKey(
                        name: "FK_SecurityNotifications_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SecurityNotifications_SecurityIncidents_RelatedIncidentId",
                        column: x => x.RelatedIncidentId,
                        principalTable: "SecurityIncidents",
                        principalColumn: "IncidentId",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_MfaResetRequests_Method",
                table: "MfaResetRequests",
                sql: "[VerificationMethod] IN ('InPerson','OrganizationRecord','ManagerConfirmation','SelfServiceRequest')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_MfaResetRequests_RequestType",
                table: "MfaResetRequests",
                sql: "[RequestType] IN ('OfficerRecovery','MfaProblem','LostAuthenticator','AccountRecovery','PasswordReset')");

            migrationBuilder.CreateIndex(
                name: "IX_SecurityIncidentHistories_ChangedByUserId",
                table: "SecurityIncidentHistories",
                column: "ChangedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_SecurityIncidentHistories_IncidentId_OccurredAtUtc",
                table: "SecurityIncidentHistories",
                columns: new[] { "IncidentId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SecurityIncidents_AssignedOfficerId",
                table: "SecurityIncidents",
                column: "AssignedOfficerId");

            migrationBuilder.CreateIndex(
                name: "IX_SecurityIncidents_EmployeeId_CreatedAtUtc",
                table: "SecurityIncidents",
                columns: new[] { "EmployeeId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SecurityIncidents_IncidentCode",
                table: "SecurityIncidents",
                column: "IncidentCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SecurityIncidents_LinkedAlertId",
                table: "SecurityIncidents",
                column: "LinkedAlertId");

            migrationBuilder.CreateIndex(
                name: "IX_SecurityIncidents_RelatedAuditEventId",
                table: "SecurityIncidents",
                column: "RelatedAuditEventId");

            migrationBuilder.CreateIndex(
                name: "IX_SecurityIncidents_Status_UpdatedAtUtc",
                table: "SecurityIncidents",
                columns: new[] { "Status", "UpdatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SecurityNotifications_RelatedIncidentId",
                table: "SecurityNotifications",
                column: "RelatedIncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_SecurityNotifications_UserId_IsRead_CreatedAtUtc",
                table: "SecurityNotifications",
                columns: new[] { "UserId", "IsRead", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_UserSessions_UserId_IsRevoked_ExpiresAtUtc",
                table: "UserSessions",
                columns: new[] { "UserId", "IsRevoked", "ExpiresAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SecurityIncidentHistories");

            migrationBuilder.DropTable(
                name: "SecurityNotifications");

            migrationBuilder.DropTable(
                name: "UserSessions");

            migrationBuilder.DropTable(
                name: "SecurityIncidents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_MfaResetRequests_Method",
                table: "MfaResetRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_MfaResetRequests_RequestType",
                table: "MfaResetRequests");

            migrationBuilder.DropColumn(
                name: "RequestType",
                table: "MfaResetRequests");

            migrationBuilder.AddCheckConstraint(
                name: "CK_MfaResetRequests_Method",
                table: "MfaResetRequests",
                sql: "[VerificationMethod] IN ('InPerson','OrganizationRecord','ManagerConfirmation')");
        }
    }
}
