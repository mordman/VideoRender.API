# ============================================================
# VideoRender.API — образ для запуска в docker-compose
# ============================================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Копируем csproj и восстанавливаем пакеты отдельным слоем (кэш).
COPY ["src/VideoRender.Api/VideoRender.Api.csproj", "src/VideoRender.Api/"]
RUN dotnet restore "src/VideoRender.Api/VideoRender.Api.csproj"

# Копируем исходники и собираем.
COPY ["src/VideoRender.Api/", "src/VideoRender.Api/"]
RUN dotnet publish "src/VideoRender.Api/VideoRender.Api.csproj" \
    -c Release -o /app/publish \
    /p:UseAppHost=false

# ------------------------------------------------------------
# Runtime: ASP.NET 10 + ffmpeg + шрифты + Playwright Chromium
# ------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:5000
ENV DOTNET_EnableDiagnostics=0

# ffmpeg, шрифты (кириллица), утилиты и зависимости Chromium.
RUN apt-get update && apt-get install -y --no-install-recommends \
        ffmpeg \
        fonts-liberation \
        fonts-noto-color-emoji \
        fonts-noto-core \
        fonts-noto-cjk \
        fontconfig \
        ca-certificates \
        curl \
        tini \
        libatomic1 \
        libnss3 \
        libnspr4 \
        libatk1.0-0t64 \
        libatk-bridge2.0-0t64 \
        libcups2t64 \
        libdrm2 \
        libxkbcommon0 \
        libxcomposite1 \
        libxdamage1 \
        libxfixes3 \
        libxrandr2 \
        libgbm1 \
        libpango-1.0-0 \
        libcairo2 \
        libasound2t64 \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .

# Chromium ставим драйвером из publish-выхода (в runtime-образе нет SDK,
# поэтому dotnet tool install недоступен): dotnet exec + runtimeconfig приложения.
ENV PLAYWRIGHT_BROWSERS_PATH=/opt/ms-playwright
RUN dotnet exec --runtimeconfig /app/VideoRender.Api.runtimeconfig.json \
        --depsfile /app/VideoRender.Api.deps.json \
        /app/Microsoft.Playwright.dll install chromium --with-deps \
    && rm -rf /var/lib/apt/lists/*

# Тестовые аудиодорожки: генерируем ffmpeg'ом прямо в образ,
# чтобы звук работал сразу, без внешних файлов.
RUN mkdir -p /app/wwwroot/audio \
    && ffmpeg -y -f lavfi -i "sine=frequency=440:duration=30" \
         -af "volume=0.25,afade=t=in:st=0:d=1,afade=t=out:st=28:d=2" \
         -ar 44100 "/app/wwwroot/audio/ambient_sine_440.mp3" \
    && ffmpeg -y -f lavfi -i "sine=frequency=523.25:duration=30" \
         -af "volume=0.22,tremolo=f=0.5:d=0.6,afade=t=in:st=0:d=1,afade=t=out:st=28:d=2" \
         -ar 44100 "/app/wwwroot/audio/ambient_tremolo_523.mp3" \
    && ffmpeg -y -f lavfi -i "aevalsrc=0.2*sin(2*PI*(220+0.5*t)*t):d=30" \
         -af "volume=0.35,afade=t=in:st=0:d=1,afade=t=out:st=27:d=3" \
         -ar 44100 "/app/wwwroot/audio/chime_slide_220.mp3"

EXPOSE 5000

# tini — корректная передача сигналов дочерним процессам (ffmpeg, chromium).
ENTRYPOINT ["/usr/bin/tini", "--"]
CMD ["dotnet", "VideoRender.Api.dll"]
