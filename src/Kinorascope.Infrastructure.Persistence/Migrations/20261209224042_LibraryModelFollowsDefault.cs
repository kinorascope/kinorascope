using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// A library still on the old built-in model <c>sonnet</c> follows the default model of the settings from now on — the same model as
    /// long as the default is unchanged, and the default chosen in the settings when it was changed (it reached no library before); another
    /// model stays chosen. Its own migration: the previous one rebuilt the table at its end, after which the column takes an empty value.
    /// </summary>
    public partial class LibraryModelFollowsDefault : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE libraries SET model_alias = NULL WHERE model_alias = 'sonnet';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE libraries SET model_alias = 'sonnet' WHERE model_alias IS NULL;");
        }
    }
}
