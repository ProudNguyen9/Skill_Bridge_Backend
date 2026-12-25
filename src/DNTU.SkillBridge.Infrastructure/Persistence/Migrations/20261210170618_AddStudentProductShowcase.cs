using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DNTU.SkillBridge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStudentProductShowcase : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "student_products",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Slug = table.Column<string>(type: "nvarchar(220)", maxLength: 220, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Summary = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    DescriptionJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Category = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    TechStackJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    AuthorType = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    TeamName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    MembersJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Mentor = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Course = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    ClientCompany = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    ClientLogo = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    DemoVideoUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    DemoUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RepoUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    License = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Price = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    PriceNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Rating = table.Column<decimal>(type: "decimal(3,2)", precision: 3, scale: 2, nullable: false),
                    ReviewsCount = table.Column<int>(type: "int", nullable: false),
                    InterestCount = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    FeaturesJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    OutcomesJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    MetricsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    AccentKey = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    CoverImage = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    GalleryImagesJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    SpecsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    DeliverablesJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Score = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_student_products", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_student_products_IsActive_SortOrder",
                table: "student_products",
                columns: new[] { "IsActive", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_student_products_Slug",
                table: "student_products",
                column: "Slug",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "student_products");
        }
    }
}
