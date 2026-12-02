using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MediaTransfer.Core;
using MediaTransfer.Infrastructure;

namespace MediaTransfer.Desktop;

public partial class MediaPreviewPane : UserControl
{
    private readonly Dictionary<string, BitmapSource> thumbnails = [];
    private readonly Queue<string> cacheOrder = new();
    private IMediaSource? source;
    private MediaAsset? selected;
    private CancellationTokenSource? request;
    private Task pending = Task.CompletedTask;
    private PreviewVideoFile? videoFile;
    private MediaElement? player;
    private bool paused;

    public MediaPreviewPane()
    {
        InitializeComponent();
        Unloaded += async (_, _) => await SuspendAsync();
    }

    public void SetSelection(IMediaSource mediaSource, MediaAsset? asset)
    {
        if (source == mediaSource && asset == selected) return;
        ResetSelection();
        source = mediaSource;
        selected = asset;
        if (asset == null) return;
        PreviewTitle.Text = asset.FileName;
        PreviewTitle.ToolTip = asset.FileName;
        VideoControls.Visibility = asset.Kind == "Video" ? Visibility.Visible : Visibility.Collapsed;
        PlayButton.IsEnabled = PreviewVideoFile.IsSupported(asset);
        PlayButton.Content = "Play video";
        if (thumbnails.TryGetValue(asset.StableKey, out var image))
        {
            PreviewImage.Source = image;
            ShowThumbnailStatus(asset);
            return;
        }
        if (mediaSource is not IMediaThumbnailSource provider)
        {
            ShowThumbnailStatus(asset);
            return;
        }
        PreviewStatus.Text = "Loading preview…";
        Queue(async token =>
        {
            await Task.Delay(180, token);
            var thumbnail = await Task.Run(async () =>
            {
                var bytes = await provider.ReadThumbnailAsync(asset, token);
                token.ThrowIfCancellationRequested();
                return DecodeThumbnail(bytes);
            }, token);
            token.ThrowIfCancellationRequested();
            if (thumbnails.Count >= 12) thumbnails.Remove(cacheOrder.Dequeue());
            cacheOrder.Enqueue(asset.StableKey);
            thumbnails[asset.StableKey] = thumbnail;
            PreviewImage.Source = thumbnail;
            ShowThumbnailStatus(asset);
        });
    }

    private static BitmapSource DecodeThumbnail(byte[] bytes)
    {
        if (bytes.Length is 0 or > 4 * 1024 * 1024) throw new InvalidDataException();
        using var stream = new MemoryStream(bytes, writable: false);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        var width = frame.PixelWidth;
        var height = frame.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > 16_777_216) throw new InvalidDataException();
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        if (width >= height) image.DecodePixelWidth = Math.Min(width, 512);
        else image.DecodePixelHeight = Math.Min(height, 512);
        image.EndInit();
        image.Freeze();
        return image;
    }

    public Task SuspendAsync()
    {
        ResetSelection();
        return pending;
    }

    private void ResetSelection()
    {
        request?.Cancel();
        StopPlayer();
        selected = null;
        PreviewImage.Source = null;
        VideoControls.Visibility = Visibility.Collapsed;
        PreviewTitle.Text = "Media preview";
        PreviewTitle.ToolTip = null;
        PreviewStatus.Text = "Select a photo or video.";
    }

    private void ShowThumbnailStatus(MediaAsset asset)
    {
        var hasImage = PreviewImage.Source != null;
        PreviewStatus.Text = asset.Kind switch
        {
            "Video" when !PreviewVideoFile.IsSupported(asset) => "Export this video to play the full file on your PC.",
            "Video" when hasImage => "Ready to play.",
            "Video" => "The iPhone did not supply a poster. You can still play this video.",
            _ when hasImage => asset.DisplaySize,
            _ => "The iPhone did not supply a thumbnail for this photo."
        };
    }

    private void Queue(Func<CancellationToken, Task> action)
    {
        request?.Cancel();
        var previous = pending;
        var next = new CancellationTokenSource();
        request = next;
        pending = Dispatcher.InvokeAsync(RunAsync).Task.Unwrap();

        async Task RunAsync()
        {
            try
            {
                await previous;
                next.Token.ThrowIfCancellationRequested();
                await action(next.Token);
            }
            catch (OperationCanceledException) when (next.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (request == next && !next.IsCancellationRequested && selected is { } asset)
                {
                    if (error is SourceFailure { Code: "ThumbnailUnavailable" }) ShowThumbnailStatus(asset);
                    else PreviewStatus.Text = error.Message switch
                    {
                        "PreviewSpace" => "The temporary drive needs more free space to play this video.",
                        "PreviewInUse" => "Another window is playing a video. Stop its preview and try again.",
                        "DeviceTimeout" => "The iPhone took too long to provide the preview.",
                        "AccessUnavailableUnlockTrust" => "Unlock the iPhone and confirm Trust to load this preview.",
                        "SourceChangedRescanRequired" or "MediaUnavailableRescan" => "Scan the iPhone again to refresh this item.",
                        _ => "The preview could not be loaded. You can still try exporting this file."
                    };
                    PlayButton.IsEnabled = PreviewVideoFile.IsSupported(asset);
                    StopButton.Visibility = Visibility.Collapsed;
                }
            }
            finally
            {
                if (request == next) request = null;
                next.Dispose();
            }
        }
    }

    private void PlayVideo(object sender, RoutedEventArgs e)
    {
        if (source is not { } mediaSource || selected is not { } asset || !PreviewVideoFile.IsSupported(asset)) return;
        if (player != null)
        {
            if (paused) { player.Play(); PlayButton.Content = "Pause"; PreviewStatus.Text = "Playing."; }
            else { player.Pause(); PlayButton.Content = "Resume"; PreviewStatus.Text = "Paused."; }
            paused = !paused;
            return;
        }
        PlayButton.IsEnabled = false;
        StopButton.Visibility = Visibility.Visible;
        PreviewStatus.Text = $"Preparing {asset.DisplaySize} for playback…";
        Queue(async token =>
        {
            var prepared = await Task.Run(() => PreviewVideoFile.PrepareAsync(mediaSource, asset, token), token);
            if (token.IsCancellationRequested) { prepared.Dispose(); return; }
            videoFile = prepared;
            try
            {
                var media = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, Stretch = Stretch.Uniform };
                player = media;
                VideoHost.Content = media;
                media.MediaOpened += (_, _) =>
                {
                    if (player != media) return;
                    PlayButton.Content = "Pause";
                    PlayButton.IsEnabled = true;
                    PreviewStatus.Text = "Playing.";
                };
                media.MediaFailed += (_, _) =>
                {
                    if (player != media) return;
                    StopPlayer();
                    PreviewStatus.Text = "Windows could not play this video. Export it to open it in another player.";
                };
                media.MediaEnded += (_, _) =>
                {
                    if (player != media) return;
                    media.Pause();
                    media.Position = TimeSpan.Zero;
                    paused = true;
                    PlayButton.Content = "Replay";
                    PreviewStatus.Text = "Playback finished.";
                };
                PreviewStatus.Text = "Opening video…";
                media.Source = new Uri(prepared.FilePath);
                media.Play();
            }
            catch { StopPlayer(); throw; }
        });
    }

    private void StopVideo(object sender, RoutedEventArgs e)
    {
        request?.Cancel();
        StopPlayer();
        if (selected != null) ShowThumbnailStatus(selected);
    }

    private void StopPlayer()
    {
        if (player is { } active)
        {
            player = null;
            active.Close();
            VideoHost.Content = null;
        }
        videoFile?.Dispose();
        videoFile = null;
        paused = false;
        PlayButton.Content = "Play video";
        PlayButton.IsEnabled = selected != null && PreviewVideoFile.IsSupported(selected);
        StopButton.Visibility = Visibility.Collapsed;
    }
}
