using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Windows;

namespace ITool;

public sealed record ReleaseUpdate(Version Version, string? Download)
{
    const string Repo = "alicefelitsa/ITool";
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(12) };
    public static readonly Version Current = new(typeof(MainWindow).Assembly.GetName().Version!.ToString(3));

    public static ReleaseUpdate Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString();
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean() ||
            tag is null || !Version.TryParse(tag.TrimStart('v','V'), out var version) ||
            version.Build < 0 || version.Revision >= 0 || (tag != $"v{version}" && tag != $"V{version}" && tag != version.ToString()))
            throw new JsonException();

        var file = $"ITool-{version}-win-x64.zip";
        bool ready = root.GetProperty("assets").EnumerateArray().Any(a =>
            a.GetProperty("name").GetString() == file && a.GetProperty("state").GetString() == "uploaded");
        return new(version, ready ? $"https://github.com/{Repo}/releases/download/{tag}/{file}" : null);
    }

    public static async Task<ReleaseUpdate> LatestAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
        request.Headers.UserAgent.ParseAdd($"ITool/{Current}");
        using var response = await Client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync());
    }
}

public partial class MainWindow
{
    async void CheckUpdates(object sender, RoutedEventArgs e)
    {
        if (!UpdateButton.IsEnabled) return;
        UpdateButton.IsEnabled = false;
        UpdateButton.Content = "检查中…";
        void Notify(string message)
        {
            if (IsVisible) MessageBox.Show(this, message, "检查更新", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        try
        {
            var latest = await ReleaseUpdate.LatestAsync();
            if (!IsVisible) return;
            if (latest.Version <= ReleaseUpdate.Current)
                Notify($"当前版本 ITool {ReleaseUpdate.Current}，暂无可用更新。");
            else if (latest.Download is null)
                Notify($"发现 ITool {latest.Version}，绿色包尚未发布，请稍后再试。");
            else if (MessageBox.Show(this, $"当前版本 {ReleaseUpdate.Current}，发现新版本 {latest.Version}。\n是否用浏览器下载绿色免安装包？",
                "检查更新", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo(latest.Download) { UseShellExecute = true });
        }
        catch (OperationCanceledException) { Notify("检查更新超时，请稍后重试。"); }
        catch (HttpRequestException) { Notify("暂时无法访问 GitHub，请检查网络或稍后重试。"); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        { Notify("无法读取 GitHub 版本信息，请稍后重试。"); }
        catch (System.ComponentModel.Win32Exception) { Notify("无法打开默认浏览器，请前往 GitHub Releases 下载。"); }
        finally
        {
            UpdateButton.Content = "检查更新";
            UpdateButton.IsEnabled = true;
        }
    }
}
