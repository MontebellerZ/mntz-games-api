using SkiaSharp;

namespace Monteverso.Platform.Accounts;

internal sealed record ImageCrop(int X, int Y, int Zoom);

internal static class ProfileImage
{
    public const string ContentType = "image/webp";
    public const int MiB = 1024 * 1024;
    public const int AvatarMaxBytes = 10 * MiB;
    public const int BannerMaxBytes = 15 * MiB;
    public const int BackgroundMaxBytes = 15 * MiB;

    public static byte[]? Optimize(Stream stream, bool banner, ImageCrop? crop, CancellationToken ct)
    {
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg))
            return null;

        var (width, height) = (codec.Info.Width, codec.Info.Height);
        var maxSide = banner ? 5120 : 4096;
        if (width <= 0 || height <= 0 || width > maxSide || height > maxSide || (banner && (long)width * height > 16_000_000))
            return null;

        using var colorSpace = SKColorSpace.CreateSrgb();
        using var source = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, colorSpace));
        if (codec.GetPixels(source.Info, source.GetPixels()) != SKCodecResult.Success)
            return null;

        var origin = codec.EncodedOrigin;
        var transpose = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var orientedWidth = transpose ? height : width;
        var orientedHeight = transpose ? width : height;
        var ratio = banner ? 4f : 1f;
        var cropWidth = crop is null && !banner ? orientedWidth : Math.Min(orientedWidth, orientedHeight * ratio);
        var cropHeight = crop is null && !banner ? orientedHeight : cropWidth / ratio;
        if (crop is not null)
        {
            cropWidth /= crop.Zoom / 1000f;
            cropHeight /= crop.Zoom / 1000f;
        }
        var cropLeft = (orientedWidth - cropWidth) * (crop?.X ?? 500) / 1000f;
        var cropTop = (orientedHeight - cropHeight) * (crop?.Y ?? 500) / 1000f;
        var scale = Math.Min(1f, (banner ? 1536f : 1024f) / cropWidth);
        if (!banner) scale = Math.Min(scale, 1024f / cropHeight);
        var targetWidth = Math.Max(1, (int)Math.Round(cropWidth * scale));
        var targetHeight = Math.Max(1, (int)Math.Round(cropHeight * scale));

        var maxBytes = banner ? 3 * MiB / 2 : 2 * MiB;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            using var output = new SKBitmap(new SKImageInfo(targetWidth, targetHeight, SKColorType.Rgba8888, SKAlphaType.Premul, colorSpace));
            using var canvas = new SKCanvas(output);
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(targetWidth / 2f, targetHeight / 2f);
            canvas.Scale(targetWidth / cropWidth, targetHeight / cropHeight);
            canvas.Translate(orientedWidth / 2f - (cropLeft + cropWidth / 2f),
                orientedHeight / 2f - (cropTop + cropHeight / 2f));
            Orient(canvas, origin);
            canvas.DrawBitmap(source, new SKRect(-width / 2f, -height / 2f, width / 2f, height / 2f),
                new SKSamplingOptions(SKFilterMode.Linear));
            canvas.Flush();
            using var image = SKImage.FromBitmap(output);
            foreach (var quality in (ReadOnlySpan<int>)[86, 74, 62])
            {
                ct.ThrowIfCancellationRequested();
                using var encoded = image.Encode(SKEncodedImageFormat.Webp, quality)
                    ?? throw new InvalidOperationException("Não foi possível codificar a imagem do perfil.");
                if (encoded.Size < maxBytes) return encoded.ToArray();
            }
            if (targetWidth == 1 && targetHeight == 1)
                throw new InvalidOperationException("Não foi possível comprimir a imagem do perfil.");
            targetWidth = Math.Max(1, targetWidth * 3 / 4);
            targetHeight = Math.Max(1, banner ? targetWidth / 4 : targetHeight * 3 / 4);
        }
    }

    private static void Orient(SKCanvas canvas, SKEncodedOrigin origin)
    {
        switch (origin)
        {
            case SKEncodedOrigin.TopRight: canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.BottomRight: canvas.RotateDegrees(180); break;
            case SKEncodedOrigin.BottomLeft: canvas.Scale(1, -1); break;
            case SKEncodedOrigin.LeftTop: canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.RightTop: canvas.RotateDegrees(90); break;
            case SKEncodedOrigin.RightBottom: canvas.RotateDegrees(90); canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.LeftBottom: canvas.RotateDegrees(-90); break;
        }
    }
}
