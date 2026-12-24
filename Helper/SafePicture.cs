// <copyright company="Vermessungsamt Winterthur">
//      Copyright (c) Vermessungsamt Winterthur. All rights reserved.
// </copyright>
using System.Text;
using Microsoft.AspNetCore.Http;

namespace playground_check_service.Helper;

internal static class SafePicture
{
    // A per-image bound (full-size image or thumbnail), in decoded bytes.
    private const int MaxImageBytes = 15 * 1024 * 1024;
    private const int MaxBase64Chars = ((MaxImageBytes + 2) / 3) * 4;
    private const int MaxTextChars = MaxBase64Chars + 256;

    internal static bool IsValidUpload(string? value)
    {
        return TryDecodeText(value, legacy: false, out _, out _);
    }

    // Existing records may contain raw bytes, Base64, a data URL or a hex-encoded
    // textual representation. Never use a stored/supplied MIME type as a response type.
    internal static bool TryRead(object value, out byte[] bytes, out string mimeType)
    {
        bytes = Array.Empty<byte>();
        mimeType = string.Empty;

        if (value is byte[] raw)
        {
            if (TryIdentify(raw, out mimeType))
            {
                bytes = raw;
                return true;
            }

            if (raw.Length > MaxTextChars * 2)
                return false;

            return TryDecodeText(Encoding.UTF8.GetString(raw), legacy: true, out bytes, out mimeType);
        }

        return value is string text &&
            TryDecodeText(text, legacy: true, out bytes, out mimeType);
    }

    private static bool TryDecodeText(string? value, bool legacy, out byte[] bytes, out string mimeType)
    {
        bytes = Array.Empty<byte>();
        mimeType = string.Empty;
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxTextChars * (legacy ? 2 : 1))
            return false;

        string text = value.Trim();
        if (legacy && text.Length >= 16 && text.Length % 2 == 0 && text.All(Uri.IsHexDigit))
        {
            text = Encoding.UTF8.GetString(Convert.FromHexString(text)).Trim();
        }

        if (text.Length > MaxTextChars)
            return false;

        string? claimedMime = null;
        if (text.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            int comma = text.IndexOf(',');
            if (comma < 0 || comma > 255)
                return false;

            string metadata = text[5..comma];
            int semicolon = metadata.IndexOf(';');
            if (semicolon <= 0 ||
                !metadata[(semicolon + 1)..].Equals("base64", StringComparison.OrdinalIgnoreCase))
                return false;

            claimedMime = metadata[..semicolon].Trim().ToLowerInvariant();
            // Common legacy JPEG alias.
            if (claimedMime == "image/jpg")
                claimedMime = "image/jpeg";

            text = text[(comma + 1)..].Trim();
            // Compatibility for legacy URL-encoded data only.
            if (legacy)
                text = text.Replace(' ', '+');
        }

        if (text.Length == 0 || text.Length > MaxBase64Chars)
            return false;

        // Older records may be missing Base64 padding.
        if (legacy && text.Length % 4 != 0)
            text = text.PadRight(text.Length + (4 - text.Length % 4), '=');

        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            return false;
        }

        if (!TryIdentify(decoded, out mimeType))
            return false;

        // On upload, also require any supplied MIME type to match the raster signature.
        // On read, ignore the historic MIME type entirely.
        if (!legacy && claimedMime != null && claimedMime != mimeType)
            return false;

        bytes = decoded;
        return true;
    }

    private static bool TryIdentify(byte[] bytes, out string mimeType)
    {
        mimeType = string.Empty;
        if (bytes.Length == 0 || bytes.Length > MaxImageBytes)
            return false;

        // Only passive raster formats. No SVG, HTML or generic binary responses.
        // This is signature identification, not full image decoding.
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
            mimeType = "image/png";
        else if (bytes.Length >= 3 &&
            bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            mimeType = "image/jpeg";
        else if (bytes.Length >= 6 &&
            bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x38 &&
            (bytes[4] == 0x39 || bytes[4] == 0x37) && bytes[5] == 0x61)
            mimeType = "image/gif";
        else if (bytes.Length >= 12 &&
            Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" &&
            Encoding.ASCII.GetString(bytes, 8, 4) == "WEBP")
            mimeType = "image/webp";

        return mimeType.Length != 0;
    }

    internal static void SetResponseHeaders(HttpResponse response, bool privatePicture)
    {
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Content-Security-Policy"] = "sandbox; default-src 'none'; base-uri 'none'; frame-ancestors 'none'";
        response.Headers["Content-Disposition"] = "inline";
        if (privatePicture)
            response.Headers["Cache-Control"] = "private, no-store";
    }
}
