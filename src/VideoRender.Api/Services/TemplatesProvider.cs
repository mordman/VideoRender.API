using System.Text.Json;
using VideoRender.Api.Contracts;

namespace VideoRender.Api.Services;

/// <summary>
/// Каталог шаблонов: читает *.html из wwwroot/templates, парсит сопутствующие
/// *.sample.json и аудиофайлы из wwwroot/audio. Регистрируется как singleton.
/// </summary>
public class TemplatesProvider
{
    private const string TemplatesFolder = "templates";
    private const string AudioFolder = "audio";

    private readonly ILogger<TemplatesProvider> _logger;
    private readonly string _templatesRoot;
    private readonly string _audioRoot;
    private readonly Dictionary<string, TemplateMetadata> _templates = new(StringComparer.OrdinalIgnoreCase);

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

    public TemplatesProvider(IWebHostEnvironment env, ILogger<TemplatesProvider> logger)
    {
        _logger = logger;
        _templatesRoot = Path.Combine(env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot"), TemplatesFolder);
        _audioRoot = Path.Combine(env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot"), AudioFolder);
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
            .Select(meta => new TemplateInfo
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
                    ? meta.Sample.RootElement.Deserialize<object>()
                    : new()
            })
            .ToList();

        return new TemplatesListResponse { Count = list.Count, Templates = list };
    }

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
}
