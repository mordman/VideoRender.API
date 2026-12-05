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
