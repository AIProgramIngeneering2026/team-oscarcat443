using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Oscar.Sla.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class JobAdvice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "job_advice",
                columns: table => new
                {
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    proposal_id = table.Column<Guid>(type: "uuid", nullable: false),
                    advice = table.Column<string>(type: "jsonb", nullable: false),
                    choice = table.Column<string>(type: "text", nullable: true),
                    comment = table.Column<string>(type: "text", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_job_advice", x => x.job_id);
                    table.CheckConstraint("valid_decision", "(choice IS NULL AND comment IS NULL AND decided_at IS NULL) OR (choice IS NOT NULL AND choice IN ('accept','reject') AND comment IS NOT NULL AND length(trim(comment)) > 0 AND decided_at IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_job_advice_jobs_job_id",
                        column: x => x.job_id,
                        principalTable: "jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_job_advice_proposal_id",
                table: "job_advice",
                column: "proposal_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "job_advice");
        }
    }
}
