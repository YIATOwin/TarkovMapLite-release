using System.Diagnostics;
using System.Net;
using System.Text.Json;
using TarkovMapLite;

/// <summary>
/// Exercise both shipped executables in a fresh private directory. The network responses alone
/// are synthetic: the release reader, streaming download, SHA/PE verification, old helper,
/// replacement, startup acknowledgement and on-disk settings all run through production code.
/// </summary>
internal static class UpgradeProbe
{
    private sealed class ReleaseHandler(string file, string tag, string digest, bool pageFallback) : HttpMessageHandler
    {
        public int Streams { get; private set; }
        public bool UsedChecksum { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var prefix = "https://github.com/" + AppUpdate.Repository + "/releases";
            var page = prefix + "/tag/" + tag;
            var url = prefix + "/download/" + tag + "/" + AppUpdate.AssetName;
            var size = new FileInfo(file).Length;
            var target = request.RequestUri!.AbsoluteUri;
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            if (target == AppUpdate.LatestApi)
            {
                if (pageFallback) response.StatusCode = HttpStatusCode.TooManyRequests;
                else response.Content = new StringContent(JsonSerializer.Serialize(new
                {
                    tag_name = tag,
                    draft = false,
                    prerelease = false,
                    body = "跨代升级验证",
                    assets = new[]
                    {
                        new { name = AppUpdate.AssetName, state = "uploaded", size, browser_download_url = url, digest = "sha256:" + digest },
                        new { name = AppUpdate.AssetName + ".sha256", state = "uploaded", size = 84L, browser_download_url = url + ".sha256", digest = "" }
                    }
                }));
            }
            else if (target == AppUpdate.ReleasePage)
            {
                response.StatusCode = HttpStatusCode.Redirect;
                response.Headers.Location = new Uri(page);
            }
            else if (target == page) response.Content = new StringContent(tag);
            else if (target == url + ".sha256")
            {
                UsedChecksum = true;
                response.Content = new StringContent(digest + "  " + AppUpdate.AssetName + "\n");
            }
            else if (target == url && request.Method == HttpMethod.Head)
            {
                response.Content = new ByteArrayContent([]);
                response.Content.Headers.ContentLength = size;
            }
            else if (target == url && request.Method == HttpMethod.Get)
            {
                Streams++;
                response.Content = new StreamContent(File.OpenRead(file));
                response.Content.Headers.ContentLength = size;
            }
            else throw new InvalidDataException("Unexpected release request: " + target);
            return Task.FromResult(response);
        }
    }

    private static Version VersionOf(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        return new(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
    }

    private static bool Owns(Process process, string expected) =>
        !process.HasExited && string.Equals(process.MainModule?.FileName, expected, StringComparison.OrdinalIgnoreCase);

    private static async Task CloseTestProcess(Process process, string expected)
    {
        process.Refresh();
        if (!Owns(process, expected)) return;
        if (process.CloseMainWindow())
        {
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); return; }
            catch (TimeoutException) { }
        }
        // A hidden window can have no discoverable MainWindowHandle on a noninteractive runner.
        // Only our private test copy may ever be stopped here.
        if (Owns(process, expected))
        {
            process.Kill();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    public static async Task<int> Run(string oldFile, string newFile, string output)
    {
        var checks = 0;
        void Check(bool ok, string description)
        {
            if (!ok) throw new InvalidOperationException("Upgrade: " + description);
            checks++;
        }

        oldFile = Path.GetFullPath(oldFile);
        newFile = Path.GetFullPath(newFile);
        var before = VersionOf(oldFile);
        var after = VersionOf(newFile);
        UpdateFiles.VerifyExecutable(oldFile, before);
        UpdateFiles.VerifyExecutable(newFile, after);
        Check(before == new Version(0, 4, 15, 0) && after.Major >= 2 && after > before, "expected 0.4.15 to 2.x or later");
        var originalHash = UpdateFiles.Hash(oldFile);
        var digest = UpdateFiles.Hash(newFile);
        var tag = "v" + AppUpdate.DisplayVersion(after);
        var id = Guid.NewGuid().ToString("N");
        var root = Directory.CreateDirectory(Path.Combine(Path.GetFullPath(output), "跨代升级 " + id)).FullName;
        var target = Path.Combine(root, "Map-" + id[..10] + ".exe");
        File.Copy(oldFile, target);
        string Dir(string name) => Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        var overrides = Path.Combine(root, "task-overrides.json");
        var settings = Path.Combine(root, "settings.json");
        var shots = Dir("Shots");
        // Ensure both descendants inherit the same isolated settings and no external requests.
        var environment = new Dictionary<string, string>
        {
            ["TARKOVMAPLITE_SETTINGS"] = settings,
            ["TARKOVMAPLITE_UPDATE_ROOT"] = Dir("Updates"),
            ["TARKOVMAPLITE_SHOTS"] = shots,
            ["TARKOVMAPLITE_LOGS"] = Dir("Logs"),
            ["HTTP_PROXY"] = "http://127.0.0.1:1",
            ["HTTPS_PROXY"] = "http://127.0.0.1:1",
            ["ALL_PROXY"] = "http://127.0.0.1:1",
            ["NO_PROXY"] = "",
            ["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Dir("Bundle")
        };
        var previous = environment.Keys.ToDictionary(k => k, Environment.GetEnvironmentVariable);
        Process? old = null, helper = null, upgraded = null;
        UpdateTicket? ticket = null;
        try
        {
            foreach (var (key, value) in environment) Environment.SetEnvironmentVariable(key, value);
            File.WriteAllText(overrides, """{"schema":1,"tasks":[{"id":"probe","name":"任务修订保留测试","zones":[]}]}""");
            var overridesHash = UpdateFiles.Hash(overrides);
            var config = new UpdateSettings { AutoCheck = false };
            config.Save();
            PlayerLocator.SetSetting("taskOverridesFile", overrides);
            PlayerLocator.SetSetting("probe", id);
            PlayerLocator.SaveFolder(shots);
            new MapViewSettings { MapKey = "lighthouse", ShowLabels = true, ShowLoot = false }.Save();
            Check(!UpdateSettings.Load().AutoCheck && PlayerLocator.GetSetting("probe") == id, "cannot write test settings");
            var start = new ProcessStartInfo(target)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = root
            };
            old = Process.Start(start) ?? throw new IOException("Old application launch failed");
            Check(old.WaitForInputIdle(30000) && Owns(old, target), "old desktop did not initialize");
            Console.WriteLine($"Old desktop running: {before}, PID {old.Id}");

            var source = new ReleaseHandler(newFile, tag, digest, false);
            using var updater = new AppUpdate(config, source);
            var offer = (await updater.CheckAsync(before, default)).Offer;
            Check(offer != null && offer.Tag == tag && offer.Sha256 == digest && offer.Version == after,
                "release metadata not recognized by 0.4.15 updater");
            var fallback = new ReleaseHandler(newFile, tag, digest, true);
            using var manual = new AppUpdate(config, fallback);
            var page = (await manual.CheckAsync(before, default)).Offer;
            Check(fallback.UsedChecksum && page?.Version == after && page.Sha256 == digest &&
                page.Size == offer!.Size && page.Download == offer.Download, "GitHub page/checksum fallback failed");
            var payload = await updater.DownloadAsync(offer!, null, default);
            Check(source.Streams == 1 && payload.Sha256 == digest && UpdateFiles.Hash(payload.Payload) == digest, "streamed payload changed");
            ticket = UpdateInstaller.Prepare(payload, target, old, target);
            var helperPath = Path.Combine(ticket.Directory, "updater.exe");
            Check(UpdateFiles.Hash(helperPath) == originalHash && ticket.Plan.OldHash == originalHash &&
                ticket.Plan.NewHash == digest, "helper must be byte-identical to the old app");
            await UpdateInstaller.StartHelperAsync(ticket, default);
            var ready = UpdateFiles.ReadJson<UpdateSignal>(Path.Combine(ticket.Directory, "ready.json"))!;
            helper = Process.GetProcessById(ready.Pid);
            Check(Owns(helper, helperPath) && ready.Nonce == ticket.Plan.Nonce && !old.HasExited &&
                UpdateFiles.Hash(target) == originalHash, "old helper not ready or early replacement");
            Console.WriteLine($"Old updater ready: PID {helper.Id}, incoming SHA-256 {digest}");
            await CloseTestProcess(old, target);
            Check(old.HasExited, "old process is still running");
            await helper.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(95));
            var result = UpdateFiles.ReadJson<UpdateOutcome>(Path.Combine(ticket.Directory, "result.json"));
            Check(helper.ExitCode == 0 && result?.Status == "success" && result.Target == target,
                "old helper failed: " + (result?.Message ?? "no result"));
            var signal = UpdateFiles.ReadJson<UpdateSignal>(Path.Combine(ticket.Directory, "healthy.json"));
            Check(signal?.Nonce == ticket.Plan.Nonce && signal.Version == after.ToString(4), "no matching new-app startup acknowledgement");
            upgraded = Process.GetProcessById(signal!.Pid);
            Check(Owns(upgraded, target) && upgraded.WaitForInputIdle(30000), "new UI was not running from the updated path");
            Check(UpdateFiles.Hash(target) == digest && VersionOf(target) == after, "wrong executable after replacement");
            Check(File.Exists(result!.Backup) && UpdateFiles.Hash(result.Backup) == originalHash, "old executable backup missing");
            Check(UpdateInstaller.LastOutcome()?.Status == "success", "missing persisted transaction result");
            await Task.Delay(1000);
            Check(!upgraded.HasExited, "new program exited immediately after first frame");
            Console.WriteLine($"New desktop acknowledged: {after}, PID {upgraded.Id}, {result.Message}");
            await CloseTestProcess(upgraded, target);
            Check(PlayerLocator.GetSetting("probe") == id && !UpdateSettings.Load().AutoCheck &&
                PlayerLocator.SavedFolder == shots, "user settings not preserved");
            Check(MapViewSettings.Load() is { MapKey: "lighthouse", ShowLabels: true, ShowLoot: false }, "map or layer preferences changed");
            Check(TaskOverrides.FilePath == overrides && UpdateFiles.Hash(overrides) == overridesHash,
                "task overrides changed");
            Check(UpdateFiles.Hash(oldFile) == originalHash && UpdateFiles.Hash(newFile) == digest, "source executable modified");
            Console.WriteLine($"PASS: {checks} cross-generation update checks · {ticket.Directory}");
            return checks;
        }
        finally
        {
            try
            {
                if (helper is { HasExited: false })
                {
                    ticket?.Cancel();
                    await helper.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(75));
                }
                // Includes an old desktop relaunched by automatic rollback after a failed start.
                foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(target)))
                    using (process) await CloseTestProcess(process, target);
            }
            finally
            {
                helper?.Dispose(); old?.Dispose(); upgraded?.Dispose();
                foreach (var (key, value) in previous) Environment.SetEnvironmentVariable(key, value);
            }
        }
    }
}
