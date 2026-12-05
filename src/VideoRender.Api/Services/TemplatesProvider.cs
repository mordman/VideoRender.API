using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using VideoRender.Api.Contracts;

namespace VideoRender.Api.Services;

/// <summary>
/// Каталог шаблонов поверх сменного хранилища (ITemplateStore): файлы на диске
/// или PostgreSQL. Для рендеринга Playwright шаблоны всегда доступны как локальные
/// файлы: Disk работает прямо в wwwroot/templates, Postgres материализуется в кэш-каталог.
/// Аудиодорожки читаются из wwwroot/audio. Регистрируется как singleton.
/// </summary>
public class TemplatesProvider
{
    private const string TemplatesFolder = "templates";
    private const string AudioFolder = "audio";

    private readonly ILogger<TemplatesProvider> _logger;
    private readonly ITemplateStore _store;
    private readonly string _templatesRoot;
    private readonly string _audioRoot;
    private readonly ConcurrentDictionary<string, TemplateMetadata> _templates = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    private static readonly Regex TemplateNameRegex = new("^[a-z0-9][a-z0-9_-]{0,63}$", RegexOptions.Compiled);
    private static readonly string[] AllowedComplexities = ["simple", "medium", "advanced"];
    private const int MaxHtmlLength = 1_000_000;
    private const int MaxDurationSeconds = 300;

    /// <summary>Метаданные шаблона, описанные в HTML-комментарии &lt;!-- template-meta ... --&gt;.</summary>
    public sealed class TemplateMetadata
    {
        public string FileName = string.Empty;
        public string Title = string.Empty;
        public string Description = string.Empty;
        public string Complexity = "simple";
        public int DefaultDuration = 10;
        public int MinDuration = 5;
        public int MaxDuration = 60;
        public JsonDocument? Sample;
    }

    public TemplatesProvider(
        IWebHostEnvironment env,
        IOptions<TemplateStorageOptions> storageOptions,
        ITemplateStore store,
        ILogger<TemplatesProvider> logger)
    {
        _logger = logger;
        _store = store;
        _templatesRoot = store.LocalRoot
            ?? Path.Combine(env.ContentRootPath, storageOptions.Value.CacheDirectory);
        _audioRoot = Path.Combine(env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot"), AudioFolder);

        // Синхронная инициализация при старте: БД/каталог должны быть готовы
        // до первого запроса; в startup-контексте блокировка безопасна.
        _store.InitializeAsync().GetAwaiter().GetResult();
        if (_store.LocalRoot is null)
        {
            Directory.CreateDirectory(_templatesRoot);
            IReadOnlyList<TemplateDocument> documents = _store.LoadAllAsync().GetAwaiter().GetResult();

            if (documents.Count == 0)
            {
                // Первый запуск с Postgres: переносим встроенные шаблоны из wwwroot/templates.
                string bundledRoot = Path.Combine(env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot"), TemplatesFolder);
                if (Directory.Exists(bundledRoot))
                {
                    documents = new DiskTemplateStore(bundledRoot).LoadAllAsync().GetAwaiter().GetResult();
                    foreach (TemplateDocument document in documents)
                    {
                        _store.SaveAsync(document).GetAwaiter().GetResult();
                    }
                    _logger.LogInformation("Встроенные шаблоны ({Count} шт.) перенесены в PostgreSQL", documents.Count);
                }
            }

            foreach (TemplateDocument document in documents)
            {
                WriteLocalFiles(document.Name, document.Html, document.SampleJson);
            }
        }
        LoadTemplates();
    }

    private void LoadTemplates()
    {
        if (!Directory.Exists(_templatesRoot))
        {
            _logger.LogWarning("Папка шаблонов не найдена: {Path}", _templatesRoot);
            return;
        }

        foreach (string htmlPath in Directory.EnumerateFiles(_templatesRoot, "*.html"))
        {
            string name = Path.GetFileNameWithoutExtension(htmlPath);
            try
            {
                TemplateMetadata meta = ParseMetadata(htmlPath, name);
                _templates[name] = meta;
                _logger.LogInformation("Загружен шаблон {Template} ({Complexity}, {Duration}s)", name, meta.Complexity, meta.DefaultDuration);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Не удалось загрузить шаблон {Template}", name);
            }
        }
    }

    private TemplateMetadata ParseMetadata(string htmlPath, string name)
    {
        string html = File.ReadAllText(htmlPath);
        var meta = new TemplateMetadata { FileName = Path.GetFileName(htmlPath) };

        // Метаданные лежат в HTML-комментарии вида:
        // <!-- template-meta: title=...; description=...; complexity=simple|medium|advanced; defaultDuration=10; minDuration=5; maxDuration=60 -->
        foreach (string line in html.Split('\n'))
        {
            string trimmed = line.Trim();
            if (!trimmed.StartsWith("<!-- template-meta:", StringComparison.Ordinal)) continue;

            string body = trimmed
                .Substring("<!-- template-meta:".Length)
                .TrimEnd('>', ' ', '-')
                .Trim();
            foreach (string pair in body.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                string key = pair[..eq].Trim();
                string value = pair[(eq + 1)..].Trim();
                ApplyMeta(meta, key, value);
            }
            break;
        }

        // Sample JSON: файл {name}.sample.json рядом с шаблоном.
        string samplePath = Path.Combine(_templatesRoot, $"{name}.sample.json");
        if (File.Exists(samplePath))
        {
            meta.Sample = JsonDocument.Parse(File.ReadAllText(samplePath), new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
        }

        return meta;
    }

    private static void ApplyMeta(TemplateMetadata meta, string key, string value)
    {
        switch (key)
        {
            case "title": meta.Title = value; break;
            case "description": meta.Description = value; break;
            case "complexity": meta.Complexity = value; break;
            case "defaultDuration": meta.DefaultDuration = int.Parse(value); break;
            case "minDuration": meta.MinDuration = int.Parse(value); break;
            case "maxDuration": meta.MaxDuration = int.Parse(value); break;
        }
    }

    /// <summary>Список аудиодорожек (имена файлов из wwwroot/audio).</summary>
    public IReadOnlyList<string> GetAudioTracks()
    {
        if (!Directory.Exists(_audioRoot)) return [];
        return Directory.EnumerateFiles(_audioRoot)
            .Select(Path.GetFileName)
            .Where(f => f is not null && IsAudioFile(f))
            .Select(f => f!)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsAudioFile(string fileName) =>
        fileName.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".aac", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase);

    /// <summary>Полный путь к HTML-файлу шаблона или null, если шаблон не найден.</summary>
    public string? GetTemplatePath(string templateName) =>
        _templates.TryGetValue(templateName, out TemplateMetadata? meta)
            ? Path.Combine(_templatesRoot, meta.FileName)
            : null;

    /// <summary>HTML-содержимое шаблона или null, если шаблон не найден.</summary>
    public string? GetTemplateHtml(string templateName)
    {
        string? path = GetTemplatePath(templateName);
        return path is not null && File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <summary>Полный путь к аудиофайлу или null. Защищает от path traversal.</summary>
    public string? GetAudioPath(string? audioFileName)
    {
        if (string.IsNullOrWhiteSpace(audioFileName)) return null;
        if (audioFileName.Contains("..") || Path.IsPathRooted(audioFileName)) return null;

        string path = Path.Combine(_audioRoot, audioFileName);
        return File.Exists(path) ? path : null;
    }

    public bool TemplateExists(string templateName) => _templates.ContainsKey(templateName);

    /// <summary>Собирает ответ GET /api/templates.</summary>
    public TemplatesListResponse GetTemplatesList()
    {
        List<string> audio = GetAudioTracks().ToList();
        List<TemplateInfo> list = _templates.Values
            .OrderBy(t => t.Complexity, StringComparer.Ordinal)
            .ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase)
            .Select(meta => MapInfo(meta, audio))
            .ToList();

        return new TemplatesListResponse { Count = list.Count, Templates = list };
    }

    private static TemplateInfo MapInfo(TemplateMetadata meta, List<string> audio) => new()
    {
        Name = Path.GetFileNameWithoutExtension(meta.FileName),
        Title = meta.Title,
        Description = meta.Description,
        Complexity = meta.Complexity,
        DefaultDurationSeconds = meta.DefaultDuration,
        MinDurationSeconds = meta.MinDuration,
        MaxDurationSeconds = meta.MaxDuration,
        AudioTracks = audio,
        SampleData = meta.Sample is not null
            ? meta.Sample.RootElement.Deserialize<object>() ?? new()
            : new()
    };

    /// <summary>Валидирует параметры запроса; возвращает текст ошибки или null.</summary>
    public string? ValidateRequest(string templateName, int? durationSeconds, out TemplateMetadata? meta)
    {
        meta = null;
        if (!_templates.TryGetValue(templateName, out TemplateMetadata? found))
            return $"Шаблон '{templateName}' не найден. Доступные шаблоны: {string.Join(", ", _templates.Keys)}.";

        meta = found;
        if (durationSeconds is int duration)
        {
            if (duration < found.MinDuration || duration > found.MaxDuration)
                return $"durationSeconds должен быть в диапазоне {found.MinDuration}–{found.MaxDuration} для шаблона '{templateName}'.";
        }

        return null;
    }

    /// <summary>Длительность по умолчанию для шаблона.</summary>
    public int GetDefaultDuration(string templateName) =>
        _templates.TryGetValue(templateName, out TemplateMetadata? meta) ? meta.DefaultDuration : 10;

    // ==================== CRUD ====================

    /// <summary>Детали шаблона (метаданные + HTML) или null, если не найден.</summary>
    public TemplateDetailsResponse? GetTemplateDetails(string templateName)
    {
        if (!_templates.TryGetValue(templateName, out TemplateMetadata? meta)) return null;

        var info = MapInfo(meta, GetAudioTracks().ToList());
        return new TemplateDetailsResponse
        {
            Name = info.Name,
            Title = info.Title,
            Description = info.Description,
            Complexity = info.Complexity,
            DefaultDurationSeconds = info.DefaultDurationSeconds,
            MinDurationSeconds = info.MinDurationSeconds,
            MaxDurationSeconds = info.MaxDurationSeconds,
            AudioTracks = info.AudioTracks,
            SampleData = info.SampleData,
            Html = File.ReadAllText(Path.Combine(_templatesRoot, meta.FileName))
        };
    }

    /// <summary>Создаёт шаблон в хранилище и регистрирует в каталоге.</summary>
    public async Task<TemplateCrudResult> CreateTemplateAsync(TemplateUpsertRequest request, CancellationToken ct = default)
    {
        string? error = ValidateUpsert(request, requireName: true);
        if (error is not null) return new TemplateCrudResult(TemplateCrudStatus.ValidationError, error);

        string name = request.Name!;
        await _writeGate.WaitAsync(ct);
        try
        {
            if (_templates.ContainsKey(name))
                return new TemplateCrudResult(TemplateCrudStatus.Conflict, $"Шаблон '{name}' уже существует. Используйте PUT для обновления.");

            await PersistAsync(name, request, ct);
            _logger.LogInformation("Шаблон {Template} создан через API (хранилище: {Store})", name, _store.GetType().Name);
            return TemplateCrudResult.Ok;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>Обновляет существующий шаблон (имя берётся из маршрута).</summary>
    public async Task<TemplateCrudResult> UpdateTemplateAsync(string templateName, TemplateUpsertRequest request, CancellationToken ct = default)
    {
        string? error = ValidateUpsert(request, requireName: false);
        if (error is not null) return new TemplateCrudResult(TemplateCrudStatus.ValidationError, error);

        await _writeGate.WaitAsync(ct);
        try
        {
            if (!_templates.TryGetValue(templateName, out TemplateMetadata? existing))
                return new TemplateCrudResult(TemplateCrudStatus.NotFound, $"Шаблон '{templateName}' не найден.");

            string name = Path.GetFileNameWithoutExtension(existing.FileName);
            await PersistAsync(name, request, ct);
            existing.Sample?.Dispose();
            _logger.LogInformation("Шаблон {Template} обновлён через API (хранилище: {Store})", templateName, _store.GetType().Name);
            return TemplateCrudResult.Ok;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>Удаляет шаблон из хранилища, локального кэша и каталога.</summary>
    public async Task<TemplateCrudResult> DeleteTemplateAsync(string templateName, CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            if (!_templates.TryGetValue(templateName, out TemplateMetadata? meta))
                return new TemplateCrudResult(TemplateCrudStatus.NotFound, $"Шаблон '{templateName}' не найден.");

            string name = Path.GetFileNameWithoutExtension(meta.FileName);
            await _store.DeleteAsync(name, ct);
            if (_store.LocalRoot is null)
            {
                string htmlPath = Path.Combine(_templatesRoot, meta.FileName);
                string samplePath = Path.Combine(_templatesRoot, $"{name}.sample.json");
                if (File.Exists(htmlPath)) File.Delete(htmlPath);
                if (File.Exists(samplePath)) File.Delete(samplePath);
            }

            meta.Sample?.Dispose();
            _templates.TryRemove(templateName, out _);
            _logger.LogInformation("Шаблон {Template} удалён через API (хранилище: {Store})", templateName, _store.GetType().Name);
            return TemplateCrudResult.Ok;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>Сохраняет документ в хранилище и обновляет локальные файлы для рендеринга.</summary>
    private async Task PersistAsync(string name, TemplateUpsertRequest request, CancellationToken ct)
    {
        string html = BuildHtmlWithMeta(request);
        string sampleJson = request.SampleData.HasValue
            ? JsonSerializer.Serialize(request.SampleData.Value, new JsonSerializerOptions { WriteIndented = true })
            : "{}";

        await _store.SaveAsync(new TemplateDocument(name, html, sampleJson), ct);

        // Disk-хранилище уже записало файлы; для Postgres материализуем кэш.
        if (_store.LocalRoot is null)
        {
            WriteLocalFiles(name, html, sampleJson);
        }
        _templates[name] = ParseMetadata(Path.Combine(_templatesRoot, $"{name}.html"), name);
    }

    private static string BuildHtmlWithMeta(TemplateUpsertRequest request)
    {
        string metaLine = $"<!-- template-meta: title={request.Title}; description={request.Description}; complexity={request.Complexity.ToLowerInvariant()}; defaultDuration={request.DefaultDurationSeconds}; minDuration={request.MinDurationSeconds}; maxDuration={request.MaxDurationSeconds} -->";

        // Убираем старые строки template-meta, если они были в переданном HTML.
        string htmlBody = string.Join('\n', request.Html
            .Split('\n')
            .Where(line => !line.TrimStart().StartsWith("<!-- template-meta:", StringComparison.Ordinal)));
        return metaLine + "\n" + htmlBody;
    }

    /// <summary>Пишет html + sample.json в локальный каталог атомарно (через временные файлы).</summary>
    private void WriteLocalFiles(string name, string html, string sampleJson)
    {
        Directory.CreateDirectory(_templatesRoot);
        string htmlPath = Path.Combine(_templatesRoot, $"{name}.html");
        string samplePath = Path.Combine(_templatesRoot, $"{name}.sample.json");
        string htmlTmp = htmlPath + ".tmp";
        string sampleTmp = samplePath + ".tmp";

        File.WriteAllText(htmlTmp, html);
        File.WriteAllText(sampleTmp, sampleJson);
        File.Move(htmlTmp, htmlPath, overwrite: true);
        File.Move(sampleTmp, samplePath, overwrite: true);
    }

    private static string? ValidateUpsert(TemplateUpsertRequest request, bool requireName)
    {
        if (requireName)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
                return "Поле 'name' обязательно.";
            if (!TemplateNameRegex.IsMatch(request.Name))
                return "Имя шаблона: строчные латинские буквы, цифры, '_' и '-' (до 64 символов), например 'my_template'.";
        }

        if (string.IsNullOrWhiteSpace(request.Title))
            return "Поле 'title' обязательно.";
        if (request.Title.Length > 200)
            return "Поле 'title' длиннее 200 символов.";
        if (request.Description.Length > 500)
            return "Поле 'description' длиннее 500 символов.";
        if (ContainsMetaBreakingChars(request.Title) || ContainsMetaBreakingChars(request.Description))
            return "Поля 'title' и 'description' не должны содержать ';', переводы строк и '-->' (ограничение формата template-meta).";

        if (!AllowedComplexities.Contains(request.Complexity.ToLowerInvariant()))
            return "Поле 'complexity': допустимы simple, medium, advanced.";

        if (request.MinDurationSeconds < 1 || request.MaxDurationSeconds > MaxDurationSeconds
            || request.MinDurationSeconds > request.DefaultDurationSeconds
            || request.DefaultDurationSeconds > request.MaxDurationSeconds)
            return $"Длительности должны удовлетворять 1 <= minDurationSeconds <= defaultDurationSeconds <= maxDurationSeconds <= {MaxDurationSeconds}.";

        if (string.IsNullOrWhiteSpace(request.Html))
            return "Поле 'html' обязательно (самодостаточный HTML 1280×720 с контрактом window.initTemplate(data)).";
        if (request.Html.Length > MaxHtmlLength)
            return $"Поле 'html' длиннее {MaxHtmlLength} символов.";

        return null;
    }

    private static bool ContainsMetaBreakingChars(string value) =>
        value.Contains(';') || value.Contains('\n') || value.Contains('\r') || value.Contains("-->");

    /// <summary>Пишет html + sample.json атомарно (через временные файлы).</summary>
    private void WriteTemplateFiles(string name, TemplateUpsertRequest request)
    {
        Directory.CreateDirectory(_templatesRoot);

        string metaLine = $"<!-- template-meta: title={request.Title}; description={request.Description}; complexity={request.Complexity.ToLowerInvariant()}; defaultDuration={request.DefaultDurationSeconds}; minDuration={request.MinDurationSeconds}; maxDuration={request.MaxDurationSeconds} -->";

        // Убираем старые строки template-meta, если они были в переданном HTML.
        string htmlBody = string.Join('\n', request.Html
            .Split('\n')
            .Where(line => !line.TrimStart().StartsWith("<!-- template-meta:", StringComparison.Ordinal)));
        string html = metaLine + "\n" + htmlBody;

        string sampleJson = request.SampleData.HasValue
            ? JsonSerializer.Serialize(request.SampleData.Value, new JsonSerializerOptions { WriteIndented = true })
            : "{}";

        string htmlPath = Path.Combine(_templatesRoot, $"{name}.html");
        string samplePath = Path.Combine(_templatesRoot, $"{name}.sample.json");
        string htmlTmp = htmlPath + ".tmp";
        string sampleTmp = samplePath + ".tmp";

        File.WriteAllText(htmlTmp, html);
        File.WriteAllText(sampleTmp, sampleJson);
        File.Move(htmlTmp, htmlPath, overwrite: true);
        File.Move(sampleTmp, samplePath, overwrite: true);
    }
}
