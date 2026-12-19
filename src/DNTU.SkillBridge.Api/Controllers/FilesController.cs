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
    ISignedMediaUrlService signedMediaUrlService,
    IWebHostEnvironment environment) : ControllerBase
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
        if (!TryNormalizeUploadKey(key, out _))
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

        if (TryResolveSafeUploadPath(cleanKey, out var candidatePath, out var isInvalidPath))
        {
            return ServeSafePhysicalFile(candidatePath);
        }

        if (isInvalidPath)
        {
            return BadRequest(new { message = "Key không hợp lệ." });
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
            if (!DirectFileUploadPolicy.IsSafeStorageKey(trimmedCustom))
            {
                return BadRequest(new { message = "Key không hợp lệ." });
            }

            if (SignedMediaUrlHelper.IsPrivateMediaKey(trimmedCustom))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "Không thể tải trực tiếp vào thư mục riêng tư." });
            }
        }

        var originalFileName = Path.GetFileName(file.FileName);
        var normalizedCustomKey = string.IsNullOrWhiteSpace(customKey)
            ? null
            : customKey.TrimStart('/').Replace('\\', '/');

        if (!DirectFileUploadPolicy.TryValidateMetadata(originalFileName, normalizedCustomKey, file.Length, out var canonicalContentType, out var validationError))
        {
            return BadRequest(new { message = validationError ?? "Tệp tải lên không hợp lệ." });
        }

        var extension = Path.GetExtension(originalFileName).ToLowerInvariant();
        var headerBuffer = new byte[512];
        await using (var peekStream = file.OpenReadStream())
        {
            var totalRead = 0;
            while (totalRead < headerBuffer.Length)
            {
                var read = await peekStream.ReadAsync(headerBuffer.AsMemory(totalRead, headerBuffer.Length - totalRead), cancellationToken);
                if (read == 0) break;
                totalRead += read;
            }

            if (!DirectFileUploadPolicy.TryValidateSignature(extension, headerBuffer.AsSpan(0, totalRead)))
            {
                return BadRequest(new { message = "Nội dung tệp không khớp với định dạng hoặc không hợp lệ." });
            }
        }

        var baseName = Path.GetFileNameWithoutExtension(originalFileName);
        var safeName = Regex.Replace(baseName, @"[^a-zA-Z0-9_\-\.]", "_");
        if (string.IsNullOrWhiteSpace(safeName))
        {
            safeName = "file";
        }

        var storageKey = normalizedCustomKey
            ?? $"uploads/{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}_{safeName}{extension}";

        try
        {
            await using var stream = file.OpenReadStream();
            var upload = await fileService.UploadDirectAsync(currentUser.UserId, originalFileName, storageKey, canonicalContentType, file.Length, stream, cancellationToken);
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
                fileName = originalFileName,
                size = file.Length,
                contentType = canonicalContentType,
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

        if (!TryNormalizeUploadKey(targetKey, out var cleanKey))
        {
            return BadRequest(new { message = "Key không hợp lệ." });
        }

        if (SignedMediaUrlHelper.IsPrivateMediaKey(cleanKey))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "Tệp riêng tư yêu cầu URL có chữ ký hợp lệ." });
        }

        if (!TryResolveSafeUploadPath(cleanKey, out var resolvedPath, out var isInvalidPath))
        {
            return isInvalidPath
                ? BadRequest(new { message = "Key không hợp lệ." })
                : NotFound(new { message = "Không tìm thấy file trên máy chủ." });
        }

        return ServeSafePhysicalFile(resolvedPath);
    }

    private static bool TryNormalizeUploadKey(string rawKey, out string normalizedKey)
    {
        normalizedKey = string.Empty;
        if (string.IsNullOrWhiteSpace(rawKey) || rawKey.Length > 300)
        {
            return false;
        }

        if (rawKey.IndexOf('\0') >= 0 ||
            rawKey.Contains(':') ||
            rawKey.Contains("..", StringComparison.Ordinal) ||
            Path.IsPathRooted(rawKey))
        {
            return false;
        }

        var clean = rawKey.Trim().TrimStart('/').Replace('\\', '/');
        if (clean.Length == 0 ||
            clean.Contains(':') ||
            clean.Contains("..", StringComparison.Ordinal) ||
            Path.IsPathRooted(clean))
        {
            return false;
        }

        var segments = clean.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(segment => segment is "." or ".."))
        {
            return false;
        }

        normalizedKey = clean;
        return true;
    }

    private bool TryResolveSafeUploadPath(string cleanKey, out string resolvedFullPath, out bool isInvalidKey)
    {
        resolvedFullPath = string.Empty;
        isInvalidKey = false;

        var relativeInsideUploads = cleanKey.StartsWith("uploads/", StringComparison.OrdinalIgnoreCase)
            ? cleanKey["uploads/".Length..]
            : cleanKey;

        if (string.IsNullOrWhiteSpace(relativeInsideUploads) ||
            relativeInsideUploads.Contains(':') ||
            Path.IsPathRooted(relativeInsideUploads))
        {
            isInvalidKey = true;
            return false;
        }

        var relativeOsPath = relativeInsideUploads.Replace('/', Path.DirectorySeparatorChar);
        var webRoots = new[]
        {
            environment.WebRootPath,
            Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"),
            Path.Combine(AppContext.BaseDirectory, "wwwroot"),
        };

        foreach (var webRoot in webRoots.Where(r => !string.IsNullOrWhiteSpace(r)).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var uploadsRoot = Path.GetFullPath(Path.Combine(webRoot, "uploads"));
            var uploadsRootWithSep = uploadsRoot.EndsWith(Path.DirectorySeparatorChar)
                ? uploadsRoot
                : uploadsRoot + Path.DirectorySeparatorChar;
            var candidate = Path.GetFullPath(Path.Combine(uploadsRoot, relativeOsPath));

            if (!candidate.StartsWith(uploadsRootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                isInvalidKey = true;
                return false;
            }

            if (System.IO.File.Exists(candidate))
            {
                resolvedFullPath = candidate;
                return true;
            }
        }

        return false;
    }

    private IActionResult ServeSafePhysicalFile(string resolvedFullPath)
    {
        var extension = Path.GetExtension(resolvedFullPath);
        if (!DirectFileUploadPolicy.TryGetMimeType(extension, out var contentType))
        {
            return NotFound(new { message = "Không tìm thấy file trên máy chủ." });
        }

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        if (!DirectFileUploadPolicy.IsSafeInlineContentType(contentType))
        {
            var safeFileName = Path.GetFileName(resolvedFullPath).Replace("\"", string.Empty);
            Response.Headers["Content-Disposition"] = $"attachment; filename=\"{safeFileName}\"";
            Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
        }

        return PhysicalFile(resolvedFullPath, contentType, enableRangeProcessing: true);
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
