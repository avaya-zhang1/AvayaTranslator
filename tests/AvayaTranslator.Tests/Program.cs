using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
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

        // 11. ApiSetupWindow Provider Switch, Fluent Theme & SettingsWindow History Cap UI
        await RunTest("WPF UI: ApiSetupWindow Isolation, Fluent Theme, Dark Markdown & History Cap", () => RunOnStaThread(() =>
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/AvayaTranslator;component/Themes/AppStyles.xaml", UriKind.Relative)
            });
            L.SetLanguage("en-US");

            // A. ApiSetupWindow provider credential isolation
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

            ((PasswordBox)setup.FindName("ApiKeyPasswordBox")).Password = "THIRD-PARTY-KEY";
            ((RadioButton)setup.FindName("AvayaProviderRadio")).IsChecked = true;
            AssertEqual(AppSettings.DefaultAvayaBaseUrl, ((TextBox)setup.FindName("BaseUrlTextBox")).Text);
            AssertEqual("AVAYA-SECRET-KEY-DO-NOT-LEAK", ((PasswordBox)setup.FindName("ApiKeyPasswordBox")).Password);
            setup.Close();

            // B. Fluent Light / Dark Theme Switching, System Watcher & Dark Markdown
            ThemeService.ApplyTheme(AppThemeMode.Dark);
            AssertTrue(ThemeService.IsDark, "Dark mode should be active");
            var darkDoc = MarkdownFlowRenderer.Render("## Title\n>quote\n`code`\n- item", isDark: true);
            AssertTrue(darkDoc.Blocks.Count >= 4, "Dark Markdown should render all blocks");

            // System theme follow-mode live refresh test (Finding #5)
            var fakeOsDark = false;
            ThemeService.SystemDarkThemeDetectorOverride = () => fakeOsDark;
            try
            {
                ThemeService.ApplyTheme(AppThemeMode.System);
                AssertTrue(!ThemeService.IsDark, "System mode should start Light when OS is Light");

                fakeOsDark = true;
                ThemeService.RefreshSystemThemeIfFollowing();
                AssertTrue(ThemeService.IsDark, "System mode must update to Dark when OS switches to Dark");

                ThemeService.ApplyTheme(AppThemeMode.Light);
                ThemeService.RefreshSystemThemeIfFollowing();
                AssertTrue(!ThemeService.IsDark, "Explicit Light mode must NOT be overridden by OS Dark");
            }
            finally
            {
                ThemeService.SystemDarkThemeDetectorOverride = null;
            }

            ThemeService.ApplyTheme(AppThemeMode.Light);
            AssertTrue(!ThemeService.IsDark, "Light mode should be active");

            // C. SettingsWindow History Cap (N <= 20), MinWidth English Actions Layout (Finding #3),
            //    Live Dynamic Brush Updates (Finding #6), & History Re-Click Restore (Finding #4)
            var tempDir = Path.Combine(Path.GetTempPath(), "AvayaTranslatorUiTest_" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                var settingsSvc = new SettingsService(tempDir);
                var histSvc = new HistoryService(tempDir);
                var updSvc = new UpdateService();
                var actions = TextAction.CreateDefaults("en-US");

                // Font Size Presets (Small / Normal / Large / ExtraLarge): dynamic resources, Markdown scaling & Settings cancel revert
                ThemeService.ApplyFontSize(AppFontSizePreset.Small);
                var smallEditor = (double)app.FindResource("EditorFontSize");
                var smallDoc = MarkdownFlowRenderer.Render("Hello world");
                ThemeService.ApplyFontSize(AppFontSizePreset.Normal);
                var normalEditor = (double)app.FindResource("EditorFontSize");
                var normalDoc = MarkdownFlowRenderer.Render("Hello world");
                ThemeService.ApplyFontSize(AppFontSizePreset.Large);
                var largeEditor = (double)app.FindResource("EditorFontSize");
                var largeDoc = MarkdownFlowRenderer.Render("Hello world");
                ThemeService.ApplyFontSize(AppFontSizePreset.ExtraLarge);
                var xlEditor = (double)app.FindResource("EditorFontSize");
                var xlDoc = MarkdownFlowRenderer.Render("Hello world");

                AssertTrue(smallEditor < normalEditor && normalEditor < largeEditor && largeEditor < xlEditor,
                    $"Font size presets must strictly increase: {smallEditor} < {normalEditor} < {largeEditor} < {xlEditor}");
                AssertTrue(smallDoc.FontSize < normalDoc.FontSize && normalDoc.FontSize < largeDoc.FontSize && largeDoc.FontSize < xlDoc.FontSize,
                    "Markdown FlowDocument FontSize must scale with preset");
                ThemeService.ApplyFontSize(AppFontSizePreset.Normal);

                var sw = new SettingsWindow(settings, actions, ai, updSvc, histSvc, "1.0.4", initialSectionIndex: 2);
                var settingsRoot = (FrameworkElement)sw.Content;
                settingsRoot.Measure(new Size(684, 500));
                settingsRoot.Arrange(new Rect(0, 0, 684, 500));
                settingsRoot.UpdateLayout();

                var actionNameBox = (TextBox)sw.FindName("ActionNameTextBox");
                AssertTrue(actionNameBox.ActualWidth >= 150,
                    $"English SettingsWindow at MinWidth=700 must keep ActionNameTextBox wide enough to edit, got {actionNameBox.ActualWidth:F1}");

                var countBox = (TextBox)sw.FindName("HistoryMaxCountTextBox");
                countBox.Text = "50";
                AssertEqual("20", countBox.Text, "Typing > 20 in HistoryMaxCountTextBox must clamp to 20");

                // Selecting Large in Settings previews live, closing without Save reverts to original Normal
                ((RadioButton)sw.FindName("FontLargeRadio")).IsChecked = true;
                AssertEqual(AppFontSizePreset.Large, ThemeService.CurrentFontSizePreset, "FontLargeRadio should live-preview Large");
                sw.Close();
                AssertEqual(AppFontSizePreset.Normal, ThemeService.CurrentFontSizePreset, "Closing Settings without Save must revert font preset");

                // MainWindow dynamic resource brush test (Finding #6), coalesced Markdown rebuild test,
                // & History persistence load + re-click / no-stuck-latch test
                histSvc.AddRecordAsync(new HistoryEntry
                {
                    ActionName = "Polish English",
                    InputText = "original source sentence",
                    OutputText = "polished output sentence"
                }, maxCount: 20, persistHistory: true).GetAwaiter().GetResult();
                histSvc.AddRecordAsync(new HistoryEntry
                {
                    ActionName = "Summarize",
                    InputText = "second source sentence",
                    OutputText = "second output sentence"
                }, maxCount: 20, persistHistory: true).GetAwaiter().GetResult();

                var mainWin = new MainWindow(settingsSvc, histSvc, ai, updSvc, settings, actions);
                var statusText = (TextBlock)mainWin.FindName("StatusTextBlock");
                var statusDot = (System.Windows.Shapes.Ellipse)mainWin.FindName("StatusDot");
                var configDot = (System.Windows.Shapes.Ellipse)mainWin.FindName("ConfigStatusDot");

                ThemeService.ApplyTheme(AppThemeMode.Dark);
                var expectedDarkText = ((SolidColorBrush)app.FindResource("TextSecondaryBrush")).Color;
                var expectedDarkOk = ((SolidColorBrush)app.FindResource("StatusDotOkBrush")).Color;
                AssertEqual(expectedDarkText, ((SolidColorBrush)statusText.Foreground).Color,
                    "StatusTextBlock.Foreground must dynamically update on theme switch");
                AssertEqual(expectedDarkOk, ((SolidColorBrush)statusDot.Fill).Color,
                    "StatusDot.Fill must dynamically update on theme switch");
                AssertEqual(expectedDarkOk, ((SolidColorBrush)configDot.Fill).Color,
                    "ConfigStatusDot.Fill must dynamically update on theme switch");
                ThemeService.ApplyTheme(AppThemeMode.Light);

                // Markdown rebuild count test (Finding #5):
                // 1) Re-applying unchanged Theme/FontSize must cause 0 rebuilds.
                // 2) Applying both Dark + Large together must coalesce to 1 rebuild.
                var viewer = (FlowDocumentScrollViewer)mainWin.FindName("MarkdownViewer");
                var historyList = (ListBox)mainWin.FindName("HistoryListBox");
                var inputBox = (TextBox)mainWin.FindName("InputTextBox");
                historyList.SelectedIndex = 0;
                AssertEqual("second source sentence", inputBox.Text, "Initial selection should restore newest history input");

                PumpDispatcher();
                var mdRebuilds = 0;
                var docProp = DependencyPropertyDescriptor.FromProperty(FlowDocumentScrollViewer.DocumentProperty, typeof(FlowDocumentScrollViewer));
                EventHandler onDocChanged = (_, _) => mdRebuilds++;
                docProp.AddValueChanged(viewer, onDocChanged);
                try
                {
                    ThemeService.ApplyTheme(AppThemeMode.Light);
                    ThemeService.ApplyFontSize(AppFontSizePreset.Normal);
                    PumpDispatcher();
                    AssertEqual(0, mdRebuilds, "No-op theme/font re-apply must trigger 0 Markdown rebuilds");

                    // Opening and closing Settings without changes must also trigger 0 rebuilds
                    var unchangedSw = new SettingsWindow(settings, actions, ai, updSvc, histSvc, "1.0.4", initialSectionIndex: 3);
                    unchangedSw.Close();
                    PumpDispatcher();
                    AssertEqual(0, mdRebuilds, "Closing Settings without changes must trigger 0 Markdown rebuilds");

                    // Changing both theme AND font size in same tick must coalesce to 1 Markdown rebuild
                    ThemeService.ApplyTheme(AppThemeMode.Dark);
                    ThemeService.ApplyFontSize(AppFontSizePreset.Large);
                    PumpDispatcher();
                    AssertEqual(1, mdRebuilds, "Simultaneous theme+font change must coalesce to 1 Markdown rebuild");

                    ThemeService.ApplyTheme(AppThemeMode.Light);
                    ThemeService.ApplyFontSize(AppFontSizePreset.Normal);
                    PumpDispatcher();
                }
                finally
                {
                    docProp.RemoveValueChanged(viewer, onDocChanged);
                }

                // History re-click restore test & no sticky button-down latch test
                inputBox.Text = "modified draft text";
                AssertEqual("modified draft text", inputBox.Text);

                var mainRoot = (FrameworkElement)mainWin.Content;
                mainRoot.Measure(new Size(804, 580));
                mainRoot.Arrange(new Rect(0, 0, 804, 580));
                mainRoot.UpdateLayout();

                // Simulate mouse-down on inner Copy button without card mouse-up (drag outside) -> must NOT block subsequent selection!
                var innerBtn = new Button();
                var cardWithBtn = new ListBoxItem { DataContext = historyList.Items[0], IsSelected = true, Content = innerBtn };
                cardWithBtn.Measure(new Size(240, 80));
                cardWithBtn.Arrange(new Rect(0, 0, 240, 80));
                cardWithBtn.UpdateLayout();

                var downMethod = typeof(MainWindow).GetMethod("HistoryListBoxItem_PreviewMouseLeftButtonDown", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var upMethod = typeof(MainWindow).GetMethod("HistoryListBoxItem_PreviewMouseLeftButtonUp", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var btnMouseDown = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
                    Source = innerBtn
                };
                downMethod.Invoke(mainWin, [cardWithBtn, btnMouseDown]);

                // Now select the other card (index 1) -> must restore cleanly (proving no sticky latch)
                historyList.SelectedIndex = 1;
                AssertEqual("original source sentence", inputBox.Text, "Button mouse-down dragged outside must NOT block subsequent history selection");

                // Re-clicking already-selected card (index 1) must restore again after editing
                inputBox.Text = "edited again";
                var lbi = new ListBoxItem { DataContext = historyList.Items[1], IsSelected = true };
                var fakeMouseDown = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent, Source = lbi };
                var fakeMouseUp = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent, Source = lbi };
                downMethod.Invoke(mainWin, [lbi, fakeMouseDown]);
                upMethod.Invoke(mainWin, [lbi, fakeMouseUp]);
                AssertEqual("original source sentence", inputBox.Text, "Re-clicking an already-selected history card must restore it again");

                // End-to-end RunActionAsync when history.dat is locked: output preserved & status warns history save failed
                var mockPort = GetFreePort();
                using var mockServer = new HttpListener();
                mockServer.Prefixes.Add($"http://127.0.0.1:{mockPort}/");
                mockServer.Start();
                var mockTask = Task.Run(async () =>
                {
                    var ctx = await mockServer.GetContextAsync();
                    ctx.Response.ContentType = "text/event-stream; charset=utf-8";
                    var payload = Encoding.UTF8.GetBytes("data: {\"choices\":[{\"delta\":{\"content\":\"Polished OK\"}}]}\n\ndata: [DONE]\n\n");
                    await ctx.Response.OutputStream.WriteAsync(payload);
                    ctx.Response.Close();
                });

                try
                {
                    var lockedSettings = new AppSettings
                    {
                        BaseUrl = $"http://127.0.0.1:{mockPort}/v1",
                        ApiKey = "k",
                        Model = "m",
                        ProxyMode = ProxyMode.Direct,
                        UiLanguage = "en-US",
                        HistoryMaxCount = 20,
                        PersistHistory = true
                    };
                    var lockedWin = new MainWindow(settingsSvc, histSvc, ai, updSvc, lockedSettings, actions);
                    ((TextBox)lockedWin.FindName("InputTextBox")).Text = "test input";

                    using (var fileLock = new FileStream(histSvc.HistoryFilePath, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        var runMethod = typeof(MainWindow).GetMethod("RunActionAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
                        var runTask = (Task)runMethod.Invoke(lockedWin, [actions[0]])!;
                        while (!runTask.IsCompleted)
                        {
                            PumpDispatcher();
                            Thread.Sleep(15);
                        }
                        runTask.GetAwaiter().GetResult();
                    }

                    var lockedOut = ((TextBox)lockedWin.FindName("PlainOutputTextBox")).Text;
                    var lockedStatus = ((TextBlock)lockedWin.FindName("StatusTextBlock")).Text;
                    AssertEqual("Polished OK", lockedOut, "Generated output must be preserved even if history save fails");
                    AssertTrue(lockedStatus.Contains("history save failed", StringComparison.OrdinalIgnoreCase),
                        "Status bar must warn when history persistence fails, got: " + lockedStatus);

                    lockedWin.PrepareForExit();
                    lockedWin.Close();
                }
                finally
                {
                    mockServer.Stop();
                    mockTask.Wait(TimeSpan.FromSeconds(3));
                }

                // ImageAttachmentService: background MTA LoadFromFileAsync, oversized auto-resize (>2048px),
                // decompression-bomb pixel limit check, corrupt & unsupported rejection
                var smallPngPath = Path.Combine(tempDir, "sample.png");
                var bigPngPath = Path.Combine(tempDir, "big_2400x1200.png");
                var badPngPath = Path.Combine(tempDir, "corrupt.png");
                var txtPath = Path.Combine(tempDir, "not_image.txt");
                SaveTestPng(smallPngPath, 320, 180);
                SaveTestPng(bigPngPath, 2400, 1200);
                File.WriteAllText(badPngPath, "not-a-valid-png");
                File.WriteAllText(txtPath, "plain text");

                // Load on real background MTA thread (LoadFromFileAsync) and ensure frozen thumbnail works on WPF UI thread
                var loadedSmall = ImageAttachmentService.LoadFromFileAsync(smallPngPath, isEnglish: true).GetAwaiter().GetResult();
                AssertTrue(loadedSmall.Success && loadedSmall.Image is not null && loadedSmall.Thumbnail is not null,
                    "Valid PNG should load cleanly on background thread: " + loadedSmall.ErrorMessage);
                AssertTrue(loadedSmall.Thumbnail!.IsFrozen, "Thumbnail must be frozen for safe cross-thread UI binding");
                AssertEqual("image/png", loadedSmall.Image!.MimeType);
                AssertEqual(320, loadedSmall.Image.Width);
                AssertEqual(180, loadedSmall.Image.Height);
                // Ensure source file is not locked
                File.Delete(smallPngPath);

                var loadedBig = ImageAttachmentService.LoadFromFileAsync(bigPngPath, isEnglish: true).GetAwaiter().GetResult();
                AssertTrue(loadedBig.Success && loadedBig.Image is not null && loadedBig.Thumbnail is not null,
                    "Oversized PNG should load and resize on background MTA thread: " + loadedBig.ErrorMessage);
                AssertEqual(2048, loadedBig.Image!.Width, "Longest side should resize down to 2048px");
                AssertEqual(1024, loadedBig.Image.Height, "Aspect ratio should be preserved");

                // Decompression-bomb pixel dimension guard
                AssertTrue(ImageAttachmentService.ValidatePixelDimensions(12000, 9000, isEnglish: true) is not null,
                    "108 MP image must be rejected before full decode");
                AssertTrue(ImageAttachmentService.ValidatePixelDimensions(20000, 100, isEnglish: true) is not null,
                    "Single side >16384px must be rejected");
                AssertTrue(ImageAttachmentService.ValidatePixelDimensions(3840, 2160, isEnglish: true) is null,
                    "Standard 4K screenshot must be accepted");

                AssertTrue(!ImageAttachmentService.LoadFromFile(badPngPath, isEnglish: true).Success, "Corrupt PNG must fail cleanly");
                AssertTrue(!ImageAttachmentService.LoadFromFile(txtPath, isEnglish: true).Success, "Unsupported .txt must fail cleanly");

                // MainWindow Input Card layout at MinWidth=560 in English (no clipped buttons)
                mainRoot.Measure(new Size(560, 480));
                mainRoot.Arrange(new Rect(0, 0, 560, 480));
                mainRoot.UpdateLayout();
                var uploadBtn = (Button)mainWin.FindName("UploadImageButton");
                var pasteImgBtn = (Button)mainWin.FindName("PasteImageButton");
                var pasteTxtBtn = (Button)mainWin.FindName("PasteInputButton");
                var clearBtn = (Button)mainWin.FindName("ClearInputButton");
                AssertTrue(uploadBtn.ActualWidth > 60 && pasteImgBtn.ActualWidth > 60 && pasteTxtBtn.ActualWidth > 40 && clearBtn.ActualWidth > 40,
                    $"Input header buttons must stay readable at MinWidth=560 (got {uploadBtn.ActualWidth:F0}/{pasteImgBtn.ActualWidth:F0}/{pasteTxtBtn.ActualWidth:F0}/{clearBtn.ActualWidth:F0})");

                // MainWindow Image OCR -> Vision-Unsupported Banner -> Vision Success -> History & UseAsInput
                var visionPort = GetFreePort();
                using var visionServer = new HttpListener();
                visionServer.Prefixes.Add($"http://127.0.0.1:{visionPort}/");
                visionServer.Start();
                var visionReqIndex = 0;
                var capturedVisionBodies = new List<string>();
                var visionTask = Task.Run(async () =>
                {
                    for (var i = 0; i < 2; i++)
                    {
                        var ctx = await visionServer.GetContextAsync();
                        using var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                        var reqBody = await sr.ReadToEndAsync();
                        lock (capturedVisionBodies)
                        {
                            capturedVisionBodies.Add(reqBody);
                        }

                        if (Interlocked.Increment(ref visionReqIndex) == 1)
                        {
                            ctx.Response.StatusCode = 400;
                            ctx.Response.ContentType = "application/json";
                            var err = Encoding.UTF8.GetBytes("{\"error\":{\"message\":\"Model 'text-only-llm' does not support image input.\"}}");
                            await ctx.Response.OutputStream.WriteAsync(err);
                            ctx.Response.Close();
                        }
                        else
                        {
                            ctx.Response.ContentType = "text/event-stream; charset=utf-8";
                            var ok = Encoding.UTF8.GetBytes("data: {\"choices\":[{\"delta\":{\"content\":\"Recognized Invoice #42\"}}]}\n\ndata: [DONE]\n\n");
                            await ctx.Response.OutputStream.WriteAsync(ok);
                            ctx.Response.Close();
                        }
                    }
                });

                try
                {
                    var visionSettings = new AppSettings
                    {
                        BaseUrl = $"http://127.0.0.1:{visionPort}/v1",
                        ApiKey = "k",
                        Model = "text-only-llm",
                        ProxyMode = ProxyMode.Direct,
                        UiLanguage = "en-US",
                        HistoryMaxCount = 20,
                        PersistHistory = false
                    };
                    var visionWin = new MainWindow(settingsSvc, histSvc, ai, updSvc, visionSettings, actions);
                    visionWin.SetAttachedImage(loadedSmall.Image!, loadedSmall.Thumbnail);

                    var attachBar = (Border)visionWin.FindName("ImageAttachmentBorder");
                    var visionBanner = (Border)visionWin.FindName("VisionWarningBanner");
                    var visionDetail = (TextBlock)visionWin.FindName("VisionWarningDetailText");
                    AssertEqual(Visibility.Visible, attachBar.Visibility, "ImageAttachmentBorder must show when image is attached");

                    var runMethod = typeof(MainWindow).GetMethod("RunActionAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    var ocrAction = TextAction.CreateImageOcrAction(isEnglish: true);

                    // 1st call: model does not support vision -> shows VisionWarningBanner with model name
                    var failTask = (Task)runMethod.Invoke(visionWin, [ocrAction])!;
                    while (!failTask.IsCompleted) { PumpDispatcher(); Thread.Sleep(15); }
                    failTask.GetAwaiter().GetResult();

                    AssertEqual(Visibility.Visible, visionBanner.Visibility, "VisionWarningBanner must appear when model rejects image input");
                    AssertTrue(visionDetail.Text.Contains("text-only-llm", StringComparison.Ordinal),
                        "VisionWarningBanner must name the current model: " + visionDetail.Text);

                    // 2nd call: vision-capable model succeeds -> banner hides, text recognized, history stores lightweight tag (no base64)
                    var okTask = (Task)runMethod.Invoke(visionWin, [ocrAction])!;
                    while (!okTask.IsCompleted) { PumpDispatcher(); Thread.Sleep(15); }
                    okTask.GetAwaiter().GetResult();

                    AssertEqual(2, capturedVisionBodies.Count, "Mock server should have received both multimodal requests");
                    AssertTrue(capturedVisionBodies.All(b => b.Contains("\"image_url\"", StringComparison.Ordinal)),
                        "All multimodal requests must include image_url");
                    AssertEqual(Visibility.Collapsed, visionBanner.Visibility, "VisionWarningBanner must hide on successful OCR");
                    AssertEqual("Recognized Invoice #42", ((TextBox)visionWin.FindName("PlainOutputTextBox")).Text);
                    var latestHist = histSvc.GetAll()[0];
                    AssertTrue(latestHist.InputText.Contains("[Image: sample.png]", StringComparison.Ordinal),
                        "History should store lightweight image label, got: " + latestHist.InputText);
                    AssertTrue(!latestHist.InputText.Contains("data:image/", StringComparison.Ordinal),
                        "History must never store base64 image data");

                    // UseAsInput moves recognized text into InputTextBox and clears attached image
                    var useAsInputMethod = typeof(MainWindow).GetMethod("UseAsInputButton_Click", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    useAsInputMethod.Invoke(visionWin, [visionWin.FindName("UseAsInputButton"), new RoutedEventArgs()]);
                    AssertEqual(Visibility.Collapsed, attachBar.Visibility, "UseAsInput must clear attached image");
                    AssertEqual("Recognized Invoice #42", ((TextBox)visionWin.FindName("InputTextBox")).Text);

                    visionWin.PrepareForExit();
                    visionWin.Close();
                }
                finally
                {
                    visionServer.Stop();
                    visionTask.Wait(TimeSpan.FromSeconds(3));
                }

                mainWin.PrepareForExit();
                mainWin.Close();
                histSvc.Dispose();
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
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

        // 13. HistoryService Retention Cap (Max 20), Async Serial Persistence, DPAPI Encryption, N=0 Recovery & Search
        await RunTest("HistoryService Retention Cap (<= 20), Async Serial DPAPI & N=0 Cleanup", async () =>
        {
            AssertEqual(0, AppSettings.ClampHistoryMaxCount(-5));
            AssertEqual(0, AppSettings.ClampHistoryMaxCount(0));
            AssertEqual(12, AppSettings.ClampHistoryMaxCount(12));
            AssertEqual(20, AppSettings.ClampHistoryMaxCount(20));
            AssertEqual(20, AppSettings.ClampHistoryMaxCount(999), "History max count must strictly cap at 20");

            var tempDir = Path.Combine(Path.GetTempPath(), "AvayaTranslatorHistTest_" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                var settingsSvc = new SettingsService(tempDir);
                var s = new AppSettings { HistoryMaxCount = 150, PersistHistory = true, ThemeMode = AppThemeMode.Dark, FontSizePreset = AppFontSizePreset.ExtraLarge };
                settingsSvc.SaveSettings(s);
                var reloadedSettings = settingsSvc.LoadSettings();
                AssertEqual(20, reloadedSettings.HistoryMaxCount, "SettingsService must clamp HistoryMaxCount to 20");
                AssertEqual(AppThemeMode.Dark, reloadedSettings.ThemeMode);
                AssertEqual(AppFontSizePreset.ExtraLarge, reloadedSettings.FontSizePreset);
                AssertTrue(reloadedSettings.PersistHistory, "PersistHistory should persist");

                using var svc = new HistoryService(tempDir);
                for (var idx = 1; idx <= 25; idx++)
                {
                    var addRes = await svc.AddRecordAsync(new HistoryEntry
                    {
                        TimestampUtc = DateTimeOffset.UtcNow.AddSeconds(idx),
                        ActionName = idx % 2 == 0 ? "Translate to Chinese" : "Polish English",
                        InputText = $"UniqueInputSecret_{idx}",
                        OutputText = $"UniqueOutputSecret_{idx}"
                    }, maxCount: 99, persistHistory: true);
                    AssertTrue(addRes.Success, "AddRecordAsync should succeed: " + addRes.ErrorMessage);
                }

                // Strictly capped at 20, keeping most recent (25 down to 6)
                AssertEqual(20, svc.Count, "HistoryService must enforce upper cap of 20 even if caller passes 99");
                var all = svc.GetAll();
                AssertEqual("UniqueInputSecret_25", all[0].InputText, "Newest item should be first");
                AssertEqual("UniqueInputSecret_6", all[^1].InputText, "Oldest retained item should be #6");

                // Disk file must be DPAPI encrypted, NEVER plaintext
                AssertTrue(File.Exists(svc.HistoryFilePath), "Encrypted history.dat should exist");
                var rawDisk = File.ReadAllText(svc.HistoryFilePath);
                AssertTrue(rawDisk.StartsWith("dpapi:", StringComparison.Ordinal), "history.dat must be DPAPI-encrypted");
                AssertTrue(!rawDisk.Contains("UniqueInputSecret_25", StringComparison.Ordinal), "history.dat must not contain plaintext");

                // Reload in fresh instance
                using var svc2 = new HistoryService(tempDir);
                var loaded = svc2.Load(maxCount: 20, persistHistory: true);
                AssertEqual(20, loaded.Count);
                AssertEqual("UniqueInputSecret_25", loaded[0].InputText);

                // Unchanged ApplyRetentionAsync must skip redundant disk rewrite
                var writeTimeBefore = File.GetLastWriteTimeUtc(svc2.HistoryFilePath);
                await Task.Delay(30);
                var noopRetention = await svc2.ApplyRetentionAsync(maxCount: 20, persistHistory: true);
                AssertTrue(noopRetention.Success, "No-op retention should succeed");
                AssertEqual(writeTimeBefore, File.GetLastWriteTimeUtc(svc2.HistoryFilePath),
                    "Unchanged ApplyRetentionAsync must skip redundant re-encryption/write");

                // Search
                var hits = svc2.Search("UniqueOutputSecret_18");
                AssertEqual(1, hits.Count);
                AssertEqual("UniqueInputSecret_18", hits[0].InputText);

                // Lower retention N -> trims immediately
                var trimRes = await svc2.ApplyRetentionAsync(maxCount: 5, persistHistory: true);
                AssertTrue(trimRes.Success, "Retention trim should succeed");
                AssertEqual(5, svc2.Count);

                // Locked history.dat must report ClearAsync failure (not silent success),
                // failed AddRecordAsync must clean up history.dat.tmp,
                // and ApplyRetentionAsync(0) while locked clears in-memory display immediately
                // while startup Load(0, true) cleans up the stale file once unlocked!
                using (var exclusiveLock = new FileStream(svc2.HistoryFilePath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var lockedClear = await svc2.ClearAsync(deleteDiskFile: true);
                    AssertTrue(!lockedClear.Success, "ClearAsync must report failure when history.dat is locked");
                    AssertEqual(5, svc2.Count, "In-memory entries must remain consistent when ClearAsync fails");

                    var lockedAdd = await svc2.AddRecordAsync(new HistoryEntry { InputText = "tmp-in", OutputText = "tmp-out" }, 20, true);
                    AssertTrue(!lockedAdd.Success, "AddRecordAsync must report failure when atomic rename is blocked");
                    AssertTrue(!File.Exists(svc2.TempHistoryFilePath), "Failed write must clean up leftover .tmp file");

                    var lockedDisable = await svc2.ApplyRetentionAsync(maxCount: 0, persistHistory: true);
                    AssertTrue(!lockedDisable.Success, "Disabling N=0 while file locked must report cleanup failure");
                    AssertEqual(0, svc2.Count, "Disabling N=0 must stop showing/searching entries immediately");
                }

                // Startup Load(0, true) after lock release must clean up stale history.dat so re-enabling sees 0 zombie records
                using var svcRestart = new HistoryService(tempDir);
                svcRestart.Load(maxCount: 0, persistHistory: true);
                AssertTrue(!File.Exists(svcRestart.HistoryFilePath), "Startup Load(0) must delete leftover history.dat");
                AssertEqual(0, svcRestart.Load(maxCount: 20, persistHistory: true).Count, "Re-enabling after N=0 must not resurrect old records");

                // Stale leftover .tmp file must also be removed by ClearAsync()
                await svcRestart.AddRecordAsync(new HistoryEntry { InputText = "a", OutputText = "b" }, 5, persistHistory: true);
                File.WriteAllText(svcRestart.TempHistoryFilePath, "stale-tmp");
                var cleanClear = await svcRestart.ClearAsync(deleteDiskFile: true);
                AssertTrue(cleanClear.Success, "ClearAsync should succeed");
                AssertEqual(0, svcRestart.Count);
                AssertTrue(!File.Exists(svcRestart.HistoryFilePath), "history.dat must be deleted");
                AssertTrue(!File.Exists(svcRestart.TempHistoryFilePath), "history.dat.tmp must also be deleted");

                // Serial ordering: concurrent AddRecordAsync + ClearAsync must end cleanly with no resurrected file
                var addT = svcRestart.AddRecordAsync(new HistoryEntry { InputText = "race-in", OutputText = "race-out" }, 5, persistHistory: true);
                var clearT = svcRestart.ClearAsync(deleteDiskFile: true);
                await Task.WhenAll(addT, clearT);
                AssertEqual(0, svcRestart.Count);
                AssertTrue(!File.Exists(svcRestart.HistoryFilePath), "ClearAsync after AddRecordAsync must not be overwritten by stale snapshot");

                // Session-only switch deletes disk file
                await svcRestart.AddRecordAsync(new HistoryEntry { InputText = "session-in", OutputText = "session-out" }, 5, persistHistory: true);
                AssertTrue(File.Exists(svcRestart.HistoryFilePath), "history.dat should exist before session-only switch");
                var sessRes = await svcRestart.ApplyRetentionAsync(maxCount: 5, persistHistory: false);
                AssertTrue(sessRes.Success, "Switching to session-only should succeed");
                AssertEqual(1, svcRestart.Count);
                AssertTrue(!File.Exists(svcRestart.HistoryFilePath), "Switching to session-only must delete history.dat");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        });

        // 14. Multimodal Image Messages, Vision OCR & Unsupported Model Detection
        await RunTest("Multimodal Image Messages, Vision OCR & Unsupported Model Detection", async () =>
        {
            var fakeImg = new ImageInput([0x89, 0x50, 0x4E, 0x47], "image/png", "shot.png", 100, 50);
            var ocrAction = TextAction.CreateImageOcrAction(isEnglish: false);
            var msgs = OpenAiCompatibleClient.BuildMultimodalMessages(ocrAction, string.Empty, fakeImg);
            AssertEqual(2, msgs.Count, "Standard OCR should produce system + user messages");
            var serialized = JsonSerializer.Serialize(msgs);
            AssertTrue(serialized.Contains("\"type\":\"image_url\"", StringComparison.Ordinal), "Must emit OpenAI image_url part");
            AssertTrue(serialized.Contains("data:image/png;base64,", StringComparison.Ordinal), "Must emit PNG data URL");

            var templatedAction = new TextAction { Name = "Custom", Prompt = "Extract {{text}} from image" };
            var templatedMsgs = OpenAiCompatibleClient.BuildMultimodalMessages(templatedAction, "invoice total", fakeImg);
            AssertEqual(1, templatedMsgs.Count);
            var templatedJson = JsonSerializer.Serialize(templatedMsgs);
            AssertTrue(templatedJson.Contains("Extract invoice total from image", StringComparison.Ordinal), "Templated text should be merged");
            AssertTrue(templatedJson.Contains("\"image_url\"", StringComparison.Ordinal), "Templated message should contain image_url");

            // Positive vision-unsupported patterns across major providers
            AssertTrue(OpenAiCompatibleClient.IsVisionUnsupportedError(HttpStatusCode.BadRequest, "Invalid content type. image_url is only supported by certain models."), "OpenAI image_url");
            AssertTrue(OpenAiCompatibleClient.IsVisionUnsupportedError(HttpStatusCode.BadRequest, "Invalid type for 'messages[1].content': expected a string, but got an array instead."), "OpenAI expected string");
            AssertTrue(OpenAiCompatibleClient.IsVisionUnsupportedError(HttpStatusCode.UnprocessableEntity, "Failed to deserialize: data did not match any variant of untagged enum ChatCompletionRequestContent"), "DeepSeek serde");
            AssertTrue(OpenAiCompatibleClient.IsVisionUnsupportedError(HttpStatusCode.BadRequest, "litellm.BadRequestError: deepseek-chat does not support vision"), "LiteLLM vision");
            AssertTrue(OpenAiCompatibleClient.IsVisionUnsupportedError(HttpStatusCode.BadRequest, "missing mmproj file for model"), "Ollama mmproj");
            AssertTrue(OpenAiCompatibleClient.IsVisionUnsupportedError(HttpStatusCode.BadRequest, "该模型不支持图片输入"), "Chinese vision error");
            AssertTrue(OpenAiCompatibleClient.IsVisionUnsupportedError(HttpStatusCode.UnsupportedMediaType, string.Empty), "HTTP 415");
            AssertTrue(OpenAiCompatibleClient.IsVisionUnsupportedError(null, "No endpoints found that support image input"), "SSE OpenRouter error");

            // Negative checks: auth, rate-limit, payload-too-large, vision-model transient image_url errors, and unrelated 400 errors must NOT be misclassified
            AssertTrue(!OpenAiCompatibleClient.IsVisionUnsupportedError(HttpStatusCode.Unauthorized, "image_url auth error"), "401 must not match");
            AssertTrue(!OpenAiCompatibleClient.IsVisionUnsupportedError(HttpStatusCode.TooManyRequests, "rate limit exceeded"), "429 must not match");
            AssertTrue(!OpenAiCompatibleClient.IsVisionUnsupportedError(HttpStatusCode.RequestEntityTooLarge, "payload too large"), "413 must not match");
            AssertTrue(!OpenAiCompatibleClient.IsVisionUnsupportedError(HttpStatusCode.BadRequest, "This model's maximum context length is 8192 tokens."), "Context length 400 must not match");
            AssertTrue(!OpenAiCompatibleClient.IsVisionUnsupportedError(HttpStatusCode.BadRequest, "Invalid image_url: failed to download image after timeout"), "Vision model download error must not match");
            AssertTrue(!OpenAiCompatibleClient.IsVisionUnsupportedError(HttpStatusCode.BadRequest, "image_url dimensions exceed maximum allowed size"), "Vision model dimension error must not match");

            // Mock server end-to-end tests: HTTP 400 vision error, SSE error frame, content_filter empty 200, plain empty 200, and HTTP 413
            var port = GetFreePort();
            using var server = new HttpListener();
            server.Prefixes.Add($"http://127.0.0.1:{port}/");
            server.Start();
            var mode = "http400";
            using var cts = new CancellationTokenSource();

            var srvTask = Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    HttpListenerContext ctx;
                    try { ctx = await server.GetContextAsync(); }
                    catch { break; }

                    if (mode == "http400")
                    {
                        ctx.Response.StatusCode = 400;
                        ctx.Response.ContentType = "application/json";
                        var b = Encoding.UTF8.GetBytes("{\"error\":{\"message\":\"unknown variant `image_url`, expected `text`\"}}");
                        await ctx.Response.OutputStream.WriteAsync(b);
                    }
                    else if (mode == "sse_err")
                    {
                        ctx.Response.ContentType = "text/event-stream; charset=utf-8";
                        var b = Encoding.UTF8.GetBytes("data: {\"error\":{\"message\":\"Model does not support multimodal input\"}}\n\n");
                        await ctx.Response.OutputStream.WriteAsync(b);
                    }
                    else if (mode == "content_filter")
                    {
                        ctx.Response.ContentType = "text/event-stream; charset=utf-8";
                        var b = Encoding.UTF8.GetBytes("data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"content_filter\"}]}\n\ndata: [DONE]\n\n");
                        await ctx.Response.OutputStream.WriteAsync(b);
                    }
                    else if (mode == "empty200")
                    {
                        ctx.Response.ContentType = "text/event-stream; charset=utf-8";
                        var b = Encoding.UTF8.GetBytes("data: {\"choices\":[{\"delta\":{}}]}\n\ndata: [DONE]\n\n");
                        await ctx.Response.OutputStream.WriteAsync(b);
                    }
                    else if (mode == "http413")
                    {
                        ctx.Response.StatusCode = 413;
                        ctx.Response.ContentType = "application/json";
                        var b = Encoding.UTF8.GetBytes("{\"error\":{\"message\":\"Request Entity Too Large\"}}");
                        await ctx.Response.OutputStream.WriteAsync(b);
                    }

                    ctx.Response.Close();
                }
            });

            try
            {
                using var client = new OpenAiCompatibleClient();
                var s = new AppSettings
                {
                    BaseUrl = $"http://127.0.0.1:{port}/v1",
                    ApiKey = "k",
                    Model = "deepseek-chat",
                    ProxyMode = ProxyMode.Direct,
                    UiLanguage = "zh-CN"
                };

                // 1) HTTP 400 vision unsupported
                mode = "http400";
                OpenAiClientException? ex1 = null;
                try { await client.StreamActionAsync(s, ocrAction, string.Empty, fakeImg, _ => { }, CancellationToken.None); }
                catch (OpenAiClientException ex) { ex1 = ex; }
                AssertTrue(ex1 is { IsVisionUnsupported: true }, "HTTP 400 image_url error must set IsVisionUnsupported=true");
                AssertTrue(ex1!.Message.Contains("deepseek-chat", StringComparison.Ordinal), "Error should name current model");

                // 2) SSE mid-stream vision unsupported
                mode = "sse_err";
                OpenAiClientException? ex2 = null;
                try { await client.StreamActionAsync(s, ocrAction, string.Empty, fakeImg, _ => { }, CancellationToken.None); }
                catch (OpenAiClientException ex) { ex2 = ex; }
                AssertTrue(ex2 is { IsVisionUnsupported: true }, "SSE multimodal error must set IsVisionUnsupported=true");

                // 3) HTTP 200 content_filter empty response -> NOT misclassified as vision-unsupported
                mode = "content_filter";
                OpenAiClientException? exFilter = null;
                try { await client.StreamActionAsync(s, ocrAction, string.Empty, fakeImg, _ => { }, CancellationToken.None); }
                catch (OpenAiClientException ex) { exFilter = ex; }
                AssertTrue(exFilter is { IsVisionUnsupported: false }, "content_filter empty response must NOT set IsVisionUnsupported=true");
                AssertTrue(exFilter!.Message.Contains("content_filter", StringComparison.Ordinal), "Error should mention content_filter");

                // 4) HTTP 200 plain empty response -> NOT falsely flagged as vision-unsupported
                mode = "empty200";
                OpenAiClientException? ex3 = null;
                try { await client.StreamActionAsync(s, ocrAction, string.Empty, fakeImg, _ => { }, CancellationToken.None); }
                catch (OpenAiClientException ex) { ex3 = ex; }
                AssertTrue(ex3 is { IsVisionUnsupported: false }, "Plain empty HTTP 200 must NOT misclassify as vision-unsupported");

                // 5) HTTP 413 payload too large -> not misclassified as vision unsupported
                mode = "http413";
                OpenAiClientException? ex4 = null;
                try { await client.StreamActionAsync(s, ocrAction, string.Empty, fakeImg, _ => { }, CancellationToken.None); }
                catch (OpenAiClientException ex) { ex4 = ex; }
                AssertTrue(ex4 is { IsVisionUnsupported: false }, "HTTP 413 must NOT be misclassified as vision-unsupported");
                AssertTrue(ex4!.Message.Contains("413", StringComparison.Ordinal), "HTTP 413 error should mention 413");
            }
            finally
            {
                cts.Cancel();
                server.Stop();
                await srvTask;
            }
        });

        // 15. In-place self-update: ZIP extraction safety, write-probe, arg parsing, full swap & rollback
        //     (process launch is stubbed so tests never start or kill the real running application)
        await RunTest("In-Place Self-Update Stage, Apply, Rollback & Arg Parsing", async () =>
        {
            // Arg parsing: only --wait-pid <pid> is accepted; NO directory is taken from the command line
            AssertTrue(InPlaceUpdateService.TryParseWaitPidArg(["--wait-pid", "4242"], out var pid),
                "wait-pid args must parse");
            AssertEqual(4242, pid);
            AssertTrue(InPlaceUpdateService.TryParseWaitPidArg(["--wait-pid", "4242", @"C:\anything"], out _),
                "Extra args after pid must be tolerated (and ignored)");
            AssertTrue(!InPlaceUpdateService.TryParseWaitPidArg(["--minimized"], out _), "Unrelated args must not match");
            AssertTrue(!InPlaceUpdateService.TryParseWaitPidArg(["--wait-pid", "abc"], out _), "Non-numeric pid must not parse");
            AssertTrue(!InPlaceUpdateService.TryParseWaitPidArg(["--wait-pid", "0"], out _), "pid 0 must not parse");
            AssertTrue(!InPlaceUpdateService.TryParseWaitPidArg(["--wait-pid"], out _), "Missing pid value must not parse");
            AssertTrue(!InPlaceUpdateService.TryParseWaitPidArg(null, out _), "Null args must not parse");

            var dir = Path.Combine(Path.GetTempPath(), "AvayaInPlaceUpdate_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            try
            {
                // Staging dir is derived from the EXE location (same volume => atomic rename), never from args
                var appDirProbe = Path.Combine(dir, "appA");
                Directory.CreateDirectory(appDirProbe);
                AssertEqual(
                    Path.Combine(appDirProbe, InPlaceUpdateService.StagingDirectoryName),
                    InPlaceUpdateService.GetStagingDirectory(Path.Combine(appDirProbe, "AvayaTranslator.exe")));
                AssertTrue(InPlaceUpdateService.GetStagingDirectory(Path.Combine(appDirProbe, "AvayaTranslator.exe"))
                    .StartsWith(appDirProbe, StringComparison.OrdinalIgnoreCase),
                    "Staging dir must live next to the EXE (same volume)");

                // Security: CleanupStagingDirectory must ONLY delete the agreed staging folder name.
                // A directory with any other name must be left untouched, even when passed in explicitly.
                var victim = Path.Combine(dir, "Documents");
                Directory.CreateDirectory(victim);
                File.WriteAllText(Path.Combine(victim, "important.txt"), "keep me");
                InPlaceUpdateService.CleanupStagingDirectory(victim);
                InPlaceUpdateService.CleanupStagingDirectory(dir);
                InPlaceUpdateService.CleanupStagingDirectory(appDirProbe);
                AssertTrue(File.Exists(Path.Combine(victim, "important.txt")), "Non-staging directories must never be deleted");
                AssertTrue(Directory.Exists(dir) && Directory.Exists(appDirProbe), "Parent/app directories must survive cleanup");

                // A real staging dir IS cleaned up
                var realStaging = InPlaceUpdateService.GetStagingDirectory(Path.Combine(appDirProbe, "AvayaTranslator.exe"));
                Directory.CreateDirectory(Path.Combine(realStaging, "nested"));
                File.WriteAllText(Path.Combine(realStaging, "nested", "junk.bin"), "x");
                InPlaceUpdateService.CleanupStagingDirectory(realStaging);
                AssertTrue(!Directory.Exists(realStaging), "The agreed staging directory must be removed");
                // Write probe
                AssertTrue(InPlaceUpdateService.IsDirectoryWritable(dir), "Temp dir must be writable");
                AssertTrue(!InPlaceUpdateService.IsDirectoryWritable(Path.Combine(dir, "missing")), "Missing dir must not be writable");
                AssertEqual(0, Directory.GetFiles(dir, ".avaya-write-probe-*").Length, "Write probe must leave no file behind");

                // ZIP extraction: only root AvayaTranslator.exe is accepted
                var newExe = new byte[70 * 1024];
                newExe[0] = 0x4D; newExe[1] = 0x5A;
                var zipPath = Path.Combine(dir, "pkg.zip");
                using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    var entry = zip.CreateEntry("AvayaTranslator.exe");
                    using (var es = entry.Open()) { es.Write(newExe); }
                    var nested = zip.CreateEntry("sub/AvayaTranslator.exe");
                    using (var ns = nested.Open()) { ns.Write([1, 2, 3]); }
                }

                var extracted = Path.Combine(dir, "staged.exe");
                AssertTrue(InPlaceUpdateService.TryExtractMainExe(zipPath, extracted, true, out var extractErr),
                    "Root AvayaTranslator.exe must be extracted: " + extractErr);
                AssertEqual(newExe.Length, new FileInfo(extracted).Length, "Root entry must win over nested entries");

                var noMainZip = Path.Combine(dir, "nomain.zip");
                using (var zip = ZipFile.Open(noMainZip, ZipArchiveMode.Create))
                {
                    zip.CreateEntry("readme.txt");
                }
                AssertTrue(!InPlaceUpdateService.TryExtractMainExe(noMainZip, Path.Combine(dir, "x.exe"), true, out _),
                    "ZIP without root AvayaTranslator.exe must be rejected");

                AssertTrue(InPlaceUpdateService.LooksLikeExecutable(extracted), "MZ header must be recognized");
                var textFile = Path.Combine(dir, "text.exe");
                File.WriteAllText(textFile, "hello");
                AssertTrue(!InPlaceUpdateService.LooksLikeExecutable(textFile), "Non-MZ / too-small file must be rejected");

                // Full swap with stubbed launcher: current -> .old, staged -> current, launcher receives --wait-pid
                var appDir = Path.Combine(dir, "app");
                Directory.CreateDirectory(appDir);
                var currentPath = Path.Combine(appDir, "AvayaTranslator.exe");
                var oldBytes = new byte[70 * 1024];
                oldBytes[0] = 0x4D; oldBytes[1] = 0x5A; oldBytes[2] = 0x11;
                File.WriteAllBytes(currentPath, oldBytes);

                var staged = Path.Combine(dir, "new.exe");
                File.Copy(extracted, staged);

                string? launchedArgs = null;
                var plan = new InPlaceUpdatePlan(true, null, currentPath, staged, dir, false);
                var (ok, msg) = InPlaceUpdateService.ApplyUpdate(plan, 4242, true, args => { launchedArgs = args; return true; });
                AssertTrue(ok, "ApplyUpdate must succeed: " + msg);
                AssertTrue(File.Exists(currentPath + InPlaceUpdateService.OldExeExtension), "Old EXE must be kept as .old backup");
                AssertTrue(!File.Exists(staged), "Staged file must be moved into place");
                AssertEqual(0x00, File.ReadAllBytes(currentPath)[2], "Current path must now hold the NEW binary");
                AssertEqual(0x11, File.ReadAllBytes(currentPath + InPlaceUpdateService.OldExeExtension)[2], "Backup must hold the OLD binary");
                AssertEqual("--wait-pid 4242", launchedArgs, "Launcher must receive exactly '--wait-pid <pid>' and no directory");

                // CleanupBackup removes the .old backup
                InPlaceUpdateService.CleanupBackup(currentPath);
                AssertTrue(!File.Exists(currentPath + InPlaceUpdateService.OldExeExtension), "CleanupBackup must delete .old");

                // Rollback: launcher fails -> previous version restored, no .old left behind.
                // Reset the "app" to a known OLD binary first, since the successful swap above already replaced it.
                File.Copy(extracted, staged, overwrite: true);
                File.WriteAllBytes(currentPath, oldBytes);
                var (ok2, msg2) = InPlaceUpdateService.ApplyUpdate(plan, 4242, true, _ => false);
                AssertTrue(!ok2, "ApplyUpdate must report failure when the new version cannot start: " + msg2);
                AssertEqual(0x11, File.ReadAllBytes(currentPath)[2], "Failed launch must restore the OLD binary");
                AssertTrue(!File.Exists(currentPath + InPlaceUpdateService.OldExeExtension), "Failed launch must leave no .old backup");
                AssertTrue(msg2!.Contains("restored", StringComparison.Ordinal), "Failure message must state the previous version was restored");

                // Rollback when the launcher THROWS: the underlying reason must surface in the message (not be swallowed)
                File.Copy(extracted, staged, overwrite: true);
                File.WriteAllBytes(currentPath, oldBytes);
                var (okThrow, msgThrow) = InPlaceUpdateService.ApplyUpdate(plan, 4242, true, _ => throw new InvalidOperationException("blocked by EDR"));
                AssertTrue(!okThrow, "Throwing launcher must be reported as failure");
                AssertTrue(msgThrow!.Contains("blocked by EDR", StringComparison.Ordinal), "Launch exception text must be surfaced, got: " + msgThrow);
                AssertEqual(0x11, File.ReadAllBytes(currentPath)[2], "Throwing launcher must still restore the OLD binary");
                AssertTrue(!File.Exists(currentPath + InPlaceUpdateService.OldExeExtension), "Throwing launcher must leave no .old backup");

                // Missing staged file -> fails without touching current program
                var badPlan = new InPlaceUpdatePlan(true, null, currentPath, Path.Combine(dir, "missing.exe"), dir, false);
                var (ok3, _) = InPlaceUpdateService.ApplyUpdate(badPlan, 4242, true, _ => true);
                AssertTrue(!ok3, "Missing staged file must fail");
                AssertEqual(0x11, File.ReadAllBytes(currentPath)[2], "Current program must be untouched on failure");
                AssertTrue(!File.Exists(currentPath + InPlaceUpdateService.OldExeExtension), "Missing staged file must not create a backup");

                // End-to-end StageAsync against mock server: download + SHA256 verify + ZIP extract
                var port = GetFreePort();
                using var server = new HttpListener();
                server.Prefixes.Add($"http://127.0.0.1:{port}/");
                server.Start();
                var zipBytes = File.ReadAllBytes(zipPath);
                var sums = Convert.ToHexString(SHA256.HashData(zipBytes)) + "  pkg.zip";
                using var cts = new CancellationTokenSource();
                var srvTask = Task.Run(async () =>
                {
                    while (!cts.IsCancellationRequested)
                    {
                        HttpListenerContext ctx;
                        try { ctx = await server.GetContextAsync(); }
                        catch { break; }
                        byte[] b = ctx.Request.Url!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal)
                            ? Encoding.UTF8.GetBytes(sums)
                            : zipBytes;
                        ctx.Response.ContentLength64 = b.Length;
                        await ctx.Response.OutputStream.WriteAsync(b);
                        ctx.Response.Close();
                    }
                });

                try
                {
                    var settings = new AppSettings { ProxyMode = ProxyMode.Direct, UiLanguage = "en-US" };
                    var asset = new UpdateReleaseAsset("pkg.zip", $"http://127.0.0.1:{port}/files/pkg.zip", zipBytes.Length);
                    var release = new UpdateCheckResult(true, true, "1.0.6", "1.0.7", "", "",
                        [asset, new UpdateReleaseAsset("SHA256SUMS.txt", $"http://127.0.0.1:{port}/files/SHA256SUMS.txt", 0)],
                        "update available");
                    var staging = Path.Combine(dir, "staging");
                    var stageResult = await InPlaceUpdateService.StageAsync(settings, new UpdateService(), release, asset,
                        currentPath, staging, null, CancellationToken.None);
                    AssertTrue(stageResult.Success && stageResult.StagedExePath is not null,
                        "StageAsync must download, verify and extract: " + stageResult.Message);
                    AssertTrue(stageResult.IsStandaloneZip, "ZIP asset must be flagged as standalone");
                    AssertTrue(InPlaceUpdateService.LooksLikeExecutable(stageResult.StagedExePath!), "Staged EXE must be valid");
                    AssertEqual(0x11, File.ReadAllBytes(currentPath)[2], "StageAsync must never modify the running program");

                    // Tampered checksum must abort staging
                    var tampered = release with
                    {
                        Assets = [asset, new UpdateReleaseAsset("SHA256SUMS.txt", $"http://127.0.0.1:{port}/files/wrong.txt", 0)]
                    };
                    var badStage = await InPlaceUpdateService.StageAsync(settings, new UpdateService(), tampered, asset,
                        currentPath, staging, null, CancellationToken.None);
                    AssertTrue(!badStage.Success, "Checksum mismatch must abort staging");
                }
                finally
                {
                    cts.Cancel();
                    server.Stop();
                    await srvTask.WaitAsync(TimeSpan.FromSeconds(3));
                }
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        });

        // 16. UpdateWindow state machine: every non-restart exit path (cancel, failure, save-only success)
        //     must restore the controls. Runs on its own STA thread WITHOUT touching Application.Current,
        //     because the Application from test 11 belongs to a thread whose dispatcher is already gone.
        await RunTest("UpdateWindow State Reset After Cancel, Failure & Save-Only", () => RunOnStaThread(() =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "AvayaTranslatorUpdateUi_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tempDir);

            var payload = Encoding.UTF8.GetBytes("AvayaTranslator-fake-package-payload-v1.0.7");
            var sums = Convert.ToHexString(SHA256.HashData(payload)) + "  lite.exe";
            var delayMs = 0;
            var checksumOk = true;
            var port = GetFreePort();
            using var server = new HttpListener();
            server.Prefixes.Add($"http://127.0.0.1:{port}/");
            server.Start();
            using var cts = new CancellationTokenSource();
            var srvTask = Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    HttpListenerContext ctx;
                    try { ctx = await server.GetContextAsync(); }
                    catch { break; }
                    if (delayMs > 0)
                    {
                        try { await Task.Delay(delayMs, cts.Token); } catch { }
                    }
                    var isSum = ctx.Request.Url!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal);
                    var b = isSum ? Encoding.UTF8.GetBytes(checksumOk ? sums : new string('0', 64) + "  lite.exe") : payload;
                    ctx.Response.ContentLength64 = b.Length;
                    try
                    {
                        await ctx.Response.OutputStream.WriteAsync(b);
                        ctx.Response.Close();
                    }
                    catch { }
                }
            });

            try
            {
                L.SetLanguage("en-US");
                var settings = new AppSettings { ProxyMode = ProxyMode.Direct, UiLanguage = "en-US" };
                var asset = new UpdateReleaseAsset("lite.exe", $"http://127.0.0.1:{port}/files/lite.exe", payload.Length);
                var release = new UpdateCheckResult(true, true, "1.0.6", "1.0.7", "", "",
                    [asset, new UpdateReleaseAsset("SHA256SUMS.txt", $"http://127.0.0.1:{port}/files/SHA256SUMS.txt", 0)],
                    "update available");

                UpdateWindow Open()
                {
                    var w = new UpdateWindow(settings, new UpdateService(), release) { SaveOnlyDirectoryOverride = tempDir };
                    // Load styles onto the window itself; never mutate the dead Application from test 11
                    w.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("/AvayaTranslator;component/Themes/AppStyles.xaml", UriKind.Relative)
                    });
                    var root = (FrameworkElement)w.Content;
                    root.Measure(new Size(560, 470));
                    root.Arrange(new Rect(0, 0, 560, 470));
                    root.UpdateLayout();
                    return w;
                }

                var installLabel = L.Get("Update.InstallNow");
                var cancelLabel = L.Get("Update.CancelDownload");

                void AssertIdle(UpdateWindow w, string because)
                {
                    var btn = (Button)w.FindName("DownloadButton");
                    var combo = (ComboBox)w.FindName("AssetComboBox");
                    var save = (Button)w.FindName("SaveOnlyButton");
                    var bar = (ProgressBar)w.FindName("DownloadProgressBar");
                    AssertEqual(installLabel, btn.Content.ToString(), $"{because}: main button label must be restored");
                    AssertTrue(btn.IsEnabled, $"{because}: main button must be enabled");
                    AssertTrue(combo.IsEnabled, $"{because}: package combo must be re-enabled");
                    AssertTrue(save.IsEnabled, $"{because}: save-only button must be re-enabled");
                    AssertEqual(Visibility.Collapsed, bar.Visibility, $"{because}: progress bar must be hidden again");
                }

                // Drive the dispatcher until the condition holds (never block the STA thread synchronously).
                bool SpinUntil(Func<bool> cond)
                {
                    var sw = Stopwatch.StartNew();
                    while (!cond())
                    {
                        if (sw.Elapsed > TimeSpan.FromSeconds(10)) return false;
                        PumpDispatcher();
                        Thread.Sleep(5);
                    }
                    return true;
                }

                // --- A. Cancel mid-download: controls must reset to idle ---
                delayMs = 4000;
                checksumOk = true;
                var wCancel = Open();
                var cancelBtn = (Button)wCancel.FindName("DownloadButton");
                cancelBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                AssertEqual(cancelLabel, cancelBtn.Content.ToString(), "Downloading: button becomes Cancel");
                AssertTrue(!((ComboBox)wCancel.FindName("AssetComboBox")).IsEnabled, "Downloading: combo disabled");
                AssertTrue(!((Button)wCancel.FindName("SaveOnlyButton")).IsEnabled, "Downloading: save-only disabled");
                PumpDispatcher();
                cancelBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // cancel
                AssertTrue(SpinUntil(() => cancelBtn.Content.ToString() == installLabel), "Cancel did not reset the window (button stuck as Cancel)");
                AssertIdle(wCancel, "After cancel");
                wCancel.Close();

                // --- B. Checksum failure: must show the error AND restore controls ---
                delayMs = 0;
                checksumOk = false;
                var wFail = Open();
                var failBtn = (Button)wFail.FindName("DownloadButton");
                failBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                AssertTrue(SpinUntil(() => failBtn.Content.ToString() == installLabel), "Failed download did not reset the window");
                AssertIdle(wFail, "After checksum failure");
                var failStatus = ((TextBlock)wFail.FindName("StatusText")).Text;
                AssertTrue(failStatus.Contains("SHA256", StringComparison.OrdinalIgnoreCase),
                    "Checksum failure must be surfaced to the user, got: " + failStatus);
                wFail.Close();

                // --- C. Save-only success: status shown, and the main button is NOT left as "Cancel" ---
                checksumOk = true;
                var wSave = Open();
                ((Button)wSave.FindName("SaveOnlyButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                AssertTrue(SpinUntil(() => ((Button)wSave.FindName("DownloadButton")).Content.ToString() == installLabel),
                    "Save-only did not reset the window (button stuck as Cancel)");
                AssertIdle(wSave, "After save-only");
                var saveStatus = ((TextBlock)wSave.FindName("StatusText")).Text;
                AssertTrue(saveStatus.Contains("SHA256 verified", StringComparison.OrdinalIgnoreCase),
                    "Save-only success message must remain visible, got: " + saveStatus);
                AssertEqual(1, Directory.GetFiles(tempDir).Length, "Save-only must write exactly one package to the override dir");
                wSave.Close();
            }
            finally
            {
                cts.Cancel();
                server.Stop();
                try { srvTask.Wait(TimeSpan.FromSeconds(3)); } catch { }
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }));

        Console.WriteLine($"\nSummary: {passed} passed, {failed} failed.");
        return failed == 0 ? 0 : 1;
    }

    private static void SaveTestPng(string path, int width, int height)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(Brushes.DarkRed, null, new Rect(10, 10, Math.Max(10, width - 20), Math.Max(10, height - 20)));
        }

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static Task RunOnStaThread(Action action)
    {
        var tcs = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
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
