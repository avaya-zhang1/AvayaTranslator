namespace AvayaTranslator.Core.Models;

public sealed class TextAction
{
    public const string BuiltInOcrActionId = "__ocr-image__";

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    public string Name { get; set; } = string.Empty;

    public string Prompt { get; set; } = string.Empty;

    public bool IsEnabled { get; set; } = true;

    public TextAction Clone()
    {
        return new TextAction
        {
            Id = Id,
            Name = Name,
            Prompt = Prompt,
            IsEnabled = IsEnabled
        };
    }

    /// <summary>
    /// 若内置默认操作未被用户改名，则随界面语言动态返回中/英文名称；用户自定义名称保持原样。
    /// </summary>
    public string GetDisplayName(bool isEnglish)
    {
        var trimmed = (Name ?? string.Empty).Trim();
        return Id switch
        {
            "polish-en" when trimmed is "英文润色" or "Polish English"
                => isEnglish ? "Polish English" : "英文润色",
            "translate-zh" when trimmed is "翻译成中文" or "Translate to Chinese"
                => isEnglish ? "Translate to Chinese" : "翻译成中文",
            "summarize-zh" when trimmed is "内容总结" or "Summarize"
                => isEnglish ? "Summarize" : "内容总结",
            BuiltInOcrActionId
                => isEnglish ? "Extract Image Text" : "识别图片文字",
            _ => trimmed
        };
    }

    public static TextAction CreateImageOcrAction(bool isEnglish)
    {
        return new TextAction
        {
            Id = BuiltInOcrActionId,
            Name = isEnglish ? "Extract Image Text" : "识别图片文字",
            IsEnabled = true,
            Prompt =
                "You are an accurate OCR (Optical Character Recognition) assistant. Extract and transcribe ALL visible text from the user's image faithfully in its original language(s). Preserve the original structure, paragraphs, line breaks, lists, tables (as Markdown tables if appropriate), and code or identifiers accurately. Do NOT translate unless explicitly instructed by the user's accompanying text. Output ONLY the extracted text without any introductory phrases, explanations, or extra commentary. If the image contains no readable text, briefly state that no readable text was found."
        };
    }

    public static List<TextAction> CreateDefaults(string? uiLanguage = null)
    {
        var isEnglish = string.Equals(uiLanguage, "en-US", StringComparison.OrdinalIgnoreCase);

        return
        [
            new TextAction
            {
                Id = "polish-en",
                Name = isEnglish ? "Polish English" : "英文润色",
                IsEnabled = true,
                Prompt =
                    "You are an expert English editor. Improve and polish the user's English text so that it is grammatically accurate, natural, clear, and idiomatic, while strictly preserving the original meaning, intent, and tone. Output ONLY the polished English text without any explanations, quotes, or extra commentary."
            },
            new TextAction
            {
                Id = "translate-zh",
                Name = isEnglish ? "Translate to Chinese" : "翻译成中文",
                IsEnabled = true,
                Prompt =
                    "你是一位专业的技术与商务翻译。请将用户提供的文本准确、自然、流畅地翻译为简体中文。保留专有名词、产品名、代码标识符和原有段落结构。只输出最终译文，不要添加额外解释或说明。"
            },
            new TextAction
            {
                Id = "summarize-zh",
                Name = isEnglish ? "Summarize" : "内容总结",
                IsEnabled = true,
                Prompt =
                    "你是一位高效的信息提炼助手。请使用简体中文对用户提供的文本进行结构化总结：先用一句话概括核心结论，再以简洁的要点列出关键信息；如果原文包含待办事项或风险点，请单独列出。不要编造原文未提及的信息。"
            }
        ];
    }
}
