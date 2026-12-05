using Npgsql;

namespace VideoRender.Api.Services;

/// <summary>
/// Настройки хранения шаблонов (секция Templates в appsettings.json).
/// Provider: Disk (файлы wwwroot/templates) или Postgres (таблица templates).
/// </summary>
public class TemplateStorageOptions
{
    public const string SectionName = "Templates";

    /// <summary>Disk (по умолчанию) или Postgres.</summary>
    public string Provider { get; set; } = "Disk";

    /// <summary>Строка подключения PostgreSQL (или ConnectionStrings:Templates).</summary>
    public string? ConnectionString { get; set; }

    /// <summary>Каталог локального кэша шаблонов для Postgres-хранилища (относительно ContentRoot).</summary>
    public string CacheDirectory { get; set; } = "templates-cache";
}

/// <summary>Документ шаблона: имя + HTML (со строкой template-meta) + sample JSON.</summary>
public record TemplateDocument(string Name, string Html, string SampleJson);

/// <summary>
/// Бэкенд персистентности шаблонов. LocalRoot != null означает, что хранилище
/// само работает с локальными файлами (Disk); иначе провайдер материализует
/// документы в кэш-каталог для рендеринга Playwright.
/// </summary>
public interface ITemplateStore
{
    string? LocalRoot { get; }
    Task InitializeAsync(CancellationToken ct = default);
    Task<IReadOnlyList<TemplateDocument>> LoadAllAsync(CancellationToken ct = default);
    Task SaveAsync(TemplateDocument document, CancellationToken ct = default);
    Task<bool> DeleteAsync(string name, CancellationToken ct = default);
}

/// <summary>Файловое хранилище: {root}/{name}.html + {name}.sample.json.</summary>
public class DiskTemplateStore : ITemplateStore
{
    public string? LocalRoot { get; }

    public DiskTemplateStore(string root)
    {
        LocalRoot = root;
    }

    public Task InitializeAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(LocalRoot!);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<TemplateDocument>> LoadAllAsync(CancellationToken ct = default)
    {
        var documents = new List<TemplateDocument>();
        foreach (string htmlPath in Directory.EnumerateFiles(LocalRoot!, "*.html"))
        {
            string name = Path.GetFileNameWithoutExtension(htmlPath);
            string samplePath = Path.Combine(LocalRoot!, $"{name}.sample.json");
            documents.Add(new TemplateDocument(
                name,
                File.ReadAllText(htmlPath),
                File.Exists(samplePath) ? File.ReadAllText(samplePath) : "{}"));
        }
        return Task.FromResult<IReadOnlyList<TemplateDocument>>(documents);
    }

    public Task SaveAsync(TemplateDocument document, CancellationToken ct = default)
    {
        Directory.CreateDirectory(LocalRoot!);
        string htmlPath = Path.Combine(LocalRoot!, $"{document.Name}.html");
        string samplePath = Path.Combine(LocalRoot!, $"{document.Name}.sample.json");
        AtomicWrite(htmlPath, document.Html);
        AtomicWrite(samplePath, document.SampleJson);
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(string name, CancellationToken ct = default)
    {
        string htmlPath = Path.Combine(LocalRoot!, $"{name}.html");
        string samplePath = Path.Combine(LocalRoot!, $"{name}.sample.json");
        bool existed = File.Exists(htmlPath);
        if (existed) File.Delete(htmlPath);
        if (File.Exists(samplePath)) File.Delete(samplePath);
        return Task.FromResult(existed);
    }

    private static void AtomicWrite(string path, string content)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>
/// PostgreSQL-хранилище: таблица templates(name, html, sample_json, updated_at).
/// Таблица создаётся автоматически при старте.
/// </summary>
public class PostgresTemplateStore : ITemplateStore
{
    private readonly string _connectionString;

    public PostgresTemplateStore(string connectionString)
    {
        _connectionString = connectionString;
    }

    public string? LocalRoot => null;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        // БД может ещё подниматься (docker-compose) — несколько попыток подключения.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await using var connection = new NpgsqlConnection(_connectionString);
                await connection.OpenAsync(ct);
                await using var command = new NpgsqlCommand(
                    """
                    CREATE TABLE IF NOT EXISTS templates (
                        name        TEXT PRIMARY KEY,
                        html        TEXT NOT NULL,
                        sample_json TEXT NOT NULL DEFAULT '{}',
                        updated_at  TIMESTAMPTZ NOT NULL DEFAULT now()
                    )
                    """, connection);
                await command.ExecuteNonQueryAsync(ct);
                return;
            }
            catch (NpgsqlException) when (attempt < 5 && !ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
    }

    public async Task<IReadOnlyList<TemplateDocument>> LoadAllAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(
            "SELECT name, html, sample_json FROM templates ORDER BY name", connection);
        await using var reader = await command.ExecuteReaderAsync(ct);

        var documents = new List<TemplateDocument>();
        while (await reader.ReadAsync(ct))
        {
            documents.Add(new TemplateDocument(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }
        return documents;
    }

    public async Task SaveAsync(TemplateDocument document, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO templates (name, html, sample_json, updated_at)
            VALUES (@name, @html, @sample, now())
            ON CONFLICT (name) DO UPDATE
            SET html = EXCLUDED.html, sample_json = EXCLUDED.sample_json, updated_at = now()
            """, connection);
        command.Parameters.AddWithValue("name", document.Name);
        command.Parameters.AddWithValue("html", document.Html);
        command.Parameters.AddWithValue("sample", document.SampleJson);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool> DeleteAsync(string name, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(
            "DELETE FROM templates WHERE name = @name", connection);
        command.Parameters.AddWithValue("name", name);
        return await command.ExecuteNonQueryAsync(ct) > 0;
    }
}