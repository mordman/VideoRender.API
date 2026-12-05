# Сгенерированные тестовые аудиофайлы

Аудиодорожки (`ambient_sine_440.mp3`, `ambient_tremolo_523.mp3`, `chime_slide_220.mp3`)
генерируются **автоматически при сборке Docker-образа** через `ffmpeg` (см. `deploy/Dockerfile`).
Коммитить бинарные аудиофайлы в репозиторий не нужно — при локальном запуске без Docker
сгенерируйте их вручную:

```bash
mkdir -p src/VideoRender.Api/wwwroot/audio
ffmpeg -y -f lavfi -i "sine=frequency=440:duration=30" \
  -af "volume=0.25,afade=t=in:st=0:d=1,afade=t=out:st=28:d=2" \
  -ar 44100 src/VideoRender.Api/wwwroot/audio/ambient_sine_440.mp3
ffmpeg -y -f lavfi -i "sine=frequency=523.25:duration=30" \
  -af "volume=0.22,tremolo=f=0.5:d=0.6,afade=t=in:st=0:d=1,afade=t=out:st=28:d=2" \
  -ar 44100 src/VideoRender.Api/wwwroot/audio/ambient_tremolo_523.mp3
ffmpeg -y -f lavfi -i "aevalsrc=0.2*sin(2*PI*(220+0.5*t)*t):d=30" \
  -af "volume=0.35,afade=t=in:st=0:d=1,afade=t=out:st=27:d=3" \
  -ar 44100 src/VideoRender.Api/wwwroot/audio/chime_slide_220.mp3
```
