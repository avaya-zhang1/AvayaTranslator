using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AvayaTranslator.Core.Models;

namespace AvayaTranslator.Core.Services;

public readonly record struct StreamChunk(string AnswerDelta, string ReasoningDelta);

public sealed record ConnectionTestResult(bool Success, string Message, List<string> Models);

public sealed class OpenAiClientException(string message, Exception? inner = null) : Exception(message, inner);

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

    public async Task StreamActionAsync(
        AppSettings settings,
        TextAction action,
        string inputText,
        Action<StreamChunk> onChunk,
        CancellationToken cancellationToken)
    {
        var en = settings.IsEnglishUi;

        if (string.IsNullOrWhiteSpace(inputText))
        {
            throw new OpenAiClientException(en ? "Please enter text to process." : "请输入要处理的文本。");
        }

        if (string.IsNullOrWhiteSpace(settings.Model))
        {
            throw new OpenAiClientException(en ? "Please select or enter a model name in Settings." : "请先在设置中填写或选择模型名称。");
        }

        var url = NormalizeChatCompletionsUrl(settings.BaseUrl, en);
        var client = GetOrCreateClient(settings);
        var ioTimeout = StreamReadTimeoutOverride ?? TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 10, 600));

        var payload = new Dictionary<string, object>
        {
            ["model"] = settings.Model.Trim(),
            ["messages"] = BuildMessages(action, inputText),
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
                throw new OpenAiClientException(FormatHttpError(response.StatusCode, errorBody, en));
            }

            var contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (contentType.Contains("application/json", StringComparison.OrdinalIgnoreCase))
            {
                var body = await ReadBodyWithTimeoutAsync(response.Content, ioTimeout, settings, en, cancellationToken);
                EmitNonStreamingResponse(body, onChunk, en);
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

                ParseSseJsonChunk(data, thinkParser, onChunk, en);
            }

            var flushed = thinkParser.Flush();
            if (!string.IsNullOrEmpty(flushed.AnswerDelta) || !string.IsNullOrEmpty(flushed.ReasoningDelta))
            {
                onChunk(new StreamChunk(flushed.AnswerDelta, flushed.ReasoningDelta));
            }

            // 兼容某些服务端返回非 SSE JSON 但未设置 application/json 响应头的情况
            if (!sawSseData && rawFallback.Length > 0)
            {
                EmitNonStreamingResponse(rawFallback.ToString(), onChunk, en);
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

    private static void ParseSseJsonChunk(string json, ThinkTagStreamParser thinkParser, Action<StreamChunk> onChunk, bool isEnglish)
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
            throw new OpenAiClientException(isEnglish
                ? $"Model service returned an error: {errorMsg}"
                : $"模型服务返回错误：{errorMsg}");
        }

        var choice = GetFirstChoice(root);
        if (choice is null)
        {
            return;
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

    private static void EmitNonStreamingResponse(string json, Action<StreamChunk> onChunk, bool isEnglish)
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
            throw new OpenAiClientException(isEnglish
                ? $"Model service returned an error: {errorMsg}"
                : $"模型服务返回错误：{errorMsg}");
        }

        var message = GetFirstChoice(root)?["message"];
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

    private static string FormatHttpError(HttpStatusCode statusCode, string body, bool isEnglish)
    {
        var detail = string.Empty;
        try
        {
            var root = JsonNode.Parse(body);
            detail = ExtractErrorMessage(root) ?? string.Empty;
        }
        catch
        {
            detail = body.Length > 200 ? body[..200] + "..." : body;
        }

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
