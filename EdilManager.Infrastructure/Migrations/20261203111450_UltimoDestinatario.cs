using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EdilManager.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class UltimoDestinatario : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UltimiDestinatari",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Funzione = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Origine = table.Column<int>(type: "INTEGER", nullable: false),
                    RiferimentoId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UltimiDestinatari", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UltimiDestinatari_Funzione",
                table: "UltimiDestinatari",
                column: "Funzione",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UltimiDestinatari");
        }
    }
}
