using DNTU.SkillBridge.Domain.Projects;
using DNTU.SkillBridge.Domain.Showcase;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DNTU.SkillBridge.Infrastructure.Persistence.Configurations;

public sealed class StudentProductConfiguration : IEntityTypeConfiguration<StudentProduct>
{
    public void Configure(EntityTypeBuilder<StudentProduct> builder)
    {
        builder.ToTable("student_products");
        builder.HasKey(entity => entity.Id);
        builder.Property(entity => entity.ProjectId);
        builder.Property(entity => entity.IsPublished).HasDefaultValue(true).IsRequired();
        builder.Property(entity => entity.IsFeatured).HasDefaultValue(false).IsRequired();
        builder.Property(entity => entity.PublicWikiShareId).HasMaxLength(100);
        builder.Property(entity => entity.Slug).HasMaxLength(220).IsRequired();
        builder.Property(entity => entity.Title).HasMaxLength(300).IsRequired();
        builder.Property(entity => entity.Summary).HasMaxLength(1000).IsRequired();
        builder.Property(entity => entity.Category).HasMaxLength(100).IsRequired();
        builder.Property(entity => entity.AuthorType).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(entity => entity.License).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(entity => entity.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(entity => entity.TeamName).HasMaxLength(200);
        builder.Property(entity => entity.Mentor).HasMaxLength(200);
        builder.Property(entity => entity.Course).HasMaxLength(300);
        builder.Property(entity => entity.ClientCompany).HasMaxLength(300);
        builder.Property(entity => entity.ClientLogo).HasMaxLength(500);
        builder.Property(entity => entity.DemoVideoUrl).HasMaxLength(500);
        builder.Property(entity => entity.DemoUrl).HasMaxLength(500);
        builder.Property(entity => entity.RepoUrl).HasMaxLength(500);
        builder.Property(entity => entity.Price).HasPrecision(18, 2);
        builder.Property(entity => entity.PriceNote).HasMaxLength(500);
        builder.Property(entity => entity.Rating).HasPrecision(3, 2);
        builder.Property(entity => entity.AccentKey).HasMaxLength(50);
        builder.Property(entity => entity.CoverImage).HasMaxLength(500);
        builder.Property(entity => entity.Score).HasMaxLength(100);
        builder.Property(entity => entity.DescriptionJson).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(entity => entity.TechStackJson).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(entity => entity.MembersJson).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(entity => entity.FeaturesJson).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(entity => entity.OutcomesJson).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(entity => entity.MetricsJson).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(entity => entity.GalleryImagesJson).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(entity => entity.SpecsJson).HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(entity => entity.DeliverablesJson).HasColumnType("nvarchar(max)").IsRequired();
        builder.HasIndex(entity => entity.Slug).IsUnique();
        builder.HasIndex(entity => entity.ProjectId).IsUnique().HasFilter("[ProjectId] IS NOT NULL");
        builder.HasIndex(entity => new { entity.IsActive, entity.SortOrder });
        builder.HasOne<Project>()
            .WithMany()
            .HasForeignKey(entity => entity.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class StudentProductInquiryConfiguration : IEntityTypeConfiguration<StudentProductInquiry>
{
    public void Configure(EntityTypeBuilder<StudentProductInquiry> builder)
    {
        builder.ToTable("student_product_inquiries");
        builder.HasKey(entity => entity.Id);
        builder.Property(entity => entity.ProjectId).IsRequired();
        builder.Property(entity => entity.ProductSlug).HasMaxLength(220).IsRequired();
        builder.Property(entity => entity.ProductTitle).HasMaxLength(300).IsRequired();
        builder.Property(entity => entity.Intent).HasMaxLength(40).IsRequired();
        builder.Property(entity => entity.FullName).HasMaxLength(150).IsRequired();
        builder.Property(entity => entity.Company).HasMaxLength(200).IsRequired();
        builder.Property(entity => entity.Email).HasMaxLength(320).IsRequired();
        builder.Property(entity => entity.Message).HasMaxLength(2000);
        builder.Property(entity => entity.Status).HasMaxLength(30).IsRequired();
        builder.HasIndex(entity => new { entity.ProjectId, entity.CreatedAt });
        builder.HasIndex(entity => new { entity.ProductSlug, entity.CreatedAt });
        builder.HasOne<Project>()
            .WithMany()
            .HasForeignKey(entity => entity.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
