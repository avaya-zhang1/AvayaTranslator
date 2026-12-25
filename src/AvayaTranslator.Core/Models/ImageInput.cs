namespace AvayaTranslator.Core.Models;

/// <summary>
/// 待发送给多模态大模型的图片输入（已规范化为 PNG/JPEG 字节，不写入历史文件）。
/// </summary>
public sealed record ImageInput(
    byte[] Bytes,
    string MimeType,
    string DisplayName,
    int Width,
    int Height)
{
    public long ByteLength => Bytes.LongLength;

    public string ToDataUrl() => $"data:{MimeType};base64,{Convert.ToBase64String(Bytes)}";
}
