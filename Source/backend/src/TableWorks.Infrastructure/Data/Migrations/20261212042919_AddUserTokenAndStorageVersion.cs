using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ASideNote.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddUserTokenAndStorageVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "StorageVersion",
                table: "Users",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TokenVersion",
                table: "Users",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Unconsumed tokens were issued without an address binding; drop them so users just resend.
            migrationBuilder.Sql("DELETE FROM \"EmailVerificationTokens\" WHERE \"ConsumedAt\" IS NULL;");

            migrationBuilder.AddColumn<string>(
                name: "Email",
                table: "EmailVerificationTokens",
                type: "citext",
                nullable: false,
                defaultValue: "");

            // Consumed tokens keep a record of the address they verified.
            migrationBuilder.Sql("UPDATE \"EmailVerificationTokens\" t SET \"Email\" = u.\"Email\" FROM \"Users\" u WHERE u.\"Id\" = t.\"UserId\";");

            // Clamp any drifted negative counters so the check constraint can be added.
            migrationBuilder.Sql("UPDATE \"Users\" SET \"StorageUsedBytes\" = 0 WHERE \"StorageUsedBytes\" < 0;");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Users_StorageUsedBytes_NonNegative",
                table: "Users",
                sql: "\"StorageUsedBytes\" >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Users_StorageUsedBytes_NonNegative",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "StorageVersion",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "TokenVersion",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "Email",
                table: "EmailVerificationTokens");
        }
    }
}
