using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AvayaTranslator.Core.Models;

namespace AvayaTranslator.Services;

public sealed record ImageLoadResult(
    bool Success,
    ImageInput? Image,
    BitmapSource? Thumbnail,
    string? ErrorMessage);

/// <summary>
/// 本地图片读取、剪贴板截图解析、安全尺寸校验（防解压炸弹）、后台线程缩放压缩与轻量缩略图生成（纯原生 WPF/WIC + GDI+，零第三方依赖）。
/// </summary>
public static class ImageAttachmentService
{
    private const long MaxSourceFileBytes = 30L * 1024 * 1024;
    private const long MaxPixelCount = 64_000_000L; // 64 MP（防止小体积高压缩 PNG 解压炸弹）
    private const int MaxSingleSidePixels = 16_384;
    private const long PreferPngMaxBytes = 2L * 1024 * 1024;
    private const long KeepOriginalJpegMaxBytes = 4L * 1024 * 1024;
    private const long MaxEncodedBytes = 8L * 1024 * 1024;
    private const int MaxDimension = 2048;
    private const int FallbackDimension = 1600;
    private const int ThumbnailMaxHeight = 96;

    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif"
    };

    public static bool IsSupportedImageFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && SupportedExtensions.Contains(ext);
    }

    /// <summary>
    /// 判断剪贴板是否包含直接图片/截图位图（不包含资源管理器复制的文件路径）。
    /// </summary>
    public static bool HasDirectClipboardImage()
    {
        try
        {
            return Clipboard.ContainsData("PNG") ||
                   Clipboard.ContainsImage() ||
                   System.Windows.Forms.Clipboard.ContainsImage();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 判断剪贴板是否包含截图位图或受支持的图片文件。
    /// </summary>
    public static bool HasClipboardImage()
    {
        if (HasDirectClipboardImage())
        {
            return true;
        }

        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList();
                if (files is not null)
                {
                    foreach (string? file in files)
                    {
                        if (IsSupportedImageFile(file) && File.Exists(file))
                        {
                            return true;
                        }
                    }
                }
            }
        }
        catch
        {
        }

        return false;
    }

    public static Task<ImageLoadResult> LoadFromFileAsync(string filePath, bool isEnglish, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return LoadFromFile(filePath, isEnglish);
        }, cancellationToken);
    }

    public static ImageLoadResult LoadFromFile(string filePath, bool isEnglish)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return Fail(isEnglish ? "Image file not found." : "未找到所选图片文件。");
        }

        if (!IsSupportedImageFile(filePath))
        {
            return Fail(isEnglish
                ? "Unsupported image format. Please choose PNG, JPG, WebP, BMP, or GIF."
                : "不支持的图片格式，请选择 PNG、JPG、WebP、BMP 或 GIF 图片。");
        }

        try
        {
            var info = new FileInfo(filePath);
            if (info.Length <= 0)
            {
                return Fail(isEnglish ? "The selected image file is empty." : "所选图片文件为空。");
            }

            if (info.Length > MaxSourceFileBytes)
            {
                return Fail(isEnglish
                    ? "Image file is too large (limit: 30 MB)."
                    : "图片文件过大（上限 30 MB），请先裁剪或压缩后再试。");
            }

            var rawBytes = File.ReadAllBytes(filePath);
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            return LoadFromBytes(rawBytes, Path.GetFileName(filePath), ext, isEnglish);
        }
        catch (Exception ex)
        {
            return Fail(isEnglish
                ? $"Failed to read image: {ex.Message}"
                : $"读取图片失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 在 UI（STA）线程快速提取剪贴板原始载荷，随后在后台线程完成解码、缩放与缩略图构建，避免阻塞界面。
    /// </summary>
    public static Task<ImageLoadResult> TryLoadFromClipboardAsync(
        bool isEnglish,
        bool includeFileDrop = true,
        CancellationToken cancellationToken = default)
    {
        var displayName = isEnglish ? "Clipboard image" : "剪贴板图片";

        try
        {
            // 1. 优先读取原生 PNG 剪贴板流
            if (Clipboard.ContainsData("PNG") && Clipboard.GetData("PNG") is MemoryStream pngStream)
            {
                using (pngStream)
                {
                    if (pngStream.Length > 0)
                    {
                        var bytes = pngStream.ToArray();
                        return Task.Run(() =>
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            return LoadFromBytes(bytes, displayName, ".png", isEnglish);
                        }, cancellationToken);
                    }
                }
            }

            // 2. 使用 WinForms Clipboard.GetImage()（稳定兼容 Windows 截图工具/微信/Chrome 的 CF_DIBV5）
            if (System.Windows.Forms.Clipboard.ContainsImage())
            {
                var gdiImg = System.Windows.Forms.Clipboard.GetImage();
                if (gdiImg is not null)
                {
                    return Task.Run(() =>
                    {
                        using (gdiImg)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var dimErr = ValidatePixelDimensions(gdiImg.Width, gdiImg.Height, isEnglish);
                            if (dimErr is not null)
                            {
                                return Fail(dimErr);
                            }

                            using var ms = new MemoryStream();
                            gdiImg.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                            return LoadFromBytes(ms.ToArray(), displayName, ".png", isEnglish);
                        }
                    }, cancellationToken);
                }
            }

            // 3. 回退到 WPF Clipboard.GetImage()
            if (Clipboard.ContainsImage())
            {
                var bmp = Clipboard.GetImage();
                if (bmp is not null)
                {
                    if (bmp.CanFreeze && !bmp.IsFrozen)
                    {
                        bmp.Freeze();
                    }

                    return Task.Run(() =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        return LoadFromBitmapSource(bmp, displayName, isEnglish);
                    }, cancellationToken);
                }
            }

            // 4. 资源管理器中复制的图片文件
            if (includeFileDrop && Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList();
                if (files is not null)
                {
                    foreach (string? file in files)
                    {
                        if (IsSupportedImageFile(file) && File.Exists(file))
                        {
                            var target = file!;
                            return LoadFromFileAsync(target, isEnglish, cancellationToken);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            return Task.FromResult(Fail(isEnglish
                ? $"Failed to read clipboard image: {ex.Message}"
                : $"读取剪贴板图片失败：{ex.Message}"));
        }

        return Task.FromResult(Fail(isEnglish
            ? "No image found in clipboard."
            : "剪贴板中未检测到图片。"));
    }

    internal static ImageLoadResult LoadFromBytes(byte[] rawBytes, string displayName, string sourceExt, bool isEnglish)
    {
        try
        {
            // 先仅读取图片头校验分辨率，避免高压缩超大像素图片（解压炸弹）瞬间吃满内存
            int headerWidth;
            int headerHeight;
            using (var headerStream = new MemoryStream(rawBytes, writable: false))
            {
                var headerDecoder = BitmapDecoder.Create(
                    headerStream,
                    BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                    BitmapCacheOption.None);

                if (headerDecoder.Frames.Count == 0)
                {
                    return Fail(isEnglish ? "Invalid or empty image." : "图片内容无效或为空。");
                }

                headerWidth = headerDecoder.Frames[0].PixelWidth;
                headerHeight = headerDecoder.Frames[0].PixelHeight;
            }

            var dimError = ValidatePixelDimensions(headerWidth, headerHeight, isEnglish);
            if (dimError is not null)
            {
                return Fail(dimError);
            }

            var needsResize = headerWidth > MaxDimension || headerHeight > MaxDimension;

            // 小体积原生 PNG / JPEG 且无需缩放时，直接保留原始字节，仅用 WIC 按缩略图高度解码生成轻量预览图
            if (!needsResize && sourceExt == ".png" && rawBytes.Length <= PreferPngMaxBytes)
            {
                var thumb = CreateThumbnailFromBytes(rawBytes, headerWidth, headerHeight);
                return new ImageLoadResult(
                    true,
                    new ImageInput(rawBytes, "image/png", displayName, headerWidth, headerHeight),
                    thumb,
                    null);
            }

            if (!needsResize && (sourceExt is ".jpg" or ".jpeg") && rawBytes.Length <= KeepOriginalJpegMaxBytes)
            {
                var thumb = CreateThumbnailFromBytes(rawBytes, headerWidth, headerHeight);
                return new ImageLoadResult(
                    true,
                    new ImageInput(rawBytes, "image/jpeg", displayName, headerWidth, headerHeight),
                    thumb,
                    null);
            }

            using var decodeStream = new MemoryStream(rawBytes, writable: false);
            var decoder = BitmapDecoder.Create(
                decodeStream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);

            if (decoder.Frames.Count == 0)
            {
                return Fail(isEnglish ? "Invalid or empty image." : "图片内容无效或为空。");
            }

            var frame = decoder.Frames[0];
            return LoadFromBitmapSource(frame, displayName, isEnglish);
        }
        catch (NotSupportedException) when (string.Equals(sourceExt, ".webp", StringComparison.OrdinalIgnoreCase))
        {
            return Fail(isEnglish
                ? "This Windows system lacks the WebP decoder (Microsoft Store \"WebP Image Extensions\"). Please convert the image to PNG or JPG."
                : "当前 Windows 系统缺少 WebP 解码组件（可在 Microsoft Store 安装「WebP Image Extensions」），或请先将图片转为 PNG / JPG。");
        }
        catch (Exception ex)
        {
            return Fail(isEnglish
                ? $"Failed to decode image (the file may be corrupted or unsupported): {ex.Message}"
                : $"图片解码失败（文件可能已损坏或系统缺少解码器）：{ex.Message}");
        }
    }

    internal static string? ValidatePixelDimensions(int width, int height, bool isEnglish)
    {
        if (width <= 0 || height <= 0)
        {
            return isEnglish ? "Invalid image dimensions." : "图片尺寸无效。";
        }

        var pixels = (long)width * height;
        if (width > MaxSingleSidePixels || height > MaxSingleSidePixels || pixels > MaxPixelCount)
        {
            return isEnglish
                ? $"Image resolution ({width}×{height}) exceeds the safety limit (max 64 MP / 16384px per side). Please resize or crop the image first."
                : $"图片分辨率过高（{width}×{height}，安全上限 6400 万像素 / 单边 16384px），请先缩放或裁剪后再添加。";
        }

        return null;
    }

    private static ImageLoadResult LoadFromBitmapSource(BitmapSource source, string displayName, bool isEnglish)
    {
        try
        {
            var dimError = ValidatePixelDimensions(source.PixelWidth, source.PixelHeight, isEnglish);
            if (dimError is not null)
            {
                return Fail(dimError);
            }

            var normalized = ResizeIfNeeded(source, MaxDimension);
            var pngBytes = EncodePng(normalized);

            byte[] finalBytes;
            string mimeType;
            var width = normalized.PixelWidth;
            var height = normalized.PixelHeight;

            if (pngBytes.Length <= PreferPngMaxBytes)
            {
                finalBytes = pngBytes;
                mimeType = "image/png";
            }
            else
            {
                finalBytes = EncodeJpeg(normalized, quality: 90);
                mimeType = "image/jpeg";

                if (finalBytes.Length > MaxEncodedBytes)
                {
                    var smaller = ResizeIfNeeded(normalized, FallbackDimension);
                    finalBytes = EncodeJpeg(smaller, quality: 82);
                    width = smaller.PixelWidth;
                    height = smaller.PixelHeight;
                }
            }

            if (finalBytes.Length > MaxEncodedBytes)
            {
                return Fail(isEnglish
                    ? "Compressed image still exceeds the 8 MB upload limit. Please crop the image and try again."
                    : "压缩后的图片仍超过 8 MB 限制，请裁剪图片后重试。");
            }

            var thumb = CreateThumbnailFromBytes(finalBytes, width, height);
            return new ImageLoadResult(
                true,
                new ImageInput(finalBytes, mimeType, displayName, width, height),
                thumb,
                null);
        }
        catch (Exception ex)
        {
            return Fail(isEnglish
                ? $"Failed to process image: {ex.Message}"
                : $"处理图片失败：{ex.Message}");
        }
    }

    private static BitmapSource ResizeIfNeeded(BitmapSource source, int maxSide)
    {
        var w = source.PixelWidth;
        var h = source.PixelHeight;
        if (w <= maxSide && h <= maxSide)
        {
            if (source.CanFreeze && !source.IsFrozen)
            {
                source.Freeze();
            }

            return source;
        }

        // TransformedBitmap 为纯 WIC Freezable，可在后台 MTA 线程安全执行缩放
        var scale = Math.Min((double)maxSide / w, (double)maxSide / h);
        var transform = new ScaleTransform(scale, scale);
        transform.Freeze();

        var resized = new TransformedBitmap(source, transform);
        resized.Freeze();
        return resized;
    }

    private static BitmapSource CreateThumbnailFromBytes(byte[] encodedBytes, int width, int height)
    {
        using var ms = new MemoryStream(encodedBytes, writable: false);
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (height > ThumbnailMaxHeight)
        {
            bi.DecodePixelHeight = ThumbnailMaxHeight;
        }
        else if (width > ThumbnailMaxHeight * 2)
        {
            bi.DecodePixelWidth = ThumbnailMaxHeight * 2;
        }

        bi.StreamSource = ms;
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    private static byte[] EncodePng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static byte[] EncodeJpeg(BitmapSource source, int quality)
    {
        // 纯内存将 Pbgra32 预乘透明像素铺在白底上转为 Bgr24，100% 兼容后台 MTA 线程且避免透明截图变黑底
        var flattened = FlattenAlphaToWhite(source);
        var encoder = new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 50, 95) };
        encoder.Frames.Add(BitmapFrame.Create(flattened));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static BitmapSource FlattenAlphaToWhite(BitmapSource source)
    {
        var w = source.PixelWidth;
        var h = source.PixelHeight;
        var pbgra = source.Format == PixelFormats.Pbgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);

        var srcStride = w * 4;
        var srcPixels = new byte[srcStride * h];
        pbgra.CopyPixels(srcPixels, srcStride, 0);

        var dstStride = w * 3;
        var dstPixels = new byte[dstStride * h];
        for (var y = 0; y < h; y++)
        {
            var sRow = y * srcStride;
            var dRow = y * dstStride;
            for (var x = 0; x < w; x++)
            {
                var si = sRow + x * 4;
                var di = dRow + x * 3;
                var invAlpha = 255 - srcPixels[si + 3];
                dstPixels[di] = (byte)Math.Min(255, srcPixels[si] + invAlpha);
                dstPixels[di + 1] = (byte)Math.Min(255, srcPixels[si + 1] + invAlpha);
                dstPixels[di + 2] = (byte)Math.Min(255, srcPixels[si + 2] + invAlpha);
            }
        }

        var flat = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, dstPixels, dstStride);
        flat.Freeze();
        return flat;
    }

    public static string FormatFileSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024.0:F0} KB";
        }

        return $"{bytes / (1024.0 * 1024.0):F1} MB";
    }

    private static ImageLoadResult Fail(string message) => new(false, null, null, message);
}
