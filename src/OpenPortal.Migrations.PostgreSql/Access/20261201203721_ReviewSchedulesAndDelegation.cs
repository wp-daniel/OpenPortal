using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenPortal.Migrations.PostgreSql.Access
{
    /// <inheritdoc />
    public partial class ReviewSchedulesAndDelegation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Preserve effective access for groups already granted the former full Users page.
            migrationBuilder.Sql("""
                INSERT INTO "PageGroupGrants" ("PageKey", "GroupId", "GrantedAtUtc")
                SELECT actions."PageKey", legacy."GroupId", legacy."GrantedAtUtc"
                FROM "PageGroupGrants" AS legacy
                CROSS JOIN (SELECT 'users.manage' AS "PageKey"
                            UNION ALL SELECT 'users.invite'
                            UNION ALL SELECT 'users.sessions'
                            UNION ALL SELECT 'users.credentials'
                            UNION ALL SELECT 'users.mfa'
                            UNION ALL SELECT 'users.export'
                            UNION ALL SELECT 'users.delete'
                            UNION ALL SELECT 'users.access') AS actions
                WHERE legacy."PageKey" = 'users'
                ON CONFLICT ("PageKey", "GroupId") DO NOTHING;
                """);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExpiryReminderSentAtUtc",
                table: "ApplicationUserGrants",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ReminderSentAtUtc",
                table: "AccessReviews",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AccessReviewSchedules",
                columns: table => new
                {
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerGroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    IntervalDays = table.Column<int>(type: "integer", nullable: false),
                    DueDays = table.Column<int>(type: "integer", nullable: false),
                    NextRunAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Revision = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccessReviewSchedules", x => x.ApplicationId);
                    table.ForeignKey(
                        name: "FK_AccessReviewSchedules_Applications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "Applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AccessReviewSchedules_Groups_OwnerGroupId",
                        column: x => x.OwnerGroupId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AccessReviewSchedules_NextRunAtUtc",
                table: "AccessReviewSchedules",
                column: "NextRunAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AccessReviewSchedules_OwnerGroupId",
                table: "AccessReviewSchedules",
                column: "OwnerGroupId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "PageGroupGrants"
                WHERE "PageKey" IN ('users.manage', 'users.invite', 'users.sessions', 'users.credentials',
                                    'users.mfa', 'users.export', 'users.delete', 'users.access');
                """);

            migrationBuilder.DropTable(
                name: "AccessReviewSchedules");

            migrationBuilder.DropColumn(
                name: "ExpiryReminderSentAtUtc",
                table: "ApplicationUserGrants");

            migrationBuilder.DropColumn(
                name: "ReminderSentAtUtc",
                table: "AccessReviews");
        }
    }
}
