using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ASideNote.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class UseCitextForIdentityColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Data check: fail loudly (before any change) if any two users, soft-deleted
            // ones included, differ only by letter case in Email or Username. The new
            // citext unique indexes would reject them; resolve those rows by hand first.
            migrationBuilder.Sql(@"
DO $$
DECLARE
    dup_emails integer;
    dup_usernames integer;
BEGIN
    SELECT count(*) INTO dup_emails FROM (
        SELECT lower(""Email"") FROM ""Users"" GROUP BY lower(""Email"") HAVING count(*) > 1
    ) d;
    SELECT count(*) INTO dup_usernames FROM (
        SELECT lower(""Username"") FROM ""Users"" GROUP BY lower(""Username"") HAVING count(*) > 1
    ) d;
    IF dup_emails > 0 OR dup_usernames > 0 THEN
        RAISE EXCEPTION 'UseCitextForIdentityColumns aborted: % email group(s) and % username group(s) differ only by case in ""Users"" (soft-deleted rows included). Resolve them before migrating.', dup_emails, dup_usernames;
    END IF;
END $$;");
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:citext", ",,")
                .Annotation("Npgsql:PostgresExtension:uuid-ossp", ",,")
                .OldAnnotation("Npgsql:PostgresExtension:uuid-ossp", ",,");

            migrationBuilder.AlterColumn<string>(
                name: "Username",
                table: "Users",
                type: "citext",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "Email",
                table: "Users",
                type: "citext",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:uuid-ossp", ",,")
                .OldAnnotation("Npgsql:PostgresExtension:citext", ",,")
                .OldAnnotation("Npgsql:PostgresExtension:uuid-ossp", ",,");

            migrationBuilder.AlterColumn<string>(
                name: "Username",
                table: "Users",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "citext");

            migrationBuilder.AlterColumn<string>(
                name: "Email",
                table: "Users",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "citext");
        }
    }
}
