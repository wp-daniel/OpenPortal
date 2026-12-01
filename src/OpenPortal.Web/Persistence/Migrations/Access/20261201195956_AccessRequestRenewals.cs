using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenPortal.Web.Persistence.Migrations.Access
{
    /// <inheritdoc />
    public partial class AccessRequestRenewals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "RenewalOfExpiresAtUtc",
                table: "AccessRequests",
                type: "INTEGER",
                nullable: true);

            // Older versions could create duplicate pending requests concurrently. Keep the oldest in the
            // queue and close the duplicates in history before enforcing uniqueness. SQLite stores UTC ticks.
            migrationBuilder.Sql("""
                WITH "PendingRequests" AS (
                    SELECT "Id", ROW_NUMBER() OVER (
                        PARTITION BY "UserId", "ApplicationId" ORDER BY "CreatedAtUtc", "Id"
                    ) AS "Position"
                    FROM "AccessRequests"
                    WHERE "Status" = 'Pending'
                )
                UPDATE "AccessRequests"
                SET "Status" = 'Cancelled', "DecidedAtUtc" = unixepoch() * 10000000 + 621355968000000000
                WHERE "Id" IN (SELECT "Id" FROM "PendingRequests" WHERE "Position" > 1);
                """);

            migrationBuilder.CreateIndex(
                name: "UX_AccessRequests_PendingUserApplication",
                table: "AccessRequests",
                columns: new[] { "UserId", "ApplicationId" },
                unique: true,
                filter: "\"Status\" = 'Pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_AccessRequests_PendingUserApplication",
                table: "AccessRequests");

            migrationBuilder.DropColumn(
                name: "RenewalOfExpiresAtUtc",
                table: "AccessRequests");
        }
    }
}
