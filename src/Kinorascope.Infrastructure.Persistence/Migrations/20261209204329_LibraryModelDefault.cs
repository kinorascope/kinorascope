using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kinorascope.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// A library's model may follow the default model of the settings (an empty <c>model_alias</c>). The libraries still on the old
    /// built-in model <c>sonnet</c> are moved to the default by the next migration, <c>LibraryModelFollowsDefault</c>: on SQLite this
    /// column change rebuilds the table at the end of the migration, so an update written here ran on the old table, where the column
    /// still refused an empty value — it failed on every database with a library on <c>sonnet</c>.
    /// </summary>
    public partial class LibraryModelDefault : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "model_alias",
                table: "libraries",
                type: "TEXT",
                maxLength: 100,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 100);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE libraries SET model_alias = 'sonnet' WHERE model_alias IS NULL;");

            migrationBuilder.AlterColumn<string>(
                name: "model_alias",
                table: "libraries",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 100,
                oldNullable: true);
        }
    }
}
