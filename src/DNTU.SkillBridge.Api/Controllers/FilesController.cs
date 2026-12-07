using System.Text.RegularExpressions;
using Asp.Versioning;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Application.Files;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DNTU.SkillBridge.Api.Controllers;

[ApiController]
[Tags("Files")]
[Produces("application/json")]
public sealed class FilesController(
    IFileStorage fileStorage,
    IFileService fileService,
    ICurrentUser currentUser,
    ISignedMediaUrlService signedMediaUrlService) : ControllerBase
{
    /// <summary>
    /// Lấy danh sách files từ S3/Filebase bucket hoặc thông tin chi tiết một file nếu truyền key.
    /// </summary>
    [HttpGet("/files")]
    [HttpGet("api/v1/files")]
    [Authorize(Roles = "ADMIN,SUPER_ADMIN")]
    [ProducesResponseType(typeof(IReadOnlyList<StorageItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFiles(
        [FromQuery] string? prefix = null,
        [FromQuery] string? key = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(key))
            {
                var meta = await fileStorage.GetMetadataAsync(key, cancellationToken);
                var downloadUrl = await fileStorage.CreateDownloadUrlAsync(key, TimeSpan.FromHours(1), cancellationToken);
                return Ok(new
                {
                    key,
                    url = downloadUrl.ToString(),
                    metadata = meta
                });
            }

            var items = await fileStorage.ListObjectsAsync(prefix, cancellationToken);
            return Ok(items);
        }
        catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new
            {
                success = false,
                message = $"Lỗi khi truy xuất files từ Filebase: {ex.Message}"
            });
        }
    }

    /// <summary>
    /// Xem / tải ảnh trực tiếp (ưu tiên trả stream nội bộ nếu lưu local để không lỗi proxy/CORS, hoặc chuyển hướng signed URL nếu dùng S3).
    /// </summary>
    [HttpGet("/files/view")]
    [HttpGet("api/v1/files/view")]
    [AllowAnonymous]
    public async Task<IActionResult> ViewFile(
        [FromQuery] string key,
        [FromQuery] string? sig = null,
        [FromQuery] long? exp = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return BadRequest(new { message = "Key không hợp lệ." });
        }

        var cleanKey = key.TrimStart('/').Replace('\\', '/');
        if (cleanKey.Contains("..", StringComparison.Ordinal))
        {
            return BadRequest(new { message = "Key không hợp lệ." });
        }

        var isPrivate = SignedMediaUrlHelper.IsPrivateMediaKey(cleanKey);
        if (isPrivate)
        {
            var normalizedPrivate = SignedMediaUrlHelper.NormalizeStorageKey(cleanKey);
            var purpose = normalizedPrivate.StartsWith("chat/", StringComparison.OrdinalIgnoreCase)
                ? SignedMediaUrlHelper.PurposeChatView
                : SignedMediaUrlHelper.PurposeAiView;
            var isAdmin = HttpContext.User.Identity?.IsAuthenticated == true &&
                          (HttpContext.User.IsInRole("ADMIN") || HttpContext.User.IsInRole("SUPER_ADMIN"));
            var hasValidSig = signedMediaUrlService.Verify(purpose, cleanKey, sig, exp);
            if (!isAdmin && !hasValidSig)
            {
                return HttpContext.User.Identity?.IsAuthenticated == true ? Forbid() : Unauthorized();
            }

            Response.Headers.CacheControl = "private, max-age=3600";
        }

        var webRoot = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"));
        var normalizedRel = cleanKey.StartsWith("uploads/", StringComparison.OrdinalIgnoreCase)
            ? cleanKey
            : $"uploads/{cleanKey}";
        var candidatePath = Path.GetFullPath(Path.Combine(webRoot, normalizedRel));

        if (!candidatePath.StartsWith(webRoot, StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { message = "Key không hợp lệ." });
        }

        if (!System.IO.File.Exists(candidatePath))
        {
            var baseRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "wwwroot"));
            var altPath = Path.GetFullPath(Path.Combine(baseRoot, normalizedRel));
            if (altPath.StartsWith(baseRoot, StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(altPath))
            {
                candidatePath = altPath;
            }
        }

        if (System.IO.File.Exists(candidatePath))
        {
            var provider = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
            if (!provider.TryGetContentType(candidatePath, out var contentType))
            {
                contentType = "application/octet-stream";
            }
            return PhysicalFile(candidatePath, contentType, enableRangeProcessing: true);
        }

        try
        {
            var downloadUrl = await fileStorage.CreateDownloadUrlAsync(key, TimeSpan.FromHours(24), cancellationToken);
            return Redirect(downloadUrl.ToString());
        }
        catch (Exception ex)
        {
            return NotFound(new { message = $"Không tìm thấy file: {ex.Message}" });
        }
    }

    /// <summary>
    /// Upload file trực tiếp lên máy chủ / Filebase S3 bucket.
    /// </summary>
    [HttpPost("/files")]
    [HttpPost("api/v1/files")]
    [Authorize]
    [Consumes("multipart/form-data")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UploadFile(
        IFormFile? file,
        [FromForm] string? customKey = null,
        CancellationToken cancellationToken = default)
    {
        if (file is null || file.Length == 0)
        {
            return BadRequest(new { message = "Vui lòng chọn một file hợp lệ để tải lên." });
        }

        if (!string.IsNullOrWhiteSpace(customKey))
        {
            var trimmedCustom = customKey.TrimStart('/').Replace('\\', '/');
            if (trimmedCustom.Contains("..", StringComparison.Ordinal))
            {
                return BadRequest(new { message = "Key không hợp lệ." });
            }

            if (SignedMediaUrlHelper.IsPrivateMediaKey(trimmedCustom))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "Không thể tải trực tiếp vào thư mục riêng tư." });
            }
        }

        var extension = Path.GetExtension(file.FileName);
        var baseName = Path.GetFileNameWithoutExtension(file.FileName);
        var safeName = Regex.Replace(baseName, @"[^a-zA-Z0-9_\-\.]", "_");
        var storageKey = string.IsNullOrWhiteSpace(customKey)
            ? $"uploads/{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}_{safeName}{extension}"
            : customKey.TrimStart('/');

        try
        {
            await using var stream = file.OpenReadStream();
            var upload = await fileService.UploadDirectAsync(currentUser.UserId, Path.GetFileName(file.FileName), storageKey, file.ContentType, file.Length, stream, cancellationToken);
            if (upload is null)
            {
                return Conflict(new { message = "File key already exists or file metadata is invalid." });
            }
            var viewUrl = $"{Request.Scheme}://{Request.Host}/files/view?key={Uri.EscapeDataString(storageKey)}";
            var proxyUrl = $"/api/v1/files/view?key={Uri.EscapeDataString(storageKey)}";

            return Ok(new
            {
                success = true,
                message = "File tải lên thành công!",
                key = storageKey,
                fileRecordId = upload.File.Id,
                fileName = file.FileName,
                size = file.Length,
                contentType = file.ContentType,
                directUrl = viewUrl,
                proxyUrl,
                downloadUrl = upload.DownloadUrl.ToString()
            });
        }
        catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new
            {
                success = false,
                message = $"Lỗi khi tải file: {ex.Message}"
            });
        }
    }

    /// <summary>
    /// Xóa file khỏi S3/Filebase bucket theo key.
    /// </summary>
    [HttpDelete("/files")]
    [HttpDelete("api/v1/files")]
    [Authorize(Roles = "ADMIN,SUPER_ADMIN")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DeleteFile(
        [FromQuery] string key,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return BadRequest(new { message = "Vui lòng cung cấp tham số 'key' của file cần xóa." });
        }

        try
        {
            await fileService.DeleteDirectAsync(key, cancellationToken);
            return Ok(new
            {
                success = true,
                message = $"File '{key}' đã được xóa thành công.",
                key
            });
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Forbidden)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                success = false,
                message = "Filebase từ chối quyền xóa file (Access Denied). Vui lòng kiểm tra quyền Delete của Access Token trên dashboard Filebase hoặc xóa trực tiếp trên web console Filebase.",
                key
            });
        }
        catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new
            {
                success = false,
                message = $"Lỗi khi xóa file khỏi Filebase S3: {ex.Message}",
                key
            });
        }
    }

        /// <summary>
    /// Tải / xem file trực tiếp từ local storage.
    /// </summary>
    [HttpGet("/uploads/{*key}")]
    [HttpGet("api/v1/files/raw")]
    [AllowAnonymous]
    public IActionResult GetRawUploadedFile([FromRoute] string? key = null, [FromQuery] string? queryKey = null)
    {
        var targetKey = key ?? queryKey;
        if (string.IsNullOrWhiteSpace(targetKey)) return BadRequest();
        var cleanKey = targetKey.TrimStart('/').Replace('\\', '/');
        if (cleanKey.Contains("..", StringComparison.Ordinal))
        {
            return BadRequest(new { message = "Key không hợp lệ." });
        }

        if (SignedMediaUrlHelper.IsPrivateMediaKey(cleanKey))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "Tệp riêng tư yêu cầu URL có chữ ký hợp lệ." });
        }
        var webRoot = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
        var filePath = Path.Combine(webRoot, "uploads", cleanKey);
        if (!System.IO.File.Exists(filePath))
        {
            filePath = Path.Combine(AppContext.BaseDirectory, "wwwroot", "uploads", cleanKey);
            if (!System.IO.File.Exists(filePath))
            {
                return NotFound(new { message = "Không tìm thấy file trên máy chủ." });
            }
        }

        var provider = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
        if (!provider.TryGetContentType(filePath, out var contentType))
        {
            contentType = "application/octet-stream";
        }
        return PhysicalFile(Path.GetFullPath(filePath), contentType, enableRangeProcessing: true);
    }

    // =========================================================================
    // Legacy internal endpoints (authenticated)
    // =========================================================================

    [Tags("Files (Legacy)")]
    [Authorize]
    [HttpPost("api/v1/files/upload-requests")]
    [ProducesResponseType(typeof(ApiResponse<FileUploadRequestResponse>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ApiResponse<FileUploadRequestResponse>>> CreateUploadRequest(
        CreateFileUploadRequest request,
        CancellationToken cancellationToken)
    {
        var upload = await fileService.CreateUploadRequestAsync(UserId, request, cancellationToken);
        return upload is null
            ? ValidationProblem("File storage, access scope, file type, or size is invalid.")
            : Created(string.Empty, new ApiResponse<FileUploadRequestResponse>(upload));
    }

    [Tags("Files (Legacy)")]
    [Authorize]
    [HttpPost("api/v1/files/{fileId:guid}/complete")]
    [ProducesResponseType(typeof(ApiResponse<FileRecordResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<FileRecordResponse>>> Complete(
        Guid fileId,
        CompleteFileUploadRequest request,
        CancellationToken cancellationToken)
    {
        var file = await fileService.CompleteAsync(UserId, fileId, request, cancellationToken);
        return file is null ? Conflict() : Ok(new ApiResponse<FileRecordResponse>(file));
    }

    [Tags("Files (Legacy)")]
    [Authorize]
    [HttpGet("api/v1/files/{fileId:guid}")]
    [ProducesResponseType(typeof(ApiResponse<FileRecordResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<FileRecordResponse>>> Get(
        Guid fileId,
        CancellationToken cancellationToken)
    {
        var file = await fileService.GetAsync(UserId, fileId, cancellationToken);
        return file is null ? NotFound() : Ok(new ApiResponse<FileRecordResponse>(file));
    }

    [Tags("Files (Legacy)")]
    [Authorize]
    [HttpGet("api/v1/files/{fileId:guid}/download-url")]
    [ProducesResponseType(typeof(ApiResponse<Uri>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<Uri>>> DownloadUrl(
        Guid fileId,
        CancellationToken cancellationToken)
    {
        var url = await fileService.DownloadAsync(UserId, fileId, cancellationToken);
        return url is null ? NotFound() : Ok(new ApiResponse<Uri>(url));
    }

    [Tags("Files (Legacy)")]
    [Authorize]
    [HttpDelete("api/v1/files/{fileId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(
        Guid fileId,
        CancellationToken cancellationToken) =>
        await fileService.DeleteAsync(UserId, fileId, cancellationToken) ? NoContent() : NotFound();

    private Guid UserId => currentUser.UserId!.Value;
}
