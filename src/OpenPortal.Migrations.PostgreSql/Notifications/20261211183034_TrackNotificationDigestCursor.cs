using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenPortal.Migrations.PostgreSql.Notifications
{
    /// <inheritdoc />
    public partial class TrackNotificationDigestCursor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DigestCursorAtUtc",
                table: "NotificationPreferences",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DigestCursorNotificationId",
                table: "NotificationPreferences",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DigestCursorAtUtc",
                table: "NotificationPreferences");

            migrationBuilder.DropColumn(
                name: "DigestCursorNotificationId",
                table: "NotificationPreferences");
        }
    }
}
