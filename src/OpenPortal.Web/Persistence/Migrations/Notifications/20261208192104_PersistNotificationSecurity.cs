using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenPortal.Web.Persistence.Migrations.Notifications
{
    /// <inheritdoc />
    public partial class PersistNotificationSecurity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsSecurity",
                table: "Notifications",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql("""
                UPDATE "Notifications"
                SET "IsSecurity" = TRUE
                WHERE "Type" IN (
                    'account.administrator_granted', 'account.email_changed', 'account.external_login_added',
                    'account.impersonated', 'account.new_sign_in', 'account.password_reset', 'account.two_factor_reset'
                );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsSecurity",
                table: "Notifications");
        }
    }
}
