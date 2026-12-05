using System.Text.Json;
using System.Text.Json.Serialization;

namespace VideoRender.Api.Contracts;

/// <summary>
/// Описание шаблона видео, возвращаемое эндпоинтом GET /api/templates.
/// </summary>
public class TemplateInfo
{
    /// <summary>Имя шаблона (используется в запросах /api/render/sync и /api/render/async).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Человекочитаемое название шаблона.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Описание того, что показывает шаблон.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Уровень сложности: simple / medium / advanced.</summary>
    public string Complexity { get; set; } = string.Empty;

    /// <summary>Длительность по умолчанию (секунды).</summary>
    public int DefaultDurationSeconds { get; set; }

    /// <summary>Минимально допустимая длительность (секунды).</summary>
    public int MinDurationSeconds { get; set; }

    /// <summary>Максимально допустимая длительность (секунды).</summary>
    public int MaxDurationSeconds { get; set; }

    /// <summary>Список доступных аудиодорожек (файлы из wwwroot/audio).</summary>
    public List<string> AudioTracks { get; set; } = [];

    /// <summary>Пример входного JSON для подстановки данных шаблона.</summary>
    public object SampleData { get; set; } = new();
}

/// <summary>
/// Модель ответа GET /api/templates.
/// </summary>
public class TemplatesListResponse
{
    public int Count { get; set; }
    public List<TemplateInfo> Templates { get; set; } = [];
}

/// <summary>
/// Детали шаблона (GET /api/templates/{name}): метаданные + исходный HTML.
/// </summary>
public class TemplateDetailsResponse : TemplateInfo
{
    /// <summary>Полный HTML-код шаблона (включая строку template-meta).</summary>
    [JsonPropertyName("html")]
    public string Html { get; set; } = string.Empty;
}

/// <summary>
/// Тело запроса на создание (POST /api/templates) или обновление (PUT /api/templates/{name}) шаблона.
/// HTML должен быть самодостаточным (1280×720) и реализовывать контракт window.initTemplate(data).
/// </summary>
public class TemplateUpsertRequest
{
    /// <summary>Имя шаблона (латиница в нижнем регистре, цифры, '_' и '-'); обязательно для POST, игнорируется для PUT.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    /// <summary>simple / medium / advanced.</summary>
    [JsonPropertyName("complexity")]
    public string Complexity { get; set; } = "simple";

    [JsonPropertyName("defaultDurationSeconds")]
    public int DefaultDurationSeconds { get; set; } = 10;

    [JsonPropertyName("minDurationSeconds")]
    public int MinDurationSeconds { get; set; } = 5;

    [JsonPropertyName("maxDurationSeconds")]
    public int MaxDurationSeconds { get; set; } = 30;

    /// <summary>Самодостаточный HTML шаблона (без строки template-meta — она генерируется из метаданных).</summary>
    [JsonPropertyName("html")]
    public string Html { get; set; } = string.Empty;

    /// <summary>Пример входных данных (сохраняется как {name}.sample.json).</summary>
    [JsonPropertyName("sampleData")]
    public JsonElement? SampleData { get; set; }
}

/// <summary>Результат операции CRUD над шаблоном.</summary>
public enum TemplateCrudStatus
{
    Ok,
    ValidationError,
    NotFound,
    Conflict
}

/// <summary>Результат операции CRUD: статус + текст ошибки для ProblemDetails.</summary>
public record TemplateCrudResult(TemplateCrudStatus Status, string? Error = null)
{
    public static readonly TemplateCrudResult Ok = new(TemplateCrudStatus.Ok);
}
