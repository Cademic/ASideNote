using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ASideNote.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddRefreshTokenFamily : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "FamilyId",
                table: "RefreshTokens",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "ReplacedByTokenId",
                table: "RefreshTokens",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RevokedReason",
                table: "RefreshTokens",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            // Backfill:
            // 1. ReplacedByTokenId from the existing ReplacedByTokenHash link.
            // 2. FamilyId = Id of the first token in each existing rotation chain
            //    (a token with no predecessor is its own family root).
            migrationBuilder.Sql(@"
UPDATE ""RefreshTokens"" rt SET ""ReplacedByTokenId"" = nxt.""Id""
FROM ""RefreshTokens"" nxt
WHERE rt.""ReplacedByTokenHash"" IS NOT NULL AND nxt.""TokenHash"" = rt.""ReplacedByTokenHash"";

WITH RECURSIVE chain AS (
    SELECT r.""Id"", r.""Id"" AS ""RootId"", r.""ReplacedByTokenId""
    FROM ""RefreshTokens"" r
    WHERE NOT EXISTS (SELECT 1 FROM ""RefreshTokens"" p WHERE p.""ReplacedByTokenId"" = r.""Id"")
    UNION
    SELECT nxt.""Id"", c.""RootId"", nxt.""ReplacedByTokenId""
    FROM chain c JOIN ""RefreshTokens"" nxt ON nxt.""Id"" = c.""ReplacedByTokenId""
)
UPDATE ""RefreshTokens"" rt SET ""FamilyId"" = c.""RootId""
FROM chain c WHERE c.""Id"" = rt.""Id"";

UPDATE ""RefreshTokens"" SET ""FamilyId"" = ""Id""
WHERE ""FamilyId"" = '00000000-0000-0000-0000-000000000000';");

            migrationBuilder.CreateIndex(
                name: "IX_RefreshTokens_FamilyId",
                table: "RefreshTokens",
                column: "FamilyId");

            migrationBuilder.CreateIndex(
                name: "IX_RefreshTokens_ReplacedByTokenId",
                table: "RefreshTokens",
                column: "ReplacedByTokenId");

            migrationBuilder.AddForeignKey(
                name: "FK_RefreshTokens_RefreshTokens_ReplacedByTokenId",
                table: "RefreshTokens",
                column: "ReplacedByTokenId",
                principalTable: "RefreshTokens",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_RefreshTokens_RefreshTokens_ReplacedByTokenId",
                table: "RefreshTokens");

            migrationBuilder.DropIndex(
                name: "IX_RefreshTokens_FamilyId",
                table: "RefreshTokens");

            migrationBuilder.DropIndex(
                name: "IX_RefreshTokens_ReplacedByTokenId",
                table: "RefreshTokens");

            migrationBuilder.DropColumn(
                name: "FamilyId",
                table: "RefreshTokens");

            migrationBuilder.DropColumn(
                name: "ReplacedByTokenId",
                table: "RefreshTokens");

            migrationBuilder.DropColumn(
                name: "RevokedReason",
                table: "RefreshTokens");
        }
    }
}
