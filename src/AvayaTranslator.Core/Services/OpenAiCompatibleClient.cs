using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AvayaTranslator.Core.Models;

namespace AvayaTranslator.Core.Services;

public readonly record struct StreamChunk(string AnswerDelta, string ReasoningDelta);

public sealed record ConnectionTestResult(bool Success, string Message, List<string> Models);

public sealed class OpenAiClientException(
    string message,
    Exception? inner = null,
    bool isVisionUnsupported = false,
    string? rawDetail = null) : Exception(message, inner)
{
    public bool IsVisionUnsupported { get; } = isVisionUnsupported;
    public string? RawDetail { get; } = rawDetail;
}

public sealed class OpenAiCompatibleClient : IDisposable
{
    private readonly object _clientLock = new();
    private HttpClient? _httpClient;
    private string? _clientFingerprint;

    /// <summary>
    /// 仅供自动化测试注入短超时，正常运行时为 null（使用 settings.TimeoutSeconds）。
    /// </summary>
    internal TimeSpan? StreamReadTimeoutOverride { get; set; }

    public static string NormalizeChatCompletionsUrl(string? baseUrl, bool isEnglish = false)
    {
        var raw = (baseUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new OpenAiClientException(isEnglish
                ? "Please enter an API Base URL in Settings."
                : "请先在设置中填写 API Base URL。");
        }

        if (!raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            raw = "https://" + raw;
        }

        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
        {
            throw new OpenAiClientException(isEnglish
                ? $"Invalid API Base URL: {raw}"
                : $"API Base URL 格式无效：{raw}");
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return uri.ToString();
        }

        var builder = new UriBuilder(uri);
        builder.Path = string.IsNullOrEmpty(path)
            ? "/v1/chat/completions"
            : path + "/chat/completions";

        return builder.Uri.ToString();
    }

    public static string NormalizeModelsUrl(string? baseUrl, bool isEnglish = false)
    {
        var chatUrl = NormalizeChatCompletionsUrl(baseUrl, isEnglish);
        var uri = new Uri(chatUrl);
        var builder = new UriBuilder(uri);
        var path = uri.AbsolutePath.TrimEnd('/');

        if (path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            builder.Path = path[..^"/chat/completions".Length] + "/models";
        }
        else
        {
            builder.Path = path + "/models";
        }

        return builder.Uri.ToString();
    }

    public static List<Dictionary<string, string>> BuildMessages(TextAction action, string inputText)
    {
        var prompt = (action.Prompt ?? string.Empty).Trim();
        var messages = new List<Dictionary<string, string>>();

        if (prompt.Contains("{{text}}", StringComparison.OrdinalIgnoreCase))
        {
            var merged = ReplaceCaseInsensitive(prompt, "{{text}}", inputText);
            messages.Add(new Dictionary<string, string>
            {
                ["role"] = "user",
                ["content"] = merged
            });
            return messages;
        }

        if (!string.IsNullOrWhiteSpace(prompt))
        {
            messages.Add(new Dictionary<string, string>
            {
                ["role"] = "system",
                ["content"] = prompt
            });
        }

        messages.Add(new Dictionary<string, string>
        {
            ["role"] = "user",
            ["content"] = inputText
        });

        return messages;
    }

    public static List<Dictionary<string, object>> BuildMultimodalMessages(TextAction action, string inputText, ImageInput? image)
    {
        if (image is null)
        {
            return BuildMessages(action, inputText)
                .Select(m => m.ToDictionary(kv => kv.Key, kv => (object)kv.Value))
                .ToList();
        }

        var prompt = (action.Prompt ?? string.Empty).Trim();
        var messages = new List<Dictionary<string, object>>();

        var imagePart = new Dictionary<string, object>
        {
            ["type"] = "image_url",
            ["image_url"] = new Dictionary<string, string>
            {
                ["url"] = image.ToDataUrl()
            }
        };

        if (prompt.Contains("{{text}}", StringComparison.OrdinalIgnoreCase))
        {
            var merged = ReplaceCaseInsensitive(prompt, "{{text}}", inputText ?? string.Empty).Trim();
            var parts = new List<object>();
            if (!string.IsNullOrWhiteSpace(merged))
            {
                parts.Add(new Dictionary<string, object>
                {
                    ["type"] = "text",
                    ["text"] = merged
                });
            }

            parts.Add(imagePart);
            messages.Add(new Dictionary<string, object>
            {
                ["role"] = "user",
                ["content"] = parts
            });
            return messages;
        }

        if (!string.IsNullOrWhiteSpace(prompt))
        {
            messages.Add(new Dictionary<string, object>
            {
                ["role"] = "system",
                ["content"] = prompt
            });
        }

        var userText = string.IsNullOrWhiteSpace(inputText)
            ? (action.Id == TextAction.BuiltInOcrActionId
                ? "Please extract and transcribe all visible text from this image."
                : "Please process the attached image according to the system instructions.")
            : inputText;

        messages.Add(new Dictionary<string, object>
        {
            ["role"] = "user",
            ["content"] = new List<object>
            {
                new Dictionary<string, object>
                {
                    ["type"] = "text",
                    ["text"] = userText
                },
                imagePart
            }
        });

        return messages;
    }

    public Task StreamActionAsync(
        AppSettings settings,
        TextAction action,
        string inputText,
        Action<StreamChunk> onChunk,
        CancellationToken cancellationToken)
    {
        return StreamActionAsync(settings, action, inputText, image: null, onChunk, cancellationToken);
    }

    public async Task StreamActionAsync(
        AppSettings settings,
        TextAction action,
        string inputText,
        ImageInput? image,
        Action<StreamChunk> onChunk,
        CancellationToken cancellationToken)
    {
        var en = settings.IsEnglishUi;
        var hasImage = image is not null;

        if (string.IsNullOrWhiteSpace(inputText) && !hasImage)
        {
            throw new OpenAiClientException(en ? "Please enter text or attach an image to process." : "请输入要处理的文本或添加图片。");
        }

        if (string.IsNullOrWhiteSpace(settings.Model))
        {
            throw new OpenAiClientException(en ? "Please select or enter a model name in Settings." : "请先在设置中填写或选择模型名称。");
        }

        var modelName = settings.Model.Trim();
        var url = NormalizeChatCompletionsUrl(settings.BaseUrl, en);
        var client = GetOrCreateClient(settings);
        var ioTimeout = StreamReadTimeoutOverride ?? TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 10, 600));

        var payload = new Dictionary<string, object>
        {
            ["model"] = modelName,
            ["messages"] = BuildMultimodalMessages(action, inputText, image),
            ["stream"] = true
        };

        var jsonBody = JsonSerializer.Serialize(payload);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        };

        ApplyHeaders(request, settings, acceptSse: true);

        HttpResponseMessage response;
        try
        {
            using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            headerCts.CancelAfter(ioTimeout);
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new OpenAiClientException(FormatTimeoutError(settings, en), ex);
        }
        catch (HttpRequestException ex)
        {
            throw new OpenAiClientException(FormatNetworkError(settings, ex, en), ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await SafeReadStringAsync(response.Content, cancellationToken, ioTimeout);
                throw CreateHttpException(response.StatusCode, errorBody, modelName, hasImage, en);
            }

            var sawAnyOutput = false;
            string? finishReason = null;
            void EmitChunk(StreamChunk chunk)
            {
                if (!string.IsNullOrEmpty(chunk.AnswerDelta) || !string.IsNullOrEmpty(chunk.ReasoningDelta))
                {
                    sawAnyOutput = true;
                }

                onChunk(chunk);
            }

            var contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (contentType.Contains("application/json", StringComparison.OrdinalIgnoreCase))
            {
                var body = await ReadBodyWithTimeoutAsync(response.Content, ioTimeout, settings, en, cancellationToken);
                EmitNonStreamingResponse(body, EmitChunk, ref finishReason, modelName, hasImage, en);
                if (hasImage && !sawAnyOutput)
                {
                    throw CreateEmptyImageResponseException(finishReason, en);
                }

                return;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var thinkParser = new ThinkTagStreamParser();
            var rawFallback = new StringBuilder();
            var sawSseData = false;

            while (true)
            {
                var line = await ReadLineWithIdleTimeoutAsync(reader, ioTimeout, settings, en, cancellationToken);
                if (line is null)
                {
                    break;
                }

                if (!sawSseData && rawFallback.Length < 16384)
                {
                    rawFallback.AppendLine(line);
                }

                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith(':'))
                {
                    continue;
                }

                if (!trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                sawSseData = true;
                var data = trimmed[5..].Trim();
                if (data == "[DONE]")
                {
                    break;
                }

                ParseSseJsonChunk(data, thinkParser, EmitChunk, ref finishReason, modelName, hasImage, en);
            }

            var flushed = thinkParser.Flush();
            if (!string.IsNullOrEmpty(flushed.AnswerDelta) || !string.IsNullOrEmpty(flushed.ReasoningDelta))
            {
                EmitChunk(new StreamChunk(flushed.AnswerDelta, flushed.ReasoningDelta));
            }

            // 兼容某些服务端返回非 SSE JSON 但未设置 application/json 响应头的情况
            if (!sawSseData && rawFallback.Length > 0)
            {
                EmitNonStreamingResponse(rawFallback.ToString(), EmitChunk, ref finishReason, modelName, hasImage, en);
            }

            if (hasImage && !sawAnyOutput)
            {
                throw CreateEmptyImageResponseException(finishReason, en);
            }
        }
    }

    public async Task<ConnectionTestResult> TestConnectionAndListModelsAsync(
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        var en = settings.IsEnglishUi;

        string modelsUrl;
        try
        {
            modelsUrl = NormalizeModelsUrl(settings.BaseUrl, en);
        }
        catch (OpenAiClientException ex)
        {
            return new ConnectionTestResult(false, ex.Message, []);
        }

        HttpClient client;
        try
        {
            client = ProxyHttpClientFactory.Create(settings);
        }
        catch (Exception ex)
        {
            return new ConnectionTestResult(false, ex.Message, []);
        }

        var ioTimeout = StreamReadTimeoutOverride ?? TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 10, 600));

        using (client)
        using (var request = new HttpRequestMessage(HttpMethod.Get, modelsUrl))
        {
            ApplyHeaders(request, settings, acceptSse: false);

            try
            {
                using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                reqCts.CancelAfter(ioTimeout);

                using var response = await client.SendAsync(request, reqCts.Token);
                var body = await SafeReadStringAsync(response.Content, reqCts.Token, ioTimeout);
                var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;

                if (!response.IsSuccessStatusCode)
                {
                    if (response.StatusCode == HttpStatusCode.NotFound)
                    {
                        return new ConnectionTestResult(
                            true,
                            en
                                ? "Network/proxy is reachable, but this server does not expose /models (404). Please enter a model name manually."
                                : "网络与代理已连通，但该服务未提供 /models 接口（404），请手动填写模型名称。",
                            []);
                    }

                    return new ConnectionTestResult(false, FormatHttpError(response.StatusCode, body, en), []);
                }

                // 防止企业 SSO 登录页或错误 URL 返回 HTTP 200 HTML 被误判为连接成功
                if (mediaType.Contains("text/html", StringComparison.OrdinalIgnoreCase) ||
                    body.TrimStart().StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
                    body.TrimStart().StartsWith("<html", StringComparison.OrdinalIgnoreCase))
                {
                    return new ConnectionTestResult(
                        false,
                        en
                            ? "Server returned an HTML page instead of JSON (possibly an SSO login page, proxy block page, or wrong Base URL)."
                            : "服务返回了 HTML 页面而非 JSON（可能是 SSO 登录页、代理拦截页或 Base URL 填写有误）。",
                        []);
                }

                var (validJson, models, jsonError) = TryParseModelIds(body, en);
                if (!validJson)
                {
                    return new ConnectionTestResult(false, jsonError, []);
                }

                var msg = models.Count > 0
                    ? (en ? $"Connected. Found {models.Count} available model(s)." : $"连接成功，已获取到 {models.Count} 个可用模型。")
                    : (en ? "Connected, but no models were returned. You can type a model name manually." : "连接成功，但接口未返回模型列表，可手动输入模型名称。");

                return new ConnectionTestResult(true, msg, models);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new ConnectionTestResult(false, en ? "Connection test cancelled." : "测试已取消。", []);
            }
            catch (OperationCanceledException)
            {
                return new ConnectionTestResult(false, FormatTimeoutError(settings, en), []);
            }
            catch (HttpRequestException ex)
            {
                return new ConnectionTestResult(false, FormatNetworkError(settings, ex, en), []);
            }
            catch (Exception ex)
            {
                return new ConnectionTestResult(false, en ? $"Connection failed: {ex.Message}" : $"连接失败：{ex.Message}", []);
            }
        }
    }

    private static async Task<string?> ReadLineWithIdleTimeoutAsync(
        StreamReader reader,
        TimeSpan idleTimeout,
        AppSettings settings,
        bool isEnglish,
        CancellationToken cancellationToken)
    {
        using var lineCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lineCts.CancelAfter(idleTimeout);

        try
        {
            return await reader.ReadLineAsync(lineCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new OpenAiClientException(FormatTimeoutError(settings, isEnglish), ex);
        }
    }

    private static async Task<string> ReadBodyWithTimeoutAsync(
        HttpContent content,
        TimeSpan timeout,
        AppSettings settings,
        bool isEnglish,
        CancellationToken cancellationToken)
    {
        using var bodyCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bodyCts.CancelAfter(timeout);

        try
        {
            return await content.ReadAsStringAsync(bodyCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new OpenAiClientException(FormatTimeoutError(settings, isEnglish), ex);
        }
    }

    private HttpClient GetOrCreateClient(AppSettings settings)
    {
        var fingerprint = settings.GetNetworkFingerprint();
        lock (_clientLock)
        {
            if (_httpClient is not null && _clientFingerprint == fingerprint)
            {
                return _httpClient;
            }

            HttpClient created;
            try
            {
                created = ProxyHttpClientFactory.Create(settings);
            }
            catch (Exception ex)
            {
                throw new OpenAiClientException(ex.Message, ex);
            }

            var old = _httpClient;
            _httpClient = created;
            _clientFingerprint = fingerprint;
            old?.Dispose();
            return created;
        }
    }

    private static void ApplyHeaders(HttpRequestMessage request, AppSettings settings, bool acceptSse)
    {
        if (!string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());
        }

        request.Headers.Accept.Clear();
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(acceptSse ? "text/event-stream" : "application/json"));
        request.Headers.UserAgent.ParseAdd("AvayaTranslator/1.0");
    }

    private static JsonNode? GetFirstChoice(JsonNode? root)
    {
        if (root?["choices"] is not JsonArray { Count: > 0 } choices)
        {
            return null;
        }

        return choices[0];
    }

    private static void ParseSseJsonChunk(
        string json,
        ThinkTagStreamParser thinkParser,
        Action<StreamChunk> onChunk,
        ref string? finishReason,
        string modelName,
        bool hasImage,
        bool isEnglish)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch
        {
            return;
        }

        var errorMsg = ExtractErrorMessage(root);
        if (!string.IsNullOrEmpty(errorMsg))
        {
            throw CreateApiErrorException(errorMsg, modelName, hasImage, isEnglish);
        }

        var choice = GetFirstChoice(root);
        if (choice is null)
        {
            return;
        }

        var fr = choice["finish_reason"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(fr))
        {
            finishReason = fr.Trim();
        }

        var delta = choice["delta"] ?? choice["message"];
        if (delta is null)
        {
            return;
        }

        var reasoningRaw = ExtractTextContent(delta["reasoning_content"]) ?? ExtractTextContent(delta["reasoning"]);
        var contentRaw = ExtractTextContent(delta["content"]);

        var answerDelta = string.Empty;
        var reasoningDelta = reasoningRaw ?? string.Empty;

        if (!string.IsNullOrEmpty(contentRaw))
        {
            var parsed = thinkParser.Feed(contentRaw);
            answerDelta = parsed.AnswerDelta;
            if (!string.IsNullOrEmpty(parsed.ReasoningDelta))
            {
                reasoningDelta += parsed.ReasoningDelta;
            }
        }

        if (!string.IsNullOrEmpty(answerDelta) || !string.IsNullOrEmpty(reasoningDelta))
        {
            onChunk(new StreamChunk(answerDelta, reasoningDelta));
        }
    }

    private static void EmitNonStreamingResponse(
        string json,
        Action<StreamChunk> onChunk,
        ref string? finishReason,
        string modelName,
        bool hasImage,
        bool isEnglish)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch
        {
            throw new OpenAiClientException(isEnglish
                ? "Server returned an unreadable response."
                : "服务端返回了无法解析的响应内容。");
        }

        var errorMsg = ExtractErrorMessage(root);
        if (!string.IsNullOrEmpty(errorMsg))
        {
            throw CreateApiErrorException(errorMsg, modelName, hasImage, isEnglish);
        }

        var choice = GetFirstChoice(root);
        var fr = choice?["finish_reason"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(fr))
        {
            finishReason = fr.Trim();
        }

        var message = choice?["message"];
        var content = ExtractTextContent(message?["content"]) ?? string.Empty;
        var reasoning = ExtractTextContent(message?["reasoning_content"]) ?? ExtractTextContent(message?["reasoning"]) ?? string.Empty;

        var parser = new ThinkTagStreamParser();
        var r1 = parser.Feed(content);
        var r2 = parser.Flush();

        var finalAnswer = r1.AnswerDelta + r2.AnswerDelta;
        var finalReasoning = reasoning + r1.ReasoningDelta + r2.ReasoningDelta;

        if (!string.IsNullOrEmpty(finalAnswer) || !string.IsNullOrEmpty(finalReasoning))
        {
            onChunk(new StreamChunk(finalAnswer, finalReasoning));
        }
    }

    private static (bool Valid, List<string> Models, string Error) TryParseModelIds(string json, bool isEnglish)
    {
        var result = new List<string>();
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch
        {
            return (false, result, isEnglish
                ? "Response is not valid JSON. Please check your Base URL or proxy configuration."
                : "接口返回的不是有效 JSON，请检查 Base URL 或代理配置。");
        }

        var errMsg = ExtractErrorMessage(root);
        if (!string.IsNullOrEmpty(errMsg))
        {
            return (false, result, isEnglish
                ? $"API returned an error: {errMsg}"
                : $"接口返回错误：{errMsg}");
        }

        var dataArray = root?["data"] as JsonArray
                        ?? root?["models"] as JsonArray
                        ?? root as JsonArray;

        if (dataArray is null)
        {
            return (false, result, isEnglish
                ? "Unexpected JSON format from /models endpoint (missing 'data' or 'models' array). Please verify the Base URL."
                : "/models 接口返回的 JSON 结构不符合预期（缺少 data 或 models 列表），请检查 Base URL。");
        }

        foreach (var item in dataArray)
        {
            var id = item?["id"]?.GetValue<string>() ?? item?["name"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(id))
            {
                result.Add(id.Trim());
            }
        }

        result.Sort(StringComparer.OrdinalIgnoreCase);
        return (true, result, string.Empty);
    }

    private static string? ExtractTextContent(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        if (node is JsonValue val && val.TryGetValue<string>(out var s))
        {
            return s;
        }

        if (node is JsonArray arr)
        {
            var sb = new StringBuilder();
            foreach (var item in arr)
            {
                var t = item?["text"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(t))
                {
                    sb.Append(t);
                }
            }

            return sb.ToString();
        }

        return null;
    }

    private static string? ExtractErrorMessage(JsonNode? root)
    {
        var err = root?["error"];
        if (err is null)
        {
            return null;
        }

        if (err is JsonValue val && val.TryGetValue<string>(out var s))
        {
            return s;
        }

        return err["message"]?.GetValue<string>() ?? err.ToJsonString();
    }

    private static async Task<string> SafeReadStringAsync(HttpContent content, CancellationToken ct, TimeSpan timeout)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            return await content.ReadAsStringAsync(cts.Token);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string FormatTimeoutError(AppSettings settings, bool isEnglish)
    {
        return isEnglish
            ? $"Request timed out ({settings.TimeoutSeconds}s). Please check your network or proxy settings."
            : $"请求超时（{settings.TimeoutSeconds} 秒），请检查网络或代理设置。";
    }

    /// <summary>
    /// 判断接口返回的错误是否表示当前模型不支持图片/视觉（多模态）输入。
    /// 覆盖 OpenAI、DeepSeek、LiteLLM、Avaya WebAI、OpenRouter、Ollama、LM Studio、vLLM、Qwen、Gemini/Claude 代理等常见报错。
    /// </summary>
    public static bool IsVisionUnsupportedError(HttpStatusCode? statusCode, string? errorDetail)
    {
        if (statusCode is HttpStatusCode.Unauthorized
            or HttpStatusCode.Forbidden
            or HttpStatusCode.ProxyAuthenticationRequired
            or HttpStatusCode.RequestTimeout
            or HttpStatusCode.RequestEntityTooLarge
            or HttpStatusCode.TooManyRequests
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout)
        {
            return false;
        }

        if (statusCode == HttpStatusCode.UnsupportedMediaType)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(errorDetail))
        {
            return false;
        }

        var d = errorDetail.Trim();

        bool Has(string token) => d.Contains(token, StringComparison.OrdinalIgnoreCase);

        if (Has("ChatCompletionRequestContent") ||
            Has("mmproj") ||
            Has("does not support image") ||
            Has("doesn't support image") ||
            Has("not support image") ||
            Has("images are not supported") ||
            Has("image is not supported") ||
            Has("cannot read image") ||
            Has("cannot process image") ||
            Has("does not support vision") ||
            Has("doesn't support vision") ||
            Has("not support vision") ||
            Has("vision is not supported") ||
            Has("vision not supported") ||
            Has("not a vision") ||
            Has("no vision") ||
            Has("does not support multimodal") ||
            Has("doesn't support multimodal") ||
            Has("not support multimodal") ||
            Has("multimodal is not supported") ||
            Has("multimodal not supported") ||
            Has("unsupported content type") ||
            Has("unsupported media type") ||
            Has("content must be a string") ||
            Has("不支持图片") ||
            Has("不支持图像") ||
            Has("不支持视觉") ||
            Has("不支持多模态"))
        {
            return true;
        }

        // image_url 仅在伴随类型/能力拒绝语境时视为不支持视觉，避免将视觉模型的图片尺寸/编码/下载报错误判
        if (Has("image_url") &&
            (Has("unknown variant") ||
             Has("invalid content") ||
             Has("invalid type") ||
             Has("only supported") ||
             Has("not supported") ||
             Has("unsupported") ||
             Has("does not support") ||
             Has("doesn't support") ||
             Has("not allowed") ||
             Has("unexpected") ||
             Has("unrecognized") ||
             Has("expected")))
        {
            return true;
        }

        // OpenAI / 兼容网关在纯文本模型收到数组 content 时常报 "expected a string, got array"
        if ((Has("expected a string") || Has("expected string")) &&
            (Has("array") || Has("content") || Has("messages")))
        {
            return true;
        }

        if (Has("image") &&
            (Has("not supported") || Has("unsupported") || Has("no endpoints") || Has("only supported") || Has("invalid content")))
        {
            return true;
        }

        return false;
    }

    private static OpenAiClientException CreateVisionUnsupportedException(string modelName, string? rawDetail, bool isEnglish)
    {
        var modelLabel = string.IsNullOrWhiteSpace(modelName)
            ? (isEnglish ? "(current model)" : "当前模型")
            : modelName;

        var message = isEnglish
            ? $"Model \"{modelLabel}\" does not support image recognition (vision input). Please switch to a vision-capable model (e.g. GPT-4o, Gemini, Claude, Qwen-VL) in Settings → Connection & Model."
            : $"当前模型「{modelLabel}」不支持图片识别（视觉输入）。请在「设置 → 连接与模型」中切换支持视觉的多模态模型（如 GPT-4o、Gemini、Claude、Qwen-VL 等）。";

        var detail = string.IsNullOrWhiteSpace(rawDetail)
            ? null
            : (rawDetail.Length > 260 ? rawDetail[..260] + "..." : rawDetail);

        if (!string.IsNullOrWhiteSpace(detail))
        {
            message = isEnglish
                ? $"{message}\nDetails: {detail}"
                : $"{message}\n接口详情：{detail}";
        }

        return new OpenAiClientException(message, isVisionUnsupported: true, rawDetail: detail);
    }

    private static OpenAiClientException CreateEmptyImageResponseException(string? finishReason, bool isEnglish)
    {
        if (!string.IsNullOrWhiteSpace(finishReason) &&
            (finishReason.Contains("content_filter", StringComparison.OrdinalIgnoreCase) ||
             finishReason.Contains("safety", StringComparison.OrdinalIgnoreCase) ||
             finishReason.Contains("prohibited", StringComparison.OrdinalIgnoreCase)))
        {
            return new OpenAiClientException(isEnglish
                ? $"No text was returned because the response was blocked by the model's content filter ({finishReason})."
                : $"未返回识别内容：请求触发了模型服务的内容安全过滤（{finishReason}）。");
        }

        return new OpenAiClientException(isEnglish
            ? "No readable text was returned by the model. The image may contain no text, or the current model may not support image input."
            : "模型未返回任何识别文字（可能是图片中无可识别内容，或当前模型未处理图片输入）。");
    }

    private static OpenAiClientException CreateApiErrorException(string errorMsg, string modelName, bool hasImage, bool isEnglish)
    {
        if (hasImage && IsVisionUnsupportedError(null, errorMsg))
        {
            return CreateVisionUnsupportedException(modelName, errorMsg, isEnglish);
        }

        return new OpenAiClientException(isEnglish
            ? $"Model service returned an error: {errorMsg}"
            : $"模型服务返回错误：{errorMsg}");
    }

    private static OpenAiClientException CreateHttpException(
        HttpStatusCode statusCode,
        string body,
        string modelName,
        bool hasImage,
        bool isEnglish)
    {
        var detail = ExtractBodyDetail(body);

        if (hasImage && statusCode == HttpStatusCode.RequestEntityTooLarge)
        {
            var msg = isEnglish
                ? "The image payload exceeds the server limit (413). Please try a smaller or cropped image."
                : "图片体积超出服务端限制（413），请尝试裁剪或压缩图片后重试。";
            return new OpenAiClientException(string.IsNullOrWhiteSpace(detail) ? msg : $"{msg}\n{(isEnglish ? "Details" : "详情")}：{detail}");
        }

        if (hasImage && IsVisionUnsupportedError(statusCode, detail))
        {
            return CreateVisionUnsupportedException(modelName, detail, isEnglish);
        }

        return new OpenAiClientException(FormatHttpError(statusCode, body, isEnglish));
    }

    private static string ExtractBodyDetail(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        try
        {
            var root = JsonNode.Parse(body);
            return ExtractErrorMessage(root) ?? string.Empty;
        }
        catch
        {
            return body.Length > 200 ? body[..200] + "..." : body;
        }
    }

    private static string FormatHttpError(HttpStatusCode statusCode, string body, bool isEnglish)
    {
        var detail = ExtractBodyDetail(body);

        var hint = isEnglish
            ? statusCode switch
            {
                HttpStatusCode.Unauthorized => "Authentication failed (401). Please check your API Key.",
                HttpStatusCode.Forbidden => "Access denied (403). Please check account permissions or gateway/proxy policies.",
                HttpStatusCode.NotFound => "Endpoint or model not found (404). Please check Base URL and model name.",
                HttpStatusCode.TooManyRequests => "Rate limit or quota exceeded (429).",
                HttpStatusCode.ProxyAuthenticationRequired => "Proxy authentication required (407). Please enter proxy credentials.",
                _ => $"Server returned HTTP {(int)statusCode} ({statusCode})."
            }
            : statusCode switch
            {
                HttpStatusCode.Unauthorized => "鉴权失败（401），请检查 API Key 是否正确。",
                HttpStatusCode.Forbidden => "拒绝访问（403），请检查账号权限或代理/网关策略。",
                HttpStatusCode.NotFound => "接口不存在（404），请检查 Base URL 或模型名称。",
                HttpStatusCode.TooManyRequests => "请求过于频繁或额度不足（429）。",
                HttpStatusCode.ProxyAuthenticationRequired => "代理服务器需要认证（407），请填写代理用户名和密码。",
                _ => $"服务返回 HTTP {(int)statusCode} ({statusCode})。"
            };

        if (string.IsNullOrWhiteSpace(detail))
        {
            return hint;
        }

        return isEnglish ? $"{hint}\nDetails: {detail}" : $"{hint}\n详情：{detail}";
    }

    private static string FormatNetworkError(AppSettings settings, HttpRequestException ex, bool isEnglish)
    {
        var proxyHint = isEnglish
            ? settings.ProxyMode switch
            {
                ProxyMode.Custom => $" (custom proxy {settings.ProxyProtocol}://{settings.ProxyHost}:{settings.ProxyPort})",
                ProxyMode.Direct => " (direct mode)",
                _ => " (system proxy)"
            }
            : settings.ProxyMode switch
            {
                ProxyMode.Custom => $"（当前使用独立代理 {settings.ProxyProtocol}://{settings.ProxyHost}:{settings.ProxyPort}）",
                ProxyMode.Direct => "（当前为直连模式）",
                _ => "（当前跟随系统代理）"
            };

        var inner = ex.InnerException?.Message;
        var msg = string.IsNullOrWhiteSpace(inner) ? ex.Message : $"{ex.Message} ({inner})";
        return isEnglish ? $"Network connection failed{proxyHint}: {msg}" : $"网络连接失败{proxyHint}：{msg}";
    }

    private static string ReplaceCaseInsensitive(string input, string search, string replacement)
    {
        var idx = input.IndexOf(search, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return input;
        }

        var sb = new StringBuilder(input.Length + replacement.Length);
        var pos = 0;
        while (idx >= 0)
        {
            sb.Append(input, pos, idx - pos);
            sb.Append(replacement);
            pos = idx + search.Length;
            idx = input.IndexOf(search, pos, StringComparison.OrdinalIgnoreCase);
        }

        sb.Append(input, pos, input.Length - pos);
        return sb.ToString();
    }

    public void Dispose()
    {
        lock (_clientLock)
        {
            _httpClient?.Dispose();
            _httpClient = null;
        }
    }
}
