using System.Text;
using DNTU.SkillBridge.Application.Files;

namespace DNTU.SkillBridge.UnitTests;

public sealed class SecurityHardeningUnitTests
{
    [Theory]
    [InlineData("photo.jpg", "image/jpeg")]
    [InlineData("photo.jpeg", "image/jpeg")]
    [InlineData("avatar.png", "image/png")]
    [InlineData("banner.webp", "image/webp")]
    [InlineData("anim.gif", "image/gif")]
    [InlineData("resume.pdf", "application/pdf")]
    [InlineData("report.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [InlineData("sheet.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [InlineData("deck.pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation")]
    [InlineData("bundle.zip", "application/zip")]
    [InlineData("notes.txt", "text/plain")]
    [InlineData("data.csv", "text/csv")]
    public void DirectFileUploadPolicy_AllowsSafeExtensions(string fileName, string expectedMime)
    {
        var ok = DirectFileUploadPolicy.TryValidateMetadata(fileName, null, 1024, out var mime, out var error);

        Assert.True(ok);
        Assert.Equal(expectedMime, mime);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("evil.html")]
    [InlineData("evil.htm")]
    [InlineData("vector.svg")]
    [InlineData("payload.js")]
    [InlineData("payload.xhtml")]
    [InlineData("config.xml")]
    [InlineData("shell.ps1")]
    [InlineData("run.exe")]
    public void DirectFileUploadPolicy_RejectsDangerousExtensions(string fileName)
    {
        var ok = DirectFileUploadPolicy.TryValidateMetadata(fileName, null, 1024, out _, out var error);

        Assert.False(ok);
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("../secret.png")]
    [InlineData("uploads/../../secret.png")]
    [InlineData("C:/Windows/win.png")]
    [InlineData("C:\\Windows\\win.png")]
    [InlineData("uploads/mismatch.jpg")]
    [InlineData("/leading/slash.png")]
    public void DirectFileUploadPolicy_RejectsUnsafeOrMismatchedStorageKeys(string storageKey)
    {
        var ok = DirectFileUploadPolicy.TryValidateMetadata("valid.png", storageKey, 1024, out _, out _);

        Assert.False(ok);
    }

    [Fact]
    public void DirectFileUploadPolicy_RejectsOversizedImages()
    {
        var ok = DirectFileUploadPolicy.TryValidateMetadata("big.png", null, DirectFileUploadPolicy.MaxImageBytes + 1, out _, out _);

        Assert.False(ok);
    }

    [Fact]
    public void DirectFileUploadPolicy_ValidatesMagicBytesAndRejectsSpoofedFiles()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00];
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0];
        byte[] webp = "RIFF\x00\x00\x00\x00WEBP"u8.ToArray();
        byte[] gif = "GIF89a\x01\x00"u8.ToArray();
        byte[] pdf = "%PDF-1.7\n"u8.ToArray();
        byte[] zip = [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00];
        byte[] ole = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
        byte[] txt = Encoding.UTF8.GetBytes("hello,world\n1,2");
        byte[] htmlInTxt = Encoding.UTF8.GetBytes("  <html><script>alert(1)</script></html>");
        byte[] svgInTxt = Encoding.UTF8.GetBytes("<svg onload=alert(1)>");
        byte[] fakePng = Encoding.UTF8.GetBytes("<script>alert(1)</script>");

        Assert.True(DirectFileUploadPolicy.TryValidateSignature(".png", png));
        Assert.True(DirectFileUploadPolicy.TryValidateSignature(".jpg", jpeg));
        Assert.True(DirectFileUploadPolicy.TryValidateSignature(".webp", webp));
        Assert.True(DirectFileUploadPolicy.TryValidateSignature(".gif", gif));
        Assert.True(DirectFileUploadPolicy.TryValidateSignature(".pdf", pdf));
        Assert.True(DirectFileUploadPolicy.TryValidateSignature(".docx", zip));
        Assert.True(DirectFileUploadPolicy.TryValidateSignature(".doc", ole));
        Assert.True(DirectFileUploadPolicy.TryValidateSignature(".csv", txt));

        Assert.False(DirectFileUploadPolicy.TryValidateSignature(".png", fakePng));
        Assert.False(DirectFileUploadPolicy.TryValidateSignature(".pdf", fakePng));
        Assert.False(DirectFileUploadPolicy.TryValidateSignature(".txt", htmlInTxt));
        Assert.False(DirectFileUploadPolicy.TryValidateSignature(".csv", svgInTxt));
    }
}
