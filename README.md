# AITrans

AITrans е AI-базирано приложение за превод, изградено с [Avalonia UI](https://avaloniaui.net/). Поддържа превод на Markdown документи, SRT субтитри, импорт на e-книги (EPUB/FB2), flashcards за учене на думи и AI чат — всичко през избран от теб AI доставчик или DeepL.

## Съдържание

- [Функционалности](#функционалности)
- [Поддържани платформи](#поддържани-платформи)
- [Структура на проекта](#структура-на-проекта)
- [Изисквания](#изисквания)
- [Стартиране](#стартиране)
  - [Desktop (Windows/macOS/Linux)](#desktop-windowsmacoslinux)
  - [Инсталиране под Linux](#инсталиране-под-linux)
  - [Browser (WebAssembly)](#browser-webassembly)
  - [Android](#android)
  - [iOS](#ios)
- [Настройка на AI доставчици](#настройка-на-ai-доставчици)
- [Известни ограничения по платформи](#известни-ограничения-по-платформи)

## Функционалности

- **Markdown** — отваряне/редактиране на `.md` файлове, превод по параграфи или на цял документ, YAML front matter редактор, search & replace, кеширане на превода.
- **Preview** — страниран преглед на преведен Markdown с вграден AI чат асистент (обобщаване, обяснение, превод на избран текст), text-to-speech четене.
- **Subtitles** — импорт/превод/експорт на `.srt` файлове, ред по ред или на партиди.
- **Flashcards & Memory** — карти за учене на думи (дума / превод / употреба), AI генериране на съдържание, игра на запомняне, TTS произношение.
- **AI Chat** — свободен чат с избрания AI модел, с поддръжка на Markdown рендиране на отговорите.
- **Import на е-книги** — EPUB/FB2 → Markdown, с извличане на изображения; експорт обратно в EPUB.
- **Text-to-Speech** — през Microsoft Cognitive Services Speech SDK (Desktop/Android; не е наличен в Browser build).

## Поддържани платформи

| Платформа | Проект | Статус |
|---|---|---|
| Desktop (Windows/macOS/Linux) | `AITrans.Desktop` | Пълна функционалност |
| Browser (WebAssembly) | `AITrans.Browser` | Работи; виж [ограниченията](#известни-ограничения-по-платформи) |
| Android | `AITrans.Android` | Компилира се в APK; виж [ограниченията](#известни-ограничения-по-платформи) |
| iOS | `AITrans.iOS` | Скеле от Avalonia темплейта, не е тествано |

## Структура на проекта

```
AITrans.sln
├── AITrans/            # Споделена логика, ViewModels, Views, Services (общо за всички платформи)
├── AITrans.Desktop/     # Desktop entry point (Windows/macOS/Linux)
├── AITrans.Browser/     # WebAssembly entry point
├── AITrans.Android/     # Android entry point
├── AITrans.iOS/         # iOS entry point (нетествано)
└── Directory.Packages.props  # Централизирано управление на NuGet версии
```

## Изисквания

- [.NET SDK 10.0+](https://dotnet.microsoft.com/download)
- За **Browser**: workloads `wasm-tools`
  ```powershell
  dotnet workload install wasm-tools
  ```
- За **Android**: workload `android`, JDK 17+, Android SDK (platform-tools, platform 35/36, build-tools)
  ```powershell
  dotnet workload install android
  ```
- За **iOS**: Xcode на macOS (нетествано в този репозиторий)

## Стартиране

### Desktop (Windows/macOS/Linux)

```powershell
dotnet run --project AITrans.Desktop
```

### Инсталиране под Linux

`AITrans.Desktop/install-linux.sh` инсталира приложението за текущия потребител (без root) и със същата команда го обновява след промени в кода:

```bash
./AITrans.Desktop/install-linux.sh                 # инсталира или обновява
./AITrans.Desktop/install-linux.sh --no-desktop    # без икона на работния плот
./AITrans.Desktop/install-linux.sh --uninstall     # премахва приложението, иконата и менюто
```

Скриптът:

- публикува **self-contained** Release билд в `~/.local/share/AITrans` (~150 MB). .NET е вътре, затова
  приложението тръгва и от менюто, където `DOTNET_ROOT` от `~/.bashrc` не се вижда. Друга папка се задава с
  `AITRANS_INSTALL_DIR=/път ./AITrans.Desktop/install-linux.sh`;
- компилира в `AITrans.new` и чак накрая сменя старата папка с нея: при грешка в компилацията старата версия
  остава, а файлове, които новата версия вече не ползва, не се натрупват;
- спира с грешка, ако AITrans е пуснат. Затворете го и пуснете скрипта отново;
- слага икона (нужен е ImageMagick), запис в менюто (**Office → AITrans**) и икона на работния плот.

Настройките и кешът са в `~/.config/AITrans` и не се трият нито при обновяване, нито при `--uninstall`.
Скриптът работи на x86_64 и aarch64. Тестван е на Fedora 45 с KDE. Първия път KDE може да попита дали
имате доверие на иконата на работния плот: изберете „Пускане“.

### Browser (WebAssembly)

```powershell
dotnet run --project AITrans.Browser
```

Отваря локален dev сървър (URL-ът се извежда в конзолата, напр. `http://127.0.0.1:xxxxx/`).

> За production build с линкнати нативни библиотеки (SkiaSharp, HarfBuzzSharp, SQLite) `AITrans.Browser.csproj` вече има `<WasmBuildNative>true</WasmBuildNative>` — изисква инсталирания `wasm-tools` workload.

### Android

```powershell
dotnet build AITrans.Android -c Debug -p:AndroidSdkDirectory="<път до Android SDK>" -p:JavaSdkDirectory="<път до JDK>"
```

Генерираният APK е в `AITrans.Android/bin/Debug/net10.0-android/*-Signed.apk`. За инсталиране на свързано устройство:

```powershell
adb install -r AITrans.Android/bin/Debug/net10.0-android/com.CompanyName.AITrans-Signed.apk
```

### iOS

Изисква Xcode и macOS машина — не е тествано в тази среда.

## Настройка на AI доставчици

Настройките (API ключове, избран модел, тема и др.) се задават от таб **Settings** в приложението и се пазят локално (DPAPI-криптирани на Windows). Поддържани доставчици за превод/чат:

- OpenAI
- GitHub Copilot
- OpenRouter
- Google Gemini
- DeepSeek
- Groq
- Ollama / LM Studio (локален модел)
- Qwen
- DeepL (с API ключ — отделен избор за превод на Markdown/Subtitles)
- DeepLX (без ключ — чрез локален DeepLX сървър, напр. `docker run -itd -p 1188:1188 ghcr.io/owo-network/deeplx:latest`; endpoint-ът се задава в Settings)
- Azure AI Translator
- Google Translate (без ключ — неофициален безплатен уеб endpoint)

## Известни ограничения по платформи

- **Linux, локален TTS:** гласовете идват от [Piper](https://github.com/OHF-Voice/piper1-gpl) (вж. по-долу) и от Speech Dispatcher (всички инсталирани модули, напр. espeak-ng и
  [BGMTTS](https://huggingface.co/monydochev/bgmtts) за български чрез неговия `linux/install.sh`). Ако
  Speech Dispatcher липсва, се ползва директно `espeak-ng`. При Speech Dispatcher паузата спира в края на текущото изречение.
- **Piper TTS (Linux):** открива се автоматично, без настройка. Програмата се търси като `piper-tts` в `PATH`, после в
  `~/.local/share/piper*/bin/piper` (Python среда), накрая като `piper` в `PATH`. Гласовете (`*.onnx` заедно с `*.onnx.json`)
  се търсят в `~/.local/share/piper`, `~/.local/share/piper-voices` и `/usr/share/piper-voices`, включително в подпапки.
  Нов глас се сваля с Python-а от средата на Piper, след което в Settings се натиска **Refresh voices**:

  ```bash
  <среда на piper>/bin/python -m piper_tts.download_voices en_US-lessac-medium ru_RU-irina-medium \
    --download-dir ~/.local/share/piper/models
  ```

  „(Auto)“ предпочита Piper пред espeak-ng. За звука е нужна една от програмите `paplay`, `pw-play`, `aplay` или `ffplay`.
- **Linux, WYSIWYG редактор:** не е наличен. Linux частта на пакета WebView.Avalonia работи само с Blazor
  (не изпълнява JavaScript и не предава съобщения от страницата), а при опит редакторът замръзваше.
  Preview под Linux се отваря в режим Rendered и има редактор за суров Markdown.

- **Text-to-Speech** (Microsoft Cognitive Services Speech SDK) няма native билд за `browser-wasm` — четенето на глас не работи в Browser версията.
- **Отваряне/запис на файлове** в Browser (и частично Android с `content://` URI-та) минава през stream-based `IStorageFile` API вместо директни пътеки — работи за Markdown/Subtitles/Preview, но **EPUB/FB2 import-export и Flashcard CSV все още разчитат на директни файлови пътеки** и не са напълно пренесени.
- Диалозите **История на файлове**, **История на кеш**, **YAML заглавие** и **Редактор на всички карти** използват отделен `Window`, който не се поддържа на Browser/Android (single-view платформи) — на тези платформи показват съобщение "не е налично на тази платформа" вместо да се отварят.
- Следването на относителни Markdown линкове (`[текст](друг.md)`) и "Go Back" историята в Preview разчитат на истинска файлова система — работят на Desktop, деградират грациозно (без срив) на Browser/Android.
