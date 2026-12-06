namespace VideoRender.Client.Services;

/// <summary>Результат сохранения видеофайла.</summary>
public record VideoSaveResult(bool Saved, string? Message = null);

/// <summary>
/// Сохранение видео на устройство нативными средствами платформы:
/// Windows — диалог «Сохранить как» (FileSavePicker), Android — MediaStore (Movies/VideoRender),
/// iOS/MacCatalyst — диалог «Файлы» (UIDocumentPicker). Без внешних зависимостей.
/// </summary>
public static class VideoFileSaver
{
    public static async Task<VideoSaveResult> SaveAsync(string fileName, Stream content, CancellationToken ct = default)
    {
        try
        {
#if WINDOWS
            var picker = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.VideosLibrary,
                SuggestedFileName = Path.GetFileNameWithoutExtension(fileName)
            };
            picker.FileTypeChoices.Add("Видео MP4", new List<string> { ".mp4" });

            // WinUI-пикеру нужен HWND родительского окна.
            if (Application.Current?.Windows[0].Handler?.PlatformView is Microsoft.UI.Xaml.Window winUiWindow)
            {
                IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(winUiWindow);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            }

            Windows.Storage.StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null) return new VideoSaveResult(false, "Сохранение отменено");

            using (var output = await file.OpenStreamForWriteAsync())
            {
                await content.CopyToAsync(output, ct);
            }
            return new VideoSaveResult(true, $"Видео сохранено: {file.Path}");
#elif ANDROID
            var context = Android.App.Application.Context;
            if (Android.OS.Build.VERSION.SdkInt >= Android.OS.BuildVersionCodes.Q)
            {
                // MediaStore: публичная папка Movies/VideoRender без разрешений (API 29+).
                var values = new Android.Content.ContentValues();
                values.Put(Android.Provider.MediaStore.IMediaColumns.DisplayName, fileName);
                values.Put(Android.Provider.MediaStore.IMediaColumns.MimeType, "video/mp4");
                values.Put(Android.Provider.MediaStore.IMediaColumns.RelativePath,
                    Android.OS.Environment.DirectoryMovies + "/VideoRender");

                Android.Net.Uri? uri = context.ContentResolver.Insert(
                    Android.Provider.MediaStore.Video.Media.ExternalContentUri, values);
                if (uri is null) return new VideoSaveResult(false, "Не удалось создать файл в MediaStore");

                using (var output = context.ContentResolver.OpenOutputStream(uri)
                    ?? throw new IOException("Не удалось открыть поток MediaStore"))
                {
                    await content.CopyToAsync(output, ct);
                }
                return new VideoSaveResult(true, $"Видео сохранено: Movies/VideoRender/{fileName}");
            }
            else
            {
                // API 24–28: каталог приложения во внешнем хранилище (доступен через файловый менеджер).
                string dir = context.GetExternalFilesDir(Android.OS.Environment.DirectoryMovies)?.AbsolutePath
                    ?? context.FilesDir!.AbsolutePath;
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, fileName);
                using (var output = File.Create(path))
                {
                    await content.CopyToAsync(output, ct);
                }
                return new VideoSaveResult(true, $"Видео сохранено: {path}");
            }
#elif IOS || MACCATALYST
            // Временный файл + системный диалог «Файлы» (экспорт копии).
            string tmpPath = Path.Combine(Path.GetTempPath(), fileName);
            using (var tmp = File.Create(tmpPath))
            {
                await content.CopyToAsync(tmp, ct);
            }

            var picker = new UIKit.UIDocumentPickerViewController(
                new[] { Foundation.NSUrl.FromFilename(tmpPath) },
                UIKit.UIDocumentPickerMode.Export);
            picker.DidPickDocumentAtUrls += (_, _) =>
            {
                try { File.Delete(tmpPath); } catch { /* временный файл уже не нужен */ }
            };

            UIKit.UIWindow? keyWindow = UIKit.UIApplication.SharedApplication.ConnectedScenes
                .OfType<UIKit.UIWindowScene>()
                .SelectMany(scene => scene.Windows)
                .FirstOrDefault(window => window.IsKeyWindow);
            keyWindow?.RootViewController?.PresentViewController(picker, true, null);

            return new VideoSaveResult(true, "Выберите папку в диалоге «Файлы»");
#else
            await Task.CompletedTask;
            return new VideoSaveResult(false, "Платформа не поддерживает сохранение");
#endif
        }
        catch (Exception ex)
        {
            return new VideoSaveResult(false, "Ошибка сохранения: " + ex.Message);
        }
    }
}