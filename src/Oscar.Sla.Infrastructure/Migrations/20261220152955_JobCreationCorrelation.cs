using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Oscar.Sla.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class JobCreationCorrelation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "creation_correlation_id",
                table: "jobs",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "creation_correlation_id",
                table: "jobs");
        }
    }
}
