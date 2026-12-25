using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Controls;
using AvayaTranslator;
using AvayaTranslator.Core.Models;
using AvayaTranslator.Core.Services;
using AvayaTranslator.Services;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        return RunAllTestsAsync().GetAwaiter().GetResult();
    }

    private static async Task<int> RunAllTestsAsync()
    {
        var passed = 0;
        var failed = 0;

        async Task RunTest(string name, Func<Task> test)
        {
            try
            {
                await test();
                Console.WriteLine($"[PASS] {name}");
                passed++;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[FAIL] {name}: {ex.Message}");
                failed++;
            }
        }

        // 1. URL Normalization, Avaya Defaults & NeedsInitialSetup
        await RunTest("URL Normalization, Avaya Defaults & NeedsInitialSetup", () =>
        {
            var defaults = new AppSettings();
            AssertEqual("https://gateway.webai.avaya.com/v1", defaults.BaseUrl);
            AssertTrue(defaults.NeedsInitialSetup(), "Fresh settings should require initial setup");

            // HasCompletedInitialSetup=true must NOT mask missing API key on Avaya gateway or missing model
            defaults.HasCompletedInitialSetup = true;
            AssertTrue(defaults.NeedsInitialSetup(), "Avaya gateway with empty key/model must still need setup");

            defaults.ApiKey = "avaya-key-123";
            AssertTrue(defaults.NeedsInitialSetup(), "Missing model must still need setup");

            defaults.Model = "gpt-4o";
            AssertTrue(!defaults.NeedsInitialSetup(), "Configured Avaya settings should not prompt setup");

            // Third-party local gateway without API key but with model is valid
            var localOllama = new AppSettings
            {
                BaseUrl = "http://127.0.0.1:11434/v1",
                ApiKey = string.Empty,
                Model = "qwen2.5:14b"
            };
            AssertTrue(!localOllama.NeedsInitialSetup(), "Local keyless gateway with model should not prompt setup");

            // Dynamic bilingual display name for built-in defaults, preserving user custom names
            var zhActions = TextAction.CreateDefaults("zh-CN");
            AssertEqual("英文润色", zhActions[0].GetDisplayName(isEnglish: false));
            AssertEqual("Polish English", zhActions[0].GetDisplayName(isEnglish: true));
            AssertEqual("Translate to Chinese", zhActions[1].GetDisplayName(isEnglish: true));
            AssertEqual("Summarize", zhActions[2].GetDisplayName(isEnglish: true));

            zhActions[0].Name = "邮件润色";
            AssertEqual("邮件润色", zhActions[0].GetDisplayName(isEnglish: true), "Custom action name must be preserved");

            AssertEqual("https://gateway.webai.avaya.com/v1/chat/completions",
                OpenAiCompatibleClient.NormalizeChatCompletionsUrl(AppSettings.DefaultAvayaBaseUrl));
            AssertEqual("https://gateway.webai.avaya.com/v1/models",
                OpenAiCompatibleClient.NormalizeModelsUrl(AppSettings.DefaultAvayaBaseUrl));
            AssertEqual("https://api.openai.com/v1/chat/completions",
                OpenAiCompatibleClient.NormalizeChatCompletionsUrl("https://api.openai.com"));
            AssertEqual("https://api.openai.com/v1/chat/completions",
                OpenAiCompatibleClient.NormalizeChatCompletionsUrl("https://api.openai.com/v1/"));
            AssertEqual("https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions",
                OpenAiCompatibleClient.NormalizeChatCompletionsUrl("https://dashscope.aliyuncs.com/compatible-mode/v1"));
            AssertEqual("https://custom.local/openai/v1/chat/completions",
                OpenAiCompatibleClient.NormalizeChatCompletionsUrl("https://custom.local/openai/v1/chat/completions"));
            AssertEqual("https://dashscope.aliyuncs.com/compatible-mode/v1/models",
                OpenAiCompatibleClient.NormalizeModelsUrl("https://dashscope.aliyuncs.com/compatible-mode/v1"));
            return Task.CompletedTask;
        });

        // 2. DPAPI Roundtrip
        await RunTest("DPAPI Credential Protection", () =>
        {
            const string secret = "sk-test-secret-1234567890-avaya";
            var enc = CredentialProtector.Protect(secret);
            AssertTrue(enc.StartsWith("dpapi:", StringComparison.Ordinal), "Encrypted blob should start with dpapi:");
            AssertTrue(!enc.Contains(secret, StringComparison.Ordinal), "Encrypted blob must not contain plaintext");
            AssertEqual(secret, CredentialProtector.Unprotect(enc));
            AssertEqual(string.Empty, CredentialProtector.Unprotect("invalid-blob"));
            AssertEqual(string.Empty, CredentialProtector.Protect(""));
            return Task.CompletedTask;
        });

        // 3. ThinkTagStreamParser split across chunks
        await RunTest("ThinkTagStreamParser Split Chunks", () =>
        {
            var parser = new ThinkTagStreamParser();
            var chunks = new[] { "<th", "ink>Analyze ", "step 1</th", "ink>\r\n\r\nPolished ", "sentence.<t" };
            var ans = new StringBuilder();
            var reas = new StringBuilder();
            foreach (var c in chunks)
            {
                var r = parser.Feed(c);
                ans.Append(r.AnswerDelta);
                reas.Append(r.ReasoningDelta);
            }
            var tail = parser.Flush();
            ans.Append(tail.AnswerDelta);
            reas.Append(tail.ReasoningDelta);

            AssertEqual("Analyze step 1", reas.ToString());
            AssertEqual("Polished sentence.<t", ans.ToString());
            return Task.CompletedTask;
        });

        // 4. BuildMessages & {{text}} placeholder
        await RunTest("Prompt & {{text}} Message Builder", () =>
        {
            var standard = new TextAction { Name = "Polish", Prompt = "Polish English." };
            var m1 = OpenAiCompatibleClient.BuildMessages(standard, "hello world");
            AssertEqual(2, m1.Count);
            AssertEqual("system", m1[0]["role"]);
            AssertEqual("user", m1[1]["role"]);
            AssertEqual("hello world", m1[1]["content"]);

            var templated = new TextAction { Name = "Custom", Prompt = "Rewrite formally:\n{{text}}\nDone." };
            var m2 = OpenAiCompatibleClient.BuildMessages(templated, "hi there");
            AssertEqual(1, m2.Count);
            AssertEqual("user", m2[0]["role"]);
            AssertEqual("Rewrite formally:\nhi there\nDone.", m2[0]["content"]);
            return Task.CompletedTask;
        });

        // 5. Settings & Actions Persistence
        await RunTest("Settings & Actions Persistence", () =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "AvayaTranslatorTest_" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                var svc = new SettingsService(tempDir);
                var s = new AppSettings
                {
                    BaseUrl = "http://127.0.0.1:11434/v1",
                    ApiKey = "sk-my-api-key",
                    Model = "qwen2.5:14b",
                    ProxyMode = ProxyMode.Custom,
                    ProxyProtocol = ProxyProtocol.Socks5,
                    ProxyHost = "127.0.0.1",
                    ProxyPort = 10808,
                    ProxyUsername = "user1",
                    ProxyPassword = "proxy-secret-password",
                    MinimizeToTray = false,
                    UiLanguage = "en-US"
                };
                svc.SaveSettings(s);

                var rawJson = File.ReadAllText(svc.SettingsFilePath);
                AssertTrue(!rawJson.Contains("sk-my-api-key"), "API key must not be stored in plaintext");
                AssertTrue(!rawJson.Contains("proxy-secret-password"), "Proxy password must not be stored in plaintext");

                var loaded = svc.LoadSettings();
                AssertEqual("sk-my-api-key", loaded.ApiKey);
                AssertEqual("proxy-secret-password", loaded.ProxyPassword);
                AssertEqual(ProxyMode.Custom, loaded.ProxyMode);
                AssertEqual(ProxyProtocol.Socks5, loaded.ProxyProtocol);
                AssertEqual(false, loaded.MinimizeToTray);
                AssertEqual("en-US", loaded.UiLanguage);

                var actions = svc.LoadActions();
                AssertEqual(3, actions.Count, "Default actions count");
                actions.Add(new TextAction { Name = "中译英", Prompt = "Translate to English.", IsEnabled = true });
                svc.SaveActions(actions);

                var reloadedActions = svc.LoadActions();
                AssertEqual(4, reloadedActions.Count);
                AssertEqual("中译英", reloadedActions[3].Name);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
            return Task.CompletedTask;
        });

        // 6. Mock OpenAI SSE Streaming (with empty choices[] usage frame), /models & English diagnostics
        await RunTest("Mock OpenAI SSE Streaming, Empty Choices Frame & English Diagnostics", async () =>
        {
            var port = GetFreePort();
            using var server = new HttpListener();
            server.Prefixes.Add($"http://127.0.0.1:{port}/");
            server.Start();

            using var serverCts = new CancellationTokenSource();
            var serverTask = Task.Run(async () =>
            {
                while (!serverCts.IsCancellationRequested)
                {
                    HttpListenerContext ctx;
                    try
                    {
                        ctx = await server.GetContextAsync();
                    }
                    catch
                    {
                        break;
                    }

                    if (ctx.Request.Url!.AbsolutePath == "/v1/models")
                    {
                        var body = """{"data":[{"id":"gpt-4o-mini"},{"id":"deepseek-r1"}]}""";
                        var bytes = Encoding.UTF8.GetBytes(body);
                        ctx.Response.ContentType = "application/json";
                        await ctx.Response.OutputStream.WriteAsync(bytes);
                        ctx.Response.Close();
                    }
                    else if (ctx.Request.Url.AbsolutePath == "/v1/chat/completions")
                    {
                        ctx.Response.ContentType = "text/event-stream; charset=utf-8";
                        var sseLines = new[]
                        {
                            "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"Checking grammar...\"}}]}\n\n",
                            "data: {\"choices\":[{\"delta\":{\"content\":\"<th\"}}]}\n\n",
                            "data: {\"choices\":[{\"delta\":{\"content\":\"ink>More thought</think>\\n\\nHello, \"}}]}\n\n",
                            "data: {\"choices\":[{\"delta\":{\"content\":\"this is polished!\"}}]}\n\n",
                            "data: {\"choices\":[],\"usage\":{\"total_tokens\":42}}\n\n",
                            "data: [DONE]\n\n"
                        };
                        foreach (var l in sseLines)
                        {
                            var bytes = Encoding.UTF8.GetBytes(l);
                            await ctx.Response.OutputStream.WriteAsync(bytes);
                            await ctx.Response.OutputStream.FlushAsync();
                        }
                        ctx.Response.Close();
                    }
                }
            });

            try
            {
                using var client = new OpenAiCompatibleClient();
                var settings = new AppSettings
                {
                    BaseUrl = $"http://127.0.0.1:{port}",
                    ApiKey = "test-key",
                    Model = "deepseek-r1",
                    ProxyMode = ProxyMode.Direct,
                    UiLanguage = "en-US"
                };

                var testRes = await client.TestConnectionAndListModelsAsync(settings, CancellationToken.None);
                AssertTrue(testRes.Success, "Connection test should succeed: " + testRes.Message);
                AssertTrue(testRes.Message.Contains("Connected", StringComparison.OrdinalIgnoreCase),
                    "English UI should receive English diagnostic message, got: " + testRes.Message);
                AssertEqual(2, testRes.Models.Count);

                var ans = new StringBuilder();
                var reas = new StringBuilder();
                await client.StreamActionAsync(
                    settings,
                    TextAction.CreateDefaults()[0],
                    "helo, this polished",
                    chunk =>
                    {
                        ans.Append(chunk.AnswerDelta);
                        reas.Append(chunk.ReasoningDelta);
                    },
                    CancellationToken.None);

                AssertEqual("Hello, this is polished!", ans.ToString());
                AssertEqual("Checking grammar...More thought", reas.ToString());
            }
            finally
            {
                serverCts.Cancel();
                server.Stop();
                await serverTask;
            }
        });

        // 7. Stalled SSE Stream Enforces Idle Read Timeout
        await RunTest("Stalled SSE Stream Enforces Read Timeout", async () =>
        {
            var port = GetFreePort();
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();

            var serverTask = Task.Run(async () =>
            {
                using var tcp = await listener.AcceptTcpClientAsync();
                await using var stream = tcp.GetStream();
                var buf = new byte[4096];
                _ = await stream.ReadAsync(buf);
                var headers = "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nTransfer-Encoding: chunked\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(headers));
                await stream.FlushAsync();
                await Task.Delay(1200);
            });

            try
            {
                using var client = new OpenAiCompatibleClient
                {
                    StreamReadTimeoutOverride = TimeSpan.FromMilliseconds(220)
                };
                var settings = new AppSettings
                {
                    BaseUrl = $"http://127.0.0.1:{port}/v1",
                    Model = "dummy",
                    ProxyMode = ProxyMode.Direct,
                    UiLanguage = "en-US"
                };

                var timedOut = false;
                try
                {
                    await client.StreamActionAsync(settings, TextAction.CreateDefaults()[0], "hello", _ => { }, CancellationToken.None);
                }
                catch (OpenAiClientException ex)
                {
                    timedOut = ex.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase);
                }

                AssertTrue(timedOut, "Stalled SSE stream should throw timeout OpenAiClientException");
            }
            finally
            {
                listener.Stop();
                await serverTask;
            }
        });

        // 8. HTML Login Page on /models Must Fail Connection Test
        await RunTest("HTML Login Page Rejected on /models Test", async () =>
        {
            var port = GetFreePort();
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();

            var serverTask = Task.Run(async () =>
            {
                using var tcp = await listener.AcceptTcpClientAsync();
                await using var stream = tcp.GetStream();
                var buf = new byte[4096];
                _ = await stream.ReadAsync(buf);
                const string html = "<!DOCTYPE html><html><body>SSO Login Required</body></html>";
                var resp = $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {Encoding.UTF8.GetByteCount(html)}\r\nConnection: close\r\n\r\n{html}";
                await stream.WriteAsync(Encoding.UTF8.GetBytes(resp));
                await stream.FlushAsync();
            });

            try
            {
                using var client = new OpenAiCompatibleClient();
                var settings = new AppSettings
                {
                    BaseUrl = $"http://127.0.0.1:{port}/v1",
                    ProxyMode = ProxyMode.Direct,
                    UiLanguage = "en-US"
                };

                var res = await client.TestConnectionAndListModelsAsync(settings, CancellationToken.None);
                await serverTask;
                AssertTrue(!res.Success, "HTML login page must NOT be reported as successful connection");
                AssertTrue(res.Message.Contains("HTML", StringComparison.OrdinalIgnoreCase),
                    "Error message should mention HTML page, got: " + res.Message);
            }
            finally
            {
                listener.Stop();
            }
        });

        // 9. Independent Proxy Routing Verification
        await RunTest("Independent Proxy Routing Verification", async () =>
        {
            var proxyPort = GetFreePort();
            var proxyHit = false;
            string? seenRequestLine = null;

            using var proxyListener = new TcpListener(IPAddress.Loopback, proxyPort);
            proxyListener.Start();

            var proxyTask = Task.Run(async () =>
            {
                using var tcp = await proxyListener.AcceptTcpClientAsync();
                proxyHit = true;
                await using var stream = tcp.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                seenRequestLine = await reader.ReadLineAsync();
                while (true)
                {
                    var h = await reader.ReadLineAsync();
                    if (string.IsNullOrEmpty(h)) break;
                }

                const string json = """{"data":[{"id":"proxied-model"}]}""";
                var resp = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(json)}\r\nConnection: close\r\n\r\n{json}";
                var bytes = Encoding.UTF8.GetBytes(resp);
                await stream.WriteAsync(bytes);
                await stream.FlushAsync();
            });

            try
            {
                using var client = new OpenAiCompatibleClient();
                var settings = new AppSettings
                {
                    BaseUrl = "http://mock-openai.example.test/v1",
                    ApiKey = "k",
                    Model = "proxied-model",
                    ProxyMode = ProxyMode.Custom,
                    ProxyProtocol = ProxyProtocol.Http,
                    ProxyHost = "127.0.0.1",
                    ProxyPort = proxyPort,
                    BypassProxyOnLocal = false
                };

                var res = await client.TestConnectionAndListModelsAsync(settings, CancellationToken.None);
                await proxyTask.WaitAsync(TimeSpan.FromSeconds(5));
                AssertTrue(proxyHit, "Custom independent proxy was not contacted");
                AssertTrue(res.Success, "Request through custom proxy should succeed: " + res.Message);
                AssertEqual(1, res.Models.Count);
                AssertEqual("proxied-model", res.Models[0]);
                AssertTrue(seenRequestLine?.Contains("http://mock-openai.example.test/v1/models", StringComparison.Ordinal) == true,
                    $"Proxy should receive absolute URI request line, got: {seenRequestLine}");
            }
            finally
            {
                proxyListener.Stop();
            }
        });

        // 10. MarkdownFlowRenderer handles >hello without hanging
        await RunTest("MarkdownFlowRenderer Blockquote Without Space (>hello)", () => RunOnStaThread(() =>
        {
            var doc = MarkdownFlowRenderer.Render(">hello\n>second line\n\nNormal paragraph\n>quoted after para");
            AssertTrue(doc.Blocks.Count >= 3, $"Expected at least 3 blocks, got {doc.Blocks.Count}");
        }));

        // 11. ApiSetupWindow Provider Switch Isolates Avaya API Key from Third-Party
        await RunTest("ApiSetupWindow Provider Switch Credential Isolation", () => RunOnStaThread(() =>
        {
            var app = new App();
            app.InitializeComponent();
            L.SetLanguage("en-US");

            var settings = new AppSettings
            {
                BaseUrl = AppSettings.DefaultAvayaBaseUrl,
                ApiKey = "AVAYA-SECRET-KEY-DO-NOT-LEAK",
                Model = "avaya-model",
                UiLanguage = "en-US"
            };
            using var ai = new OpenAiCompatibleClient();
            var setup = new ApiSetupWindow(settings, ai);

            ((RadioButton)setup.FindName("ThirdPartyProviderRadio")).IsChecked = true;
            var thirdPartyUrl = ((TextBox)setup.FindName("BaseUrlTextBox")).Text;
            var thirdPartyKey = ((PasswordBox)setup.FindName("ApiKeyPasswordBox")).Password;
            var thirdPartyModel = ((ComboBox)setup.FindName("ModelComboBox")).Text;

            AssertEqual("https://api.openai.com/v1", thirdPartyUrl);
            AssertEqual(string.Empty, thirdPartyKey, "Avaya API key must NOT carry over to third-party provider");
            AssertEqual(string.Empty, thirdPartyModel, "Avaya model must NOT carry over to third-party provider");

            // Switching back to Avaya should restore Avaya draft key cleanly
            ((PasswordBox)setup.FindName("ApiKeyPasswordBox")).Password = "THIRD-PARTY-KEY";
            ((RadioButton)setup.FindName("AvayaProviderRadio")).IsChecked = true;
            AssertEqual(AppSettings.DefaultAvayaBaseUrl, ((TextBox)setup.FindName("BaseUrlTextBox")).Text);
            AssertEqual("AVAYA-SECRET-KEY-DO-NOT-LEAK", ((PasswordBox)setup.FindName("ApiKeyPasswordBox")).Password);
        }));

        // 12. UpdateService Security, Check, 403 Fallback (?query), Stalled Timeout & Strict SHA256
        await RunTest("UpdateService Check, Security, 403 Fallback & Strict SHA256", async () =>
        {
            AssertTrue(UpdateService.IsNewerVersion("v1.0.3", "1.0.2"), "v1.0.3 > 1.0.2");
            AssertTrue(!UpdateService.IsNewerVersion("v1.0.2", "1.0.2"), "equal versions should not be newer");
            AssertTrue(!UpdateService.IsNewerVersion("v1.0.1", "1.0.2"), "older version should not be newer");
            AssertTrue(UpdateService.IsNewerVersion("v2.0.0", "1.9.9"), "v2.0.0 > 1.9.9");

            // Security helpers
            AssertTrue(UpdateService.IsSafeAssetFileName("AvayaTranslator-v1.0.3-win-x64-lite.exe"), "Normal filename valid");
            AssertTrue(!UpdateService.IsSafeAssetFileName(@"..\..\evil.exe"), "Path traversal must be rejected");
            AssertTrue(!UpdateService.IsSafeAssetFileName(@"C:\Windows\evil.exe"), "Rooted path must be rejected");
            AssertTrue(!UpdateService.IsSafeAssetFileName("sub/file.exe"), "Slash in filename must be rejected");
            AssertTrue(UpdateService.IsSafeWebUrl("https://github.com/avaya-zhang1/AvayaTranslator"), "HTTPS URL valid");
            AssertTrue(!UpdateService.IsSafeWebUrl("file:///C:/Windows/System32/calc.exe"), "file:// URL must be rejected");
            AssertTrue(!UpdateService.IsSafeWebUrl("ms-msdt:/id"), "Non-HTTP(S) URI must be rejected");

            var sampleBytes = Encoding.UTF8.GetBytes("AvayaTranslator-Fake-Binary-Payload-v1.1.0");
            var goodHash = Convert.ToHexString(SHA256.HashData(sampleBytes));
            var badHash = new string('0', 64);

            AssertEqual(goodHash, UpdateService.ParseExpectedSha256(
                $"{goodHash}  AvayaTranslator-v1.1.0-win-x64-lite.exe\n{badHash}  other.zip",
                "AvayaTranslator-v1.1.0-win-x64-lite.exe"));

            var port = GetFreePort();
            using var server = new HttpListener();
            server.Prefixes.Add($"http://127.0.0.1:{port}/");
            server.Start();

            using var cts = new CancellationTokenSource();
            var returnRateLimit = false;
            var checksumMode = "good"; // good | bad | error500

            var serverTask = Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    HttpListenerContext ctx;
                    try { ctx = await server.GetContextAsync(); }
                    catch { break; }

                    var path = ctx.Request.Url!.AbsolutePath;
                    if (path == "/api/latest")
                    {
                        if (returnRateLimit)
                        {
                            ctx.Response.StatusCode = 403;
                            ctx.Response.Close();
                            continue;
                        }

                        var json = $$"""
                        {
                          "tag_name": "v1.1.0",
                          "html_url": "http://127.0.0.1:{{port}}/releases/tag/v1.1.0",
                          "body": "## Release v1.1.0\n- Test note",
                          "assets": [
                            {"name": "AvayaTranslator-v1.1.0-win-x64-lite.exe", "browser_download_url": "http://127.0.0.1:{{port}}/files/lite.exe", "size": {{sampleBytes.Length}}},
                            {"name": "SHA256SUMS.txt", "browser_download_url": "http://127.0.0.1:{{port}}/files/SHA256SUMS.txt", "size": 120}
                          ]
                        }
                        """;
                        var b = Encoding.UTF8.GetBytes(json);
                        ctx.Response.ContentType = "application/json";
                        await ctx.Response.OutputStream.WriteAsync(b);
                        ctx.Response.Close();
                    }
                    else if (path == "/releases/latest")
                    {
                        ctx.Response.StatusCode = 302;
                        ctx.Response.RedirectLocation = $"http://127.0.0.1:{port}/releases/tag/v1.2.0?ref=corp_proxy";
                        ctx.Response.Close();
                    }
                    else if (path == "/releases/tag/v1.2.0")
                    {
                        ctx.Response.StatusCode = 200;
                        ctx.Response.Close();
                    }
                    else if (path == "/files/SHA256SUMS.txt")
                    {
                        if (checksumMode == "error500")
                        {
                            ctx.Response.StatusCode = 500;
                            ctx.Response.Close();
                            continue;
                        }

                        var h = checksumMode == "bad" ? badHash : goodHash;
                        var b = Encoding.UTF8.GetBytes($"{h}  AvayaTranslator-v1.1.0-win-x64-lite.exe\n");
                        await ctx.Response.OutputStream.WriteAsync(b);
                        ctx.Response.Close();
                    }
                    else if (path == "/files/lite.exe")
                    {
                        ctx.Response.ContentLength64 = sampleBytes.Length;
                        await ctx.Response.OutputStream.WriteAsync(sampleBytes);
                        ctx.Response.Close();
                    }
                }
            });

            var downloadDir = Path.Combine(Path.GetTempPath(), "AvayaTranslatorUpdateTest_" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                var svc = new UpdateService();
                var settings = new AppSettings { ProxyMode = ProxyMode.Direct, UiLanguage = "en-US" };

                // Case A: Normal API check + verified download
                var check = await svc.CheckForUpdatesAsync(
                    settings, "1.0.2", CancellationToken.None,
                    $"http://127.0.0.1:{port}/api/latest",
                    $"http://127.0.0.1:{port}/releases/latest");
                AssertTrue(check.Success && check.HasUpdate, "API check should find v1.1.0");
                AssertEqual("1.1.0", check.LatestVersion);

                var asset = UpdateService.SelectPreferredAsset(check.Assets, preferStandalone: false);
                AssertTrue(asset is not null, "Lite asset should be selected");

                var dlOk = await svc.DownloadAndVerifyAsync(settings, check, asset!, downloadDir, null, CancellationToken.None);
                AssertTrue(dlOk.Success && dlOk.ChecksumVerified, "Valid checksum download should succeed: " + dlOk.Message);
                AssertTrue(File.Exists(dlOk.LocalFilePath!), "Downloaded file must exist");

                // Case B: Tampered checksum must fail and leave no .downloading file behind
                checksumMode = "bad";
                var dlBad = await svc.DownloadAndVerifyAsync(settings, check, asset!, downloadDir, null, CancellationToken.None);
                AssertTrue(!dlBad.Success, "Tampered checksum download must fail");
                AssertEqual(0, Directory.GetFiles(downloadDir, "*.downloading").Length, "Temp .downloading file must be cleaned up");

                // Case C: SHA256SUMS.txt HTTP 500 must fail strictly (no silent downgrade)
                checksumMode = "error500";
                var dlNoSum = await svc.DownloadAndVerifyAsync(settings, check, asset!, downloadDir, null, CancellationToken.None);
                AssertTrue(!dlNoSum.Success, "Failed SHA256SUMS.txt fetch must not silently succeed");

                // Case D: Unsafe path traversal asset name must be rejected
                var evilAsset = new UpdateReleaseAsset(@"..\..\evil.exe", $"http://127.0.0.1:{port}/files/lite.exe", 10);
                var dlEvil = await svc.DownloadAndVerifyAsync(settings, check, evilAsset, downloadDir, null, CancellationToken.None);
                AssertTrue(!dlEvil.Success, "Path traversal asset name must be rejected");

                // Case E: API 403 rate limit falls back cleanly and strips ?ref=corp_proxy
                returnRateLimit = true;
                var checkFallback = await svc.CheckForUpdatesAsync(
                    settings, "1.0.2", CancellationToken.None,
                    $"http://127.0.0.1:{port}/api/latest",
                    $"http://127.0.0.1:{port}/releases/latest");
                AssertTrue(checkFallback.Success && checkFallback.HasUpdate, "403 redirect fallback should find v1.2.0");
                AssertEqual("1.2.0", checkFallback.LatestVersion);
                AssertTrue(!checkFallback.ReleaseUrl.Contains('?'), "Fallback release URL should not contain query params");

                // Case F: Stalled download stream enforces idle timeout and cleans up temp file
                var stallPort = GetFreePort();
                using var stallListener = new TcpListener(IPAddress.Loopback, stallPort);
                stallListener.Start();
                var stallTask = Task.Run(async () =>
                {
                    using var tcp = await stallListener.AcceptTcpClientAsync();
                    await using var s = tcp.GetStream();
                    var buf = new byte[4096];
                    _ = await s.ReadAsync(buf);
                    await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 100000\r\n\r\npartial"));
                    await s.FlushAsync();
                    await Task.Delay(900);
                });
                try
                {
                    var stallSvc = new UpdateService { DownloadIdleTimeoutOverride = TimeSpan.FromMilliseconds(200) };
                    var stallRelease = new UpdateCheckResult(true, true, "1.0.2", "1.3.0", $"http://127.0.0.1:{stallPort}", "", [], "");
                    var stallAsset = new UpdateReleaseAsset("AvayaTranslator-v1.3.0-win-x64-lite.exe", $"http://127.0.0.1:{stallPort}/bin.exe", 100000);
                    var dlStall = await stallSvc.DownloadAndVerifyAsync(settings, stallRelease, stallAsset, downloadDir, null, CancellationToken.None);
                    AssertTrue(!dlStall.Success && dlStall.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase),
                        "Stalled download should time out cleanly, got: " + dlStall.Message);
                    AssertEqual(0, Directory.GetFiles(downloadDir, "*.downloading").Length, "Stalled download must clean up temp file");
                }
                finally
                {
                    stallListener.Stop();
                    await stallTask;
                }
            }
            finally
            {
                cts.Cancel();
                server.Stop();
                await serverTask;
                if (Directory.Exists(downloadDir)) Directory.Delete(downloadDir, true);
            }
        });

        Console.WriteLine($"\nSummary: {passed} passed, {failed} failed.");
        return failed == 0 ? 0 : 1;
    }

    private static Task RunOnStaThread(Action action)
    {
        var tcs = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private static void AssertEqual<T>(T expected, T actual, string? msg = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new Exception($"{msg ?? "Assertion failed"}: expected '{expected}', got '{actual}'");
        }
    }

    private static void AssertTrue(bool condition, string msg)
    {
        if (!condition) throw new Exception(msg);
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
