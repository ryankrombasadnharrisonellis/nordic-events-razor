using Microsoft.AspNetCore.Http;
using NordicEvents.Web.Records;

namespace NordicEvents.Web.Lib;

public static class ProfilePhoto
{
    private const int MaxBytes = 512 * 1024;
    private static readonly string[] ImageTypes = ["image/jpeg", "image/png", "image/webp"];

    public static string? Display(string? value) =>
        ImageTypes.Any(type => value?.StartsWith($"data:{type};base64,", StringComparison.Ordinal) == true) ? value : WebLink(value);

    public static string? WebLink(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "https" or "http" && url.Host.Length > 0 ? url.AbsoluteUri : null;

    public static async Task<string?> UploadAsync(IFormFile? file, CancellationToken token)
    {
        if (file is null || file.Length == 0) return null;
        if (file.Length > MaxBytes)
            throw new UserError($"That photo is {(file.Length >= 1_000_000 ? $"{file.Length / 1_000_000.0:0.0} MB" : $"{file.Length / 1000} KB")}. Choose one under 512 KB, or paste a photo link instead.");
        await using var stream = file.OpenReadStream();
        using var buffer = new MemoryStream((int)file.Length);
        await stream.CopyToAsync(buffer, token);
        var bytes = buffer.ToArray();
        var type = bytes switch
        {
            [0xff, 0xd8, 0xff, ..] => "image/jpeg",
            [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, ..] => "image/png",
            [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
            _ => throw new UserError("Choose a JPG, PNG or WebP photo."),
        };
        return $"data:{type};base64,{Convert.ToBase64String(bytes)}";
    }
}
