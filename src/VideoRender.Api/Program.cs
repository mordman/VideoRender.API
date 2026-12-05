using System.Threading.RateLimiting;
using VideoRender.Api.Contracts;
using VideoRender.Api.Hubs;
using VideoRender.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// ----- Конфигурация -----
builder.Services.Configure<RenderOptions>(builder.Configuration.GetSection(RenderOptions.SectionName));
builder.Services.Configure<FfmpegEncoderOptions>(builder.Configuration.GetSection("Ffmpeg"));
builder.Services.Configure<MinioOptions>(builder.Configuration.GetSection(MinioOptions.SectionName));

// ----- MVC / Swagger -----
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title = "VideoRender.API",
        Version = "v1",
        Description = "Генерация MP4-видео из HTML+CSS+JS шаблонов: Playwright рендеринг, FFmpeg кодирование, MinIO хранение, SignalR прогресс и Webhooks."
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
    app.UseSwagger();
    app.UseSwaggerUI();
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
