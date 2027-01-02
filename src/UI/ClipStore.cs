using System.Collections.Concurrent;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Otkat;

public sealed class ClipItem
{
    public string Path, Game, Kind; public DateTime Time; public long Size; public double Duration; public event Action Ready;
    byte[] _jpg; readonly WeakReference<BitmapSource> _live = new(null);
    /// <summary>Картинка хранится сжатой, а развёрнутая живёт, только пока её показывают: иначе сотни клипов занимают сотни мегабайт.</summary>
    public void SetThumb(BitmapSource b) { var e = new JpegBitmapEncoder { QualityLevel = 94 }; e.Frames.Add(BitmapFrame.Create(b)); using var m = new MemoryStream(); e.Save(m); _jpg = m.ToArray(); _live.SetTarget(b); }
    public BitmapSource Thumb
    {
        get
        {
            if (_jpg == null) return null; if (_live.TryGetTarget(out var b)) return b;
            b = BitmapFrame.Create(new MemoryStream(_jpg), BitmapCreateOptions.None, BitmapCacheOption.OnLoad); b.Freeze(); _live.SetTarget(b); return b;
        }
    }
    public void Raise() => Ready?.Invoke();
    public string When => Time.Date == DateTime.Today ? Time.ToString("HH:mm") : Time.ToString("d MMM, HH:mm");
}

/// <summary>Только клипы, сделанные «Откатом». Старые файлы NVIDIA остаются в папке, но в список не попадают.</summary>
public static partial class ClipStore
{
    [GeneratedRegex(@" \d{4}\.\d\d\.\d\d - \d\d\.\d\d\.\d\d (повтор|запись)")] private static partial Regex Ours();
    static readonly ConcurrentDictionary<string, ClipItem> Cache = new(); static readonly ConcurrentDictionary<string, bool> Tagged = new();
    static readonly BlockingCollection<ClipItem> Queue = new();
    static ClipStore() => new Thread(Work) { IsBackground = true, Name = "thumbs", Priority = ThreadPriority.BelowNormal }.Start();

    public static Task<List<ClipItem>> Load() => Task.Run(() =>
    {
        try
        {
            HashSet<string> busy; lock (Core.I.Writing) busy = new(Core.I.Writing, StringComparer.OrdinalIgnoreCase);
            return new DirectoryInfo(Core.I.S.Folder).EnumerateFiles("*.mp4", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Where(f => f.Length > 0 && !busy.Contains(f.FullName) && (Ours().IsMatch(f.Name) || Tagged.GetOrAdd(f.FullName + f.Length, _ => ClipInfo.HasOurTag(f.FullName))))
                .OrderByDescending(f => f.LastWriteTime).Take(300)
                .Select(f => Cache.GetOrAdd(f.FullName + f.Length, _ =>
                {
                    var c = new ClipItem { Path = f.FullName, Time = f.LastWriteTime, Size = f.Length, Game = Ours().IsMatch(f.Name) ? f.Directory!.Name : System.IO.Path.GetFileNameWithoutExtension(f.Name), Kind = f.Name.Contains("монтаж") ? "Готовое видео" : f.Name.Contains("запись") ? "Запись" : Ours().IsMatch(f.Name) ? "Повтор" : f.Directory!.Name };
                    Queue.Add(c); return c;
                })).ToList();
        }
        catch (Exception e) { Log.Info("список клипов: " + e.Message); return new List<ClipItem>(); }
    });

    static void Work()
    {
        foreach (var c in Queue.GetConsumingEnumerable())
            try
            {
                var i = ClipInfo.Read(c.Path); c.Duration = i.Duration;
                using var v = new VideoReader(c.Path, 640, 360, 2); v.Seek(i.Duration * 0.5);
                if (v.Next()) { var px = new byte[v.W * v.H * 4]; v.Convert(px); var b = BitmapSource.Create(v.W, v.H, 96, 96, PixelFormats.Bgr32, null, px, v.W * 4); b.Freeze(); c.SetThumb(b); }
                Application.Current?.Dispatcher.BeginInvoke(c.Raise);
            }
            catch (Exception e) { Log.Info("миниатюра: " + e.Message); }
    }

    public static void Delete(ClipItem c)
    {
        try { Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(c.Path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin); }
        catch (Exception x) { Log.Error("delete", x); }
    }
    public static void Reveal(string path) => System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");

    /// <summary>Картинка клипа с длительностью в углу.</summary>
    public static FrameworkElement Picture(ClipItem c, double w, double h, double r)
    {
        var im = new System.Windows.Controls.Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var t = Look.Text("", h > 90 ? 12.5 : 11); var tag = new System.Windows.Controls.Border { Background = Look.Solid(Colors.Black, 0.7), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 2), Margin = new Thickness(h > 90 ? 8 : 4), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Child = t, Visibility = Visibility.Collapsed };
        async void Fill() { if (c.Duration <= 0) return; im.Source = await Task.Run(() => c.Thumb); t.Text = Core.Time(c.Duration); tag.Visibility = Visibility.Visible; }
        c.Ready += Fill; Fill();
        var g = new System.Windows.Controls.Grid { Width = w, Height = h, Background = Look.B("Card"), Clip = new RectangleGeometry(new Rect(0, 0, w, h), r, r) }; g.Children.Add(im); g.Children.Add(tag); return g;
    }
}
