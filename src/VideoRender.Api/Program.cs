using System.Threading.RateLimiting;
using Scalar.AspNetCore;
using VideoRender.Api.Contracts;
using VideoRender.Api.Hubs;
using VideoRender.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// ----- Конфигурация -----
builder.Services.Configure<RenderOptions>(builder.Configuration.GetSection(RenderOptions.SectionName));
builder.Services.Configure<FfmpegEncoderOptions>(builder.Configuration.GetSection("Ffmpeg"));
builder.Services.Configure<MinioOptions>(builder.Configuration.GetSection(MinioOptions.SectionName));
builder.Services.Configure<TemplateStorageOptions>(builder.Configuration.GetSection(TemplateStorageOptions.SectionName));

// ----- Хранилище шаблонов: Disk (wwwroot/templates) или Postgres -----
string templateStorageProvider = builder.Configuration["Templates:Provider"] ?? "Disk";
if (templateStorageProvider.Equals("Postgres", StringComparison.OrdinalIgnoreCase))
{
    string connectionString = builder.Configuration["Templates:ConnectionString"]
        ?? builder.Configuration.GetConnectionString("Templates")
        ?? throw new InvalidOperationException("Templates:Provider=Postgres требует Templates:ConnectionString (или ConnectionStrings:Templates).");
    builder.Services.AddSingleton<ITemplateStore>(new PostgresTemplateStore(connectionString));
}
else
{
    builder.Services.AddSingleton<ITemplateStore>(sp =>
    {
        IWebHostEnvironment env = sp.GetRequiredService<IWebHostEnvironment>();
        string root = Path.Combine(env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot"), "templates");
        return new DiskTemplateStore(root);
    });
}

// ----- MVC / OpenAPI + Scalar -----
builder.Services.AddControllers();
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, context, cancellationToken) =>
    {
        document.Info.Title = "VideoRender.API";
        document.Info.Version = "v1";
        document.Info.Description = "Генерация MP4-видео из HTML+CSS+JS шаблонов: Playwright рендеринг, FFmpeg кодирование, MinIO хранение, SignalR прогресс и Webhooks.";
        return Task.CompletedTask;
    });
});

// ----- SignalR -----
builder.Services.AddSignalR(options =>
{
    options.MaximumReceiveMessageSize = 1 * 1024 * 1024; // 1 MB
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(60);
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
});
builder.Services.AddCors(options =>
{
    options.AddPolicy("RenderClient", policy => policy
        .WithOrigins(
            "http://localhost:5000",
            "http://localhost:5001",
            "http://127.0.0.1:5000",
            "app://video-render-client")
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials());
});

// ----- HttpClient для вебхуков (IHttpClientFactory + устойчивость) -----
builder.Services.AddHttpClient("webhooks", client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("VideoRender.API-Webhook/1.0");
});

// ----- Сервисы рендеринга -----
builder.Services.AddSingleton<TemplatesProvider>();
builder.Services.AddSingleton<HtmlVideoRenderer>();
builder.Services.AddSingleton<FfmpegEncoder>();
builder.Services.AddSingleton<VideoStorage>();
builder.Services.AddSingleton<RenderJobQueue>();
builder.Services.AddSingleton<RenderPipeline>();
builder.Services.AddSingleton<IWebhookNotifier, WebhookNotifier>();

// ----- Очередь: BackgroundService + SemaphoreSlim(2) внутри pipeline -----
builder.Services.AddHostedService<RenderWorker>();
builder.Services.AddHostedService<RenderShutdownService>();

var app = builder.Build();

// ----- Pipeline -----
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();               // /openapi/v1.json
    app.MapScalarApiReference();    // /scalar/v1
}

app.UseDefaultFiles();       // /index.html
app.UseStaticFiles();        // /templates/*.html, /audio/*
app.UseCors("RenderClient");
app.UseAuthorization();
app.MapControllers();
app.MapHub<RenderHub>("/hubs/render");

// Простая healthcheck-страница для docker-compose healthcheck.
app.MapGet("/health", () => Results.Ok(new { status = "healthy", timestampUtc = DateTime.UtcNow }));

app.Run();
