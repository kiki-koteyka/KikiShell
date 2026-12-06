using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace KikiShell.App;

public partial class MainWindow
{
    private string? _wallpaperCandidate;
    private bool _wallpaperPlaying;
    private bool _wallpaperVideoReady;

    private void WallpaperPageVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (WallpaperPreviewVideo is null) return;
        if (WallpaperPage.IsVisible) LoadWallpaperPreview(_saved.WallpaperPreviewPath);
        else ReleaseWallpaperPreview();
    }

    private void ReleaseWallpaperPreview()
    {
        _wallpaperCandidate = null;
        _wallpaperPlaying = _wallpaperVideoReady = false;
        WallpaperPreviewVideo.Close();
        WallpaperPreviewVideo.Source = null;
        WallpaperPreviewImage.Source = null;
        WallpaperPlayback.Content = "Воспроизвести";
        WallpaperPlayback.IsEnabled = false;
        WallpaperEmpty.Visibility = Visibility.Visible;
    }

    private void ChooseWallpaperPreview(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Выбрать файл для предпросмотра",
            Filter = "Изображения и видео|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.mp4;*.wmv;*.avi;*.mov",
        };
        if (dialog.ShowDialog(this) == true) LoadWallpaperPreview(dialog.FileName);
    }

    private void LoadWallpaperPreview(string? path)
    {
        ReleaseWallpaperPreview();
        WallpaperReset.IsEnabled = path is not null || _saved.WallpaperPreviewPath is not null;
        WallpaperStatus.Text = "Выбери локальное изображение или видео.";
        if (path is null) return;
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
        {
            WallpaperStatus.Text = "Файл не найден. Выбери другой или сбрось выбор.";
            return;
        }
        try
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is ".mp4" or ".wmv" or ".avi" or ".mov")
            {
                _wallpaperCandidate = path;
                WallpaperPreviewVideo.Source = new Uri(path);
                WallpaperStatus.Text = "Открываю видео…";
                WallpaperPreviewVideo.Play();
                return;
            }
            if (extension is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif"))
                throw new NotSupportedException("Формат не поддерживается.");
            using var stream = File.OpenRead(path);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 1280;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            WallpaperPreviewImage.Source = image;
            WallpaperEmpty.Visibility = Visibility.Collapsed;
            SaveWallpaperPreview(path);
        }
        catch (Exception ex) when (IsProfileError(ex) || ex is NotSupportedException or System.IO.FileFormatException)
        {
            WallpaperStatus.Text = "Не удалось открыть файл: " + ex.Message;
        }
    }

    private void SaveWallpaperPreview(string? path)
    {
        WallpaperStatus.Text = path is null ? "Выбор сброшен." : Path.GetFileName(path);
        if (path == _saved.WallpaperPreviewPath) return;
        if (!_loadedSavedProfile)
        {
            WallpaperStatus.Text += " Предпросмотр не сохранён: исходный профиль защищён.";
            return;
        }
        try
        {
            var settings = _saved with { WallpaperPreviewPath = path };
            _store.Save(settings);
            _saved = settings;
        }
        catch (Exception ex) when (IsProfileError(ex))
        {
            WallpaperStatus.Text += " Не удалось сохранить: " + ex.Message;
        }
    }

    private void WallpaperVideoOpened(object sender, RoutedEventArgs e)
    {
        if (_wallpaperCandidate is not { } path || !WallpaperPage.IsVisible) return;
        WallpaperPreviewVideo.Pause();
        _wallpaperVideoReady = true;
        WallpaperPlayback.IsEnabled = true;
        WallpaperEmpty.Visibility = Visibility.Collapsed;
        SaveWallpaperPreview(path);
    }

    private void WallpaperVideoFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (_wallpaperCandidate is null) return;
        ReleaseWallpaperPreview();
        WallpaperStatus.Text = "Видео не открылось. Проверь формат и кодек.";
    }

    private void WallpaperVideoEnded(object sender, RoutedEventArgs e)
    {
        if (!_wallpaperVideoReady) return;
        WallpaperPreviewVideo.Position = TimeSpan.Zero;
        WallpaperPreviewVideo.Pause();
        _wallpaperPlaying = false;
        WallpaperPlayback.Content = "Воспроизвести";
    }

    private void ToggleWallpaperPlayback(object sender, RoutedEventArgs e)
    {
        if (!_wallpaperVideoReady) return;
        _wallpaperPlaying = !_wallpaperPlaying;
        if (_wallpaperPlaying) WallpaperPreviewVideo.Play();
        else WallpaperPreviewVideo.Pause();
        WallpaperPlayback.Content = _wallpaperPlaying ? "Пауза" : "Воспроизвести";
    }

    private void ResetWallpaperPreview(object sender, RoutedEventArgs e)
    {
        ReleaseWallpaperPreview();
        SaveWallpaperPreview(null);
        WallpaperReset.IsEnabled = _saved.WallpaperPreviewPath is not null;
    }
}
