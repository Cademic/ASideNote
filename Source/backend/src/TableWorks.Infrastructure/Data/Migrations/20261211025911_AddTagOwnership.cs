using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ASideNote.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddTagOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Tags_Name",
                table: "Tags");

            migrationBuilder.AddColumn<Guid>(
                name: "UserId",
                table: "Tags",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            // Backfill: a tag's owners are the users whose notes or index cards use it.
            // - The original tag row goes to its heaviest user (ties broken by UserId).
            // - Every other user of that tag gets their own copy (same Name/Color/CreatedAt),
            //   and that user's NoteTags/IndexCardTags rows are repointed to the copy.
            // - Tags no note or card uses have no determinable owner and are deleted.
            // Names were globally unique before, so (UserId, Name) cannot collide afterwards.
            migrationBuilder.Sql(@"
CREATE TEMP TABLE tag_usage AS
SELECT u.""TagId"", u.""UserId"", count(*) AS uses
FROM (
    SELECT nt.""TagId"", n.""UserId""
    FROM ""NoteTags"" nt JOIN ""Notes"" n ON n.""Id"" = nt.""NoteId""
    UNION ALL
    SELECT ct.""TagId"", c.""UserId""
    FROM ""IndexCardTags"" ct JOIN ""IndexCards"" c ON c.""Id"" = ct.""IndexCardId""
) u
GROUP BY u.""TagId"", u.""UserId"";

CREATE TEMP TABLE tag_owner AS
SELECT DISTINCT ON (""TagId"") ""TagId"", ""UserId""
FROM tag_usage
ORDER BY ""TagId"", uses DESC, ""UserId"";

UPDATE ""Tags"" t SET ""UserId"" = o.""UserId""
FROM tag_owner o WHERE o.""TagId"" = t.""Id"";

CREATE TEMP TABLE tag_split AS
SELECT tu.""TagId"", tu.""UserId"", gen_random_uuid() AS ""NewTagId""
FROM tag_usage tu
JOIN tag_owner o ON o.""TagId"" = tu.""TagId""
WHERE tu.""UserId"" <> o.""UserId"";

INSERT INTO ""Tags"" (""Id"", ""UserId"", ""Name"", ""Color"", ""CreatedAt"")
SELECT s.""NewTagId"", s.""UserId"", t.""Name"", t.""Color"", t.""CreatedAt""
FROM tag_split s JOIN ""Tags"" t ON t.""Id"" = s.""TagId"";

UPDATE ""NoteTags"" nt SET ""TagId"" = s.""NewTagId""
FROM ""Notes"" n, tag_split s
WHERE n.""Id"" = nt.""NoteId"" AND s.""TagId"" = nt.""TagId"" AND s.""UserId"" = n.""UserId"";

UPDATE ""IndexCardTags"" ct SET ""TagId"" = s.""NewTagId""
FROM ""IndexCards"" c, tag_split s
WHERE c.""Id"" = ct.""IndexCardId"" AND s.""TagId"" = ct.""TagId"" AND s.""UserId"" = c.""UserId"";

DELETE FROM ""Tags"" WHERE ""UserId"" = '00000000-0000-0000-0000-000000000000';

DROP TABLE tag_split;
DROP TABLE tag_owner;
DROP TABLE tag_usage;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM ""Tags"" WHERE ""UserId"" = '00000000-0000-0000-0000-000000000000') THEN
        RAISE EXCEPTION 'AddTagOwnership aborted: tags without an owner remain after backfill.';
    END IF;
END $$;");

            migrationBuilder.CreateIndex(
                name: "IX_Tags_UserId_Name",
                table: "Tags",
                columns: new[] { "UserId", "Name" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Tags_Users_UserId",
                table: "Tags",
                column: "UserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Tags_Users_UserId",
                table: "Tags");

            migrationBuilder.DropIndex(
                name: "IX_Tags_UserId_Name",
                table: "Tags");

            // Reverse the per-user split: merge tags that share a Name back into one row
            // (the earliest by CreatedAt, then Id), repoint the joins, and delete the rest,
            // so the global unique index on Name can be restored. Tags deleted in Up because
            // nothing used them cannot be brought back.
            migrationBuilder.Sql(@"
CREATE TEMP TABLE tag_merge AS
SELECT ""Id"" AS ""TagId"",
       first_value(""Id"") OVER (PARTITION BY ""Name"" ORDER BY ""CreatedAt"", ""Id"") AS ""KeepId""
FROM ""Tags"";

DELETE FROM tag_merge WHERE ""TagId"" = ""KeepId"";

INSERT INTO ""NoteTags"" (""NoteId"", ""TagId"", ""CreatedAt"")
SELECT nt.""NoteId"", m.""KeepId"", min(nt.""CreatedAt"")
FROM ""NoteTags"" nt JOIN tag_merge m ON m.""TagId"" = nt.""TagId""
GROUP BY nt.""NoteId"", m.""KeepId""
ON CONFLICT DO NOTHING;

INSERT INTO ""IndexCardTags"" (""IndexCardId"", ""TagId"")
SELECT DISTINCT ct.""IndexCardId"", m.""KeepId""
FROM ""IndexCardTags"" ct JOIN tag_merge m ON m.""TagId"" = ct.""TagId""
ON CONFLICT DO NOTHING;

DELETE FROM ""Tags"" t USING tag_merge m WHERE t.""Id"" = m.""TagId"";

DROP TABLE tag_merge;");

            migrationBuilder.DropColumn(
                name: "UserId",
                table: "Tags");

            migrationBuilder.CreateIndex(
                name: "IX_Tags_Name",
                table: "Tags",
                column: "Name",
                unique: true);
        }
    }
}
