using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Raven.Api.Data.Migrations
{
    /// <summary>
    /// Merges made before the payload rewrite moved profile versions to the surviving company
    /// and renumbered them, but left the old company ID and version inside ProfileJson. Hydration
    /// rejects such a snapshot, so the company showed no accepted profile (FPT Information System
    /// in the bundled seed). Align the snapshot with its row, as merge does today.
    /// </summary>
    public partial class RepairMergedProfileSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE CompanyProfileVersions
                SET ProfileJson = json_set(ProfileJson, '$.companyId', lower(CompanyId), '$.version', Version)
                WHERE json_valid(ProfileJson)
                  AND (lower(json_extract(ProfileJson, '$.companyId')) <> lower(CompanyId)
                       OR json_extract(ProfileJson, '$.version') <> Version);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The previous values were inconsistent and are not restored.
        }
    }
}
