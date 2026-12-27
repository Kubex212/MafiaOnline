using Api.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Api.Migrations
{
    [DbContext(typeof(MafiaDbContext))]
    [Migration("20260915120000_AddLastActivityAtUtc")]
    public partial class AddLastActivityAtUtc : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Idempotent on purpose: databases created before this migration was registered already
            // have the column and index (they used to be added by SQL run at application startup).
            // The server-side default keeps existing rows from being treated as inactive by the cleanup service.
            migrationBuilder.Sql(@"
                ALTER TABLE ""Lobbies""
                ADD COLUMN IF NOT EXISTS ""LastActivityAtUtc"" timestamp with time zone NOT NULL DEFAULT now();
                CREATE INDEX IF NOT EXISTS ""IX_Lobbies_LastActivityAtUtc"" ON ""Lobbies"" (""LastActivityAtUtc"");
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                DROP INDEX IF EXISTS ""IX_Lobbies_LastActivityAtUtc"";
                ALTER TABLE ""Lobbies"" DROP COLUMN IF EXISTS ""LastActivityAtUtc"";
            ");
        }
    }
}
