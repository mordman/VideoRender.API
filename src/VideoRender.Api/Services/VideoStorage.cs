using Microsoft.Extensions.Options;
using Minio;
using Minio.DataModel.Args;

namespace VideoRender.Api.Services;

/// <summary>
/// Настройки S3-хранилища (секция Minio в appsettings.json).
/// </summary>
public class MinioOptions
{
    public const string SectionName = "Minio";

    /// <summary>Endpoint MinIO, например localhost:9000.</summary>
    public string Endpoint { get; set; } = "localhost:9000";

    public string AccessKey { get; set; } = "minioadmin";

    public string SecretKey { get; set; } = "minioadmin";

    /// <summary>true, если endpoint использует HTTPS.</summary>
    public bool Secure { get; set; }

    /// <summary>Бакет для готовых видео (создаётся при старте, если отсутствует).</summary>
    public string Bucket { get; set; } = "rendered-videos";

    /// <summary>Сколько минут действует Presigned URL.</summary>
    public int PresignExpiryMinutes { get; set; } = 60;

    /// <summary>Базовый URL для публичных ссылок (nginx/proxy), по умолчанию http://endpoint/bucket/key.</summary>
    public string? PublicBaseUrl { get; set; }
}

/// <summary>
/// Загрузка готовых .mp4 в MinIO (S3) и генерация ссылок.
/// </summary>
public class VideoStorage
{
    private readonly MinioOptions _options;
    private readonly IMinioClient _client;
    private readonly ILogger<VideoStorage> _logger;
    private readonly SemaphoreSlim _bucketCheckLock = new(1, 1);
    private bool _bucketVerified;

    public VideoStorage(IOptions<MinioOptions> options, ILogger<VideoStorage> logger)
    {
        _options = options.Value;
        _logger = logger;

        _client = new MinioClient()
            .WithEndpoint(_options.Endpoint)
            .WithCredentials(_options.AccessKey, _options.SecretKey)
            .WithSSL(_options.Secure)
            .Build();
    }

    /// <summary>
    /// Загружает .mp4 в бакет. Ключ: videos/{yyyy-MM-dd}/{jobId}.mp4.
    /// Возвращает object key.
    /// </summary>
    public async Task<string> UploadVideoAsync(string mp4Path, string jobId, CancellationToken cancellationToken)
    {
        await EnsureBucketExistsAsync(cancellationToken);

        string objectName = $"videos/{DateTime.UtcNow:yyyy-MM-dd}/{jobId}.mp4";
        string contentType = "video/mp4";

        var putArgs = new PutObjectArgs()
            .WithBucket(_options.Bucket)
            .WithObject(objectName)
            .WithFileName(mp4Path)
            .WithContentType(contentType);

        await _client.PutObjectAsync(putArgs, cancellationToken);
        _logger.LogInformation("[{JobId}] Видео загружено в MinIO: {Bucket}/{Object}", jobId, _options.Bucket, objectName);

        return objectName;
    }

    /// <summary>
    /// Presigned GET-ссылка на объект (действует PresignExpiryMinutes).
    /// </summary>
    public async Task<string> GetPresignedUrlAsync(string objectKey, CancellationToken cancellationToken)
    {
        var presignArgs = new PresignedGetObjectArgs()
            .WithBucket(_options.Bucket)
            .WithObject(objectKey)
            .WithExpiry(Math.Max(60, _options.PresignExpiryMinutes * 60));

        return await _client.PresignedGetObjectAsync(presignArgs);
    }

    /// <summary>
    /// Публичная ссылка (если бакет открыт для анонимного чтения) или presigned,
    /// когда PublicBaseUrl не задан.
    /// </summary>
    public async Task<string> GetVideoUrlAsync(string objectKey, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(_options.PublicBaseUrl))
        {
            string baseUrl = _options.PublicBaseUrl.TrimEnd('/');
            return $"{baseUrl}/{_options.Bucket}/{objectKey}";
        }
        return await GetPresignedUrlAsync(objectKey, cancellationToken);
    }

    private async Task EnsureBucketExistsAsync(CancellationToken cancellationToken)
    {
        if (_bucketVerified) return;

        await _bucketCheckLock.WaitAsync(cancellationToken);
        try
        {
            if (_bucketVerified) return;

            bool exists = await _client.BucketExistsAsync(
                new BucketExistsArgs().WithBucket(_options.Bucket), cancellationToken);

            if (!exists)
            {
                _logger.LogInformation("Создание бакета {Bucket} в MinIO", _options.Bucket);
                await _client.MakeBucketAsync(
                    new MakeBucketArgs().WithBucket(_options.Bucket), cancellationToken);

                // Публичная read-политика, чтобы ссылки работали без подписи.
                string policy = $$"""
                {
                  "Version": "2012-10-17",
                  "Statement": [
                    {
                      "Effect": "Allow",
                      "Principal": { "AWS": ["*"] },
                      "Action": ["s3:GetObject"],
                      "Resource": ["arn:aws:s3:::{{_options.Bucket}}/*"]
                    }
                  ]
                }
                """;
                await _client.SetPolicyAsync(
                    new SetPolicyArgs().WithBucket(_options.Bucket).WithPolicy(policy), cancellationToken);
            }

            _bucketVerified = true;
        }
        finally
        {
            _bucketCheckLock.Release();
        }
    }
}
