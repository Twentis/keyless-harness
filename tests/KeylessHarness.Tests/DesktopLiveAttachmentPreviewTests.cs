using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>B26-d: inline image thumbnails in Feed.Attachment (png/jpg/gif/webp, <=240px, radius 8, click opens, safe fallback).</summary>
public class DesktopLiveAttachmentPreviewTests
{
    static string Shots { get { var d = T.RepoFile("bin/b27-check"); Directory.CreateDirectory(d); return d; } }

    static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var render = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(8) };
        render.Tick += (_, _) => AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        render.Start();
        DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromMilliseconds(Math.Max(1, ms)));
        Dispatcher.UIThread.PushFrame(frame);
        render.Stop();
        Dispatcher.UIThread.RunJobs();
    }

    static string WriteTestPng(string dir, string name, int w, int h, byte r, byte g, byte b)
    {
        var path = Path.Combine(dir, name);
        using var wb = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (var fb = wb.Lock())
        {
            var row = new byte[w * 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    var checker = ((x / 16) + (y / 16)) % 2 == 0;
                    row[x * 4 + 0] = checker ? b : (byte)(b / 2);
                    row[x * 4 + 1] = checker ? g : (byte)(g / 2);
                    row[x * 4 + 2] = checker ? r : (byte)(r / 2);
                    row[x * 4 + 3] = 255;
                }
                System.Runtime.InteropServices.Marshal.Copy(row, 0, fb.Address + y * fb.RowBytes, row.Length);
            }
        }
        wb.Save(path);
        return path;
    }

    [Theory]
    [InlineData("shot.png", true)]
    [InlineData("PHOTO.JPG", true)]
    [InlineData("pic.jpeg", true)]
    [InlineData("anim.gif", true)]
    [InlineData("hero.webp", true)]
    [InlineData("report.pdf", false)]
    [InlineData("notes.txt", false)]
    [InlineData("archive.zip", false)]
    [InlineData("", false)]
    public void IsPreviewableImage_matches_supported_raster_extensions(string name, bool expected)
    {
        Assert.Equal(expected, Feed.IsPreviewableImage(name));
    }

    [AvaloniaFact]
    public void Live_Attachment_renders_bounded_240px_thumbnail_radius_8_click_opens_and_bad_files_fallback()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "keyless-b26d-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        try
        {
            var widePath = WriteTestPng(tmp, "wide.png", 480, 240, 80, 180, 240);
            var tallPath = WriteTestPng(tmp, "tall.png", 120, 480, 220, 140, 80);
            var badPath = Path.Combine(tmp, "broken.png");
            File.WriteAllBytes(badPath, new byte[] { 1, 2, 3, 4, 5, 6 });
            var txtPath = Path.Combine(tmp, "readme.txt");
            File.WriteAllText(txtPath, "hello");

            // Oversized cap rejects without throwing
            Assert.Null(Feed.DecodeAttachmentPreview(widePath, maxBytes: 10));

            var opened = new List<(string fid, bool folder)>();
            var cb = new FeedCallbacks
            {
                FontSize = () => 14.0,
                OpenShared = (fid, folder) => opened.Add((fid, folder)),
            };

            var (wideCard, _) = Feed.Build(new JsonObject { ["type"] = "attachment", ["fid"] = "f-wide", ["name"] = "wide.png", ["size"] = new FileInfo(widePath).Length, ["src"] = widePath }, cb);
            var (tallCard, _) = Feed.Build(new JsonObject { ["type"] = "attachment", ["fid"] = "f-tall", ["name"] = "tall.png", ["size"] = new FileInfo(tallPath).Length, ["src"] = tallPath }, cb);
            var (badCard, _) = Feed.Build(new JsonObject { ["type"] = "attachment", ["fid"] = "f-bad", ["name"] = "broken.png", ["size"] = 6, ["src"] = badPath }, cb);
            var (txtCard, _) = Feed.Build(new JsonObject { ["type"] = "attachment", ["fid"] = "f-txt", ["name"] = "readme.txt", ["size"] = 5, ["src"] = txtPath }, cb);

            var root = new StackPanel { Spacing = 10, Margin = new Thickness(16), Background = UiKit.Bg };
            root.Children.Add(wideCard!);
            root.Children.Add(tallCard!);
            root.Children.Add(badCard!);
            root.Children.Add(txtCard!);

            var w = new Window { Width = 680, Height = 760, Background = UiKit.Bg, Content = new ScrollViewer { Content = root } };
            w.Show();
            try
            {
                // Wait for async background decodes to post onto UI thread
                Border wideBox = null, tallBox = null;
                for (int i = 0; i < 40; i++)
                {
                    Pump(35);
                    wideBox = wideCard!.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "AttachmentPreviewBox");
                    tallBox = tallCard!.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "AttachmentPreviewBox");
                    if (wideBox is { IsVisible: true } && tallBox is { IsVisible: true }) break;
                }

                Assert.NotNull(wideBox);
                Assert.True(wideBox!.IsVisible);
                Assert.Equal(new CornerRadius(8), wideBox.CornerRadius);
                Assert.InRange(wideBox.Bounds.Width, 200, 244);
                Assert.InRange(wideBox.Bounds.Height, 100, 128);

                Assert.NotNull(tallBox);
                Assert.True(tallBox!.IsVisible);
                Assert.InRange(tallBox.Bounds.Height, 200, 244);
                Assert.InRange(tallBox.Bounds.Width, 50, 70);

                // Corrupt image stays hidden (falls back to normal download card)
                var badBox = badCard!.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "AttachmentPreviewBox");
                Assert.True(badBox == null || !badBox.IsVisible);

                // Non-image attachment creates no preview box
                Assert.DoesNotContain(txtCard!.GetVisualDescendants().OfType<Border>(), b => b.Name == "AttachmentPreviewBox");

                // Click thumbnail opens the shared file
                var pt = wideBox.TranslatePoint(new Point(wideBox.Bounds.Width / 2, wideBox.Bounds.Height / 2), w);
                Assert.NotNull(pt);
                w.MouseDown(pt!.Value, MouseButton.Left);
                w.MouseUp(pt.Value, MouseButton.Left);
                Pump(30);
                Assert.Single(opened);
                Assert.Equal(("f-wide", false), opened[0]);

                // Capture rendered frame for visual check
                var frame = w.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame!.Save(Path.Combine(Shots, "b26-d-attachment-preview.png"));
            }
            finally
            {
                w.Close();
            }
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void Live_Attachment_prefers_ResolveShared_copy_when_original_src_is_deleted_and_falls_back_to_src()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "keyless-b26d-share-" + Guid.NewGuid().ToString("N")[..8]);
        var shareDir = Path.Combine(tmp, ".keyless", "files", "fid123");
        Directory.CreateDirectory(shareDir);
        try
        {
            var sharedCopy = WriteTestPng(shareDir, "copy.png", 320, 160, 60, 210, 140);
            var deletedSrc = Path.Combine(tmp, "deleted-original.png"); // does not exist

            var cb = new FeedCallbacks
            {
                FontSize = () => 14.0,
                ResolveShared = fid => fid == "fid123" ? sharedCopy : null,
            };

            var evShared = new JsonObject { ["type"] = "attachment", ["fid"] = "fid123", ["name"] = "copy.png", ["size"] = new FileInfo(sharedCopy).Length, ["src"] = deletedSrc };
            Assert.Equal(sharedCopy, Feed.ResolveAttachmentPath(evShared, cb));

            // Fallback to src when ResolveShared returns null
            var fallbackSrc = WriteTestPng(tmp, "fallback.png", 200, 100, 200, 100, 180);
            var evFallback = new JsonObject { ["type"] = "attachment", ["fid"] = "unknown", ["name"] = "fallback.png", ["size"] = new FileInfo(fallbackSrc).Length, ["src"] = fallbackSrc };
            Assert.Equal(fallbackSrc, Feed.ResolveAttachmentPath(evFallback, cb));

            var (card, _) = Feed.Build(evShared, cb);
            var w = new Window { Width = 500, Height = 320, Background = UiKit.Bg, Content = card };
            w.Show();
            try
            {
                Border box = null;
                for (int i = 0; i < 40; i++)
                {
                    Pump(35);
                    box = card!.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "AttachmentPreviewBox");
                    if (box is { IsVisible: true }) break;
                }
                Assert.NotNull(box);
                Assert.True(box!.IsVisible);
                Assert.InRange(box.Bounds.Width, 200, 244);
            }
            finally { w.Close(); }
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }
}
