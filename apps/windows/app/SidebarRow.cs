using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Noren.Core;
using Windows.Storage.Streams;

namespace Noren;

internal sealed class SidebarRow : Grid
{
    internal ItemScope Scope { get; }
    internal int? Group { get; }
    internal string Label { get; private set; } = "";
    internal int Count { get; private set; }
    internal bool HasIcon { get; private set; }
    internal bool Heading { get; }
    internal bool Section { get; private set; }
    private readonly TextBlock label = new() { FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock count = new() { FontSize = 12, MinWidth = 24, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock letter = new() { FontSize = 10, FontWeight = Microsoft.UI.Text.FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border icon = new() { Width = 16, Height = 16, CornerRadius = new CornerRadius(3) };
    private Uri? iconUrl;
    private (string, int, Uri?, bool, bool)? state;
    internal SidebarRow(ItemScope scope, int? group, bool heading = false)
    {
        Scope = scope;
        Group = group;
        Heading = heading;
        if (heading) label.Style = (Style)Application.Current.Resources["SecondaryText"];
        ColumnSpacing = 6;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        icon.Child = letter;
        icon.Style = (Style)Application.Current.Resources["FeedIconSurface"];
        count.Style = (Style)Application.Current.Resources["SidebarCount"];
        letter.Style = (Style)Application.Current.Resources["SecondaryText"];
        Grid.SetColumn(label, 1);
        Grid.SetColumn(count, 2);
        Children.Add(icon);
        Children.Add(label);
        Children.Add(count);
    }
    internal void Update(string name, int unread, Uri? url, bool feed, bool section)
    {
        var next = (name, unread, url, feed, section);
        if (state == next) return;
        state = next;
        if (Label != name)
        {
            Label = label.Text = name;
            var trimmed = name.Trim();
            letter.Text = trimmed.Length == 0 ? "?" : StringInfo.GetNextTextElement(trimmed);
        }
        if (Count != unread) { Count = unread; count.Text = unread > 0 ? unread.ToString("N0") : ""; }
        Section = section;
        icon.Visibility = feed ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(this, unread > 0 ? $"{name}、{unread}" : name);
        if (iconUrl == url) return;
        iconUrl = url;
        HasIcon = false;
        icon.Child = letter;
        if (url is not null) _ = LoadIcon(url);
    }
    private async Task LoadIcon(Uri url)
    {
        var source = await FeedIcons.Load(url);
        if (iconUrl != url || source is null) return;
        icon.Child = new Image { Source = source, Width = 16, Height = 16, Stretch = Stretch.Uniform };
        HasIcon = true;
    }
}

internal static class FeedIcons
{
    private static readonly HttpClient client = new(new HttpClientHandler
    {
        UseCookies = false, UseDefaultCredentials = false, Credentials = null,
        AutomaticDecompression = DecompressionMethods.All
    });
    private static readonly Dictionary<Uri, Task<ImageSource?>> cache = [];
    internal static Task<ImageSource?> Load(Uri url)
    {
        if (!cache.TryGetValue(url, out var task)) cache[url] = task = Fetch(url);
        _ = RemoveFailure(url, task);
        return task;
    }
    private static async Task RemoveFailure(Uri url, Task<ImageSource?> task)
    {
        if (await task is null && cache.TryGetValue(url, out var current) && ReferenceEquals(current, task))
            cache.Remove(url);
    }
    private static async Task<ImageSource?> Fetch(Uri url)
    {
        try
        {
            if (url.Scheme is not ("http" or "https") || url.Host.Length == 0 || url.UserInfo.Length > 0) return null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > 1_048_576) return null;
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await input.ReadAsync(buffer, timeout.Token)) > 0)
            {
                if (bytes.Length + read > 1_048_576) return null;
                bytes.Write(buffer, 0, read);
            }
            var data = bytes.ToArray();
            if (data.Length == 0) return null;
            var type = response.Content.Headers.ContentType?.MediaType;
            var start = Encoding.UTF8.GetString(data, 0, Math.Min(data.Length, 1024)).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            bool svg = string.Equals(type, "image/svg+xml", StringComparison.OrdinalIgnoreCase) || start.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
                start.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) && start.Contains("<svg", StringComparison.OrdinalIgnoreCase);
            bool raster = data.Length >= 4 && (data[0] == 0x89 && data[1] == 0x50 || data[0] == 0xff && data[1] == 0xd8 ||
                data[0] == 0x47 && data[1] == 0x49 || data[0] == 0x42 && data[1] == 0x4d ||
                data[0] == 0 && data[1] == 0 && data[2] == 1 || start.StartsWith("RIFF", StringComparison.Ordinal));
            if (!svg && !raster && type?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true) return null;
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(data);
                await writer.StoreAsync();
            }
            stream.Seek(0);
            if (svg)
            {
                var image = new SvgImageSource { RasterizePixelWidth = 32, RasterizePixelHeight = 32 };
                return await image.SetSourceAsync(stream) == SvgImageSourceLoadStatus.Success ? image : null;
            }
            var bitmap = new BitmapImage { DecodePixelWidth = 32 };
            await bitmap.SetSourceAsync(stream);
            return bitmap.PixelWidth > 0 ? bitmap : null;
        }
        catch { return null; }
    }
}
