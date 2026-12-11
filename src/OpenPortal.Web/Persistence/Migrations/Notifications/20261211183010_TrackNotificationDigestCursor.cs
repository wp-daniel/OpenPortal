using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenPortal.Web.Persistence.Migrations.Notifications
{
    /// <inheritdoc />
    public partial class TrackNotificationDigestCursor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "DigestCursorAtUtc",
                table: "NotificationPreferences",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DigestCursorNotificationId",
                table: "NotificationPreferences",
                type: "TEXT",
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
