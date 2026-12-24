using System.Collections.Generic;
using System.Linq;
using AITrans.Services;

namespace AITrans.Models;

public enum AiProvider
{
    OpenAI,
    GitHubCopilot,
    OpenRouter,
    Gemini,
    DeepSeek,
    Groq,
    OllamaLmStudio,
    Qwen
}

public class AppSettings
{
    public AiProvider Provider { get; set; } = AiProvider.OpenAI;
    public AiProvider ChatProvider { get; set; } = AiProvider.OpenAI;

    public string ThemeName { get; set; } = "System";

    // Ebook import
    public string EbookWorkingFolder { get; set; } = "";

    public string OpenAiApiKey { get; set; } = "";
    // Not a pasted PAT: GitHub Copilot's token-exchange endpoint rejects personal access tokens.
    // This holds the long-lived access token obtained through the GitHub OAuth device flow
    // ("Sign in with GitHub" in Settings), which TranslationService exchanges for a short-lived
    // session token before every api.githubcopilot.com call.
    public string GitHubCopilotApiKey { get; set; } = "";
    public string OpenRouterApiKey { get; set; } = "";
    public string GeminiApiKey { get; set; } = "";
    public string DeepSeekApiKey { get; set; } = "";
    public string GroqApiKey { get; set; } = "";
    // llama.cpp / LM Studio: no API key required unless the local server enforces one
    public string OllamaLmStudioApiKey { get; set; } = "";
    public string QwenApiKey { get; set; } = "";

    public string OpenAiModel { get; set; } = "gpt-4o-mini";
    public string GitHubCopilotModel { get; set; } = "gpt-4o";
    public string OpenRouterModel { get; set; } = "google/gemini-2.0-flash-exp:free";
    public string GeminiModel { get; set; } = "gemini-3.6-flash";
    public string DeepSeekModel { get; set; } = "deepseek-chat";
    public string GroqModel { get; set; } = "llama-3.3-70b-versatile";
    public string OllamaLmStudioModel { get; set; } = "llama3";
    // Endpoint URL for llama.cpp or LM Studio (OpenAI-compatible)
    public string OllamaLmStudioEndpoint { get; set; } = "http://127.0.0.1:8080/v1/chat/completions";
    public string QwenModel { get; set; } = "qwen-plus";
    public List<string> OllamaModels { get; set; } = ["llama3"];

    // Chat (AI Assistant) — per-provider model selection
    public string ChatOpenAiModel { get; set; } = "gpt-4o-mini";
    public string ChatGitHubCopilotModel { get; set; } = "gpt-4o";
    public string ChatOpenRouterModel { get; set; } = "google/gemini-2.0-flash-exp:free";
    public string ChatGeminiModel { get; set; } = "gemini-3.6-flash";
    public string ChatDeepSeekModel { get; set; } = "deepseek-chat";
    public string ChatGroqModel { get; set; } = "llama-3.3-70b-versatile";
    public string ChatOllamaLmStudioModel { get; set; } = "llama3";
    public string ChatQwenModel { get; set; } = "qwen-plus";

    public bool OpenRouterAutoRotate { get; set; } = true;

    // claude-* / gemini-* models are not exposed by api.githubcopilot.com/models (Copilot Chat
    // UI only), so the persisted default list only carries the always-available baseline —
    // use "Fetch models" in Settings to pull whatever the account actually has access to.
    public List<string> GitHubCopilotModels { get; set; } =
    [
        "gpt-4o", "gpt-4o-mini",
    ];

    public List<string> GroqModels { get; set; } =
    [
        "llama-3.3-70b-versatile",
        "llama-3.1-8b-instant",
        "gemma2-9b-it",
        "mixtral-8x7b-32768",
    ];

    public List<string> QwenModels { get; set; } =
    [
        "qwen-plus",
        "qwen-max",
        "qwen-turbo",
        "qwen-long",
    ];

    // Refreshed by "Fetch models" in Settings.
    public List<GeminiModelInfo> GeminiModels { get; set; } = GeminiModelCatalog.Defaults;

    public List<string> OpenRouterFreeModels { get; set; } =
    [
        "google/gemini-2.0-flash-exp:free",
        "meta-llama/llama-4-maverick:free",
        "qwen/qwen3-235b-a22b:free",
        "mistralai/mistral-small-3.1-24b-instruct:free",
        "google/gemma-3-27b-it:free"
    ];

    // DeepL
    public string DeepLApiKey { get; set; } = "";
    public bool DeepLFreeApi { get; set; } = true;
    public bool UseDeepLForMarkdown { get; set; } = false;
    public bool UseDeepLForSubtitles { get; set; } = false;

    // DeepLX — self-hosted DeepL proxy (no API key). github.com/OwO-Network/DeepLX
    public string DeepLXEndpoint { get; set; } = TranslationService.DefaultDeepLXEndpoint;
    // Optional DeepL Pro dl_session cookie — lifts the free-tier IP rate limit (uses /v1/translate).
    public string DeepLXToken { get; set; } = "";
    public bool UseDeepLXForMarkdown { get; set; } = false;
    public bool UseDeepLXForSubtitles { get; set; } = false;

    // Azure AI Translator (Foundry / Cognitive Services)
    public string AzureTranslatorApiKey { get; set; } = "";
    public string AzureTranslatorEndpoint { get; set; } = "https://api.cognitive.microsofttranslator.com";
    public string AzureTranslatorRegion { get; set; } = "";
    public bool UseAzureTranslatorForMarkdown { get; set; } = false;
    public bool UseAzureTranslatorForSubtitles { get; set; } = false;

    // Google Translate (free, unofficial endpoint — no API key required)
    public bool UseGoogleTranslateForMarkdown { get; set; } = false;
    public bool UseGoogleTranslateForSubtitles { get; set; } = false;

    // Azure Speech
    public string AzureSpeechApiKey { get; set; } = "";
    public string AzureSpeechRegion { get; set; } = "";
    public string SpeechSourceLanguage { get; set; } = "English";

    // Text-to-speech provider: "Azure" (cloud) or "Local" (OS voices: Windows SAPI5 or Linux Piper / Speech Dispatcher, e.g. BGMTTS)
    public string SpeechProvider { get; set; } = "Azure";
    // Local voice per app language ("Bulgarian" -> "BGMTTS Симона"); empty/missing = auto by language
    public Dictionary<string, string> LocalTtsVoices { get; set; } = [];
    // Local speaking rate, -10 (slowest) .. 10 (fastest)
    public int LocalTtsRate { get; set; } = 0;

    // Flashcards: category filter (null = all categories, "" = cards without a category)
    public string? FlashcardCategoryFilter { get; set; }

    // Markdown preview session
    public string LastPreviewFilePath { get; set; } = "";
    public List<string> RecentPreviewFiles { get; set; } = [];
    public Dictionary<string, int> PreviewLastReadParagraphByFile { get; set; } = [];
    public Dictionary<string, double> PreviewLastScrollRatioByFile { get; set; } = [];  // kept for backwards compat, no longer used for restore
    public Dictionary<string, double> PreviewLastScrollOffsetByFile { get; set; } = [];  // absolute pixel offset
    public Dictionary<string, int> PreviewLastPageByFile { get; set; } = [];
    public Dictionary<string, double> WysiwygLastScrollOffsetByFile { get; set; } = [];  // scrollTop within the current page's content area

    // Translation progress by file/session
    public Dictionary<string, int> MarkdownLastTranslatedIndexByFile { get; set; } = [];
    public Dictionary<string, int> SubtitlesLastTranslatedIndexByFile { get; set; } = [];
    public Dictionary<string, int> MarkdownLastSelectedIndexByFile { get; set; } = [];
    public Dictionary<string, int> SubtitlesLastSelectedIndexByFile { get; set; } = [];

    public string DefaultLanguage { get; set; } = "Bulgarian";

    public int BatchSize { get; set; } = 30;
    public int MarkdownBatchSize { get; set; } = 10;
    // Ollama / LM Studio (local providers) translate one line per request by default since
    // that's the more reliable prompt format for weaker local models. Grouping short subtitle
    // replicas gives the model more surrounding context — user-configurable per subtitle tab.
    public int SubtitlesLocalBatchSize { get; set; } = 1;
    public int DelayBetweenRequestsMs { get; set; } = 3000;
    public double Temperature { get; set; } = 1.0;

    public string ActiveApiKey => GetProviderApiKey(Provider);

    /// <summary>True when the active translation provider needs a non-empty API key to work.</summary>
    public bool ActiveProviderRequiresApiKey => ProviderRequiresApiKey(Provider);

    public string ActiveModel => Provider switch
    {
        AiProvider.GitHubCopilot => GitHubCopilotModel,
        AiProvider.OpenRouter => OpenRouterModel,
        AiProvider.Gemini => GeminiModel,
        AiProvider.DeepSeek => DeepSeekModel,
        AiProvider.Groq => GroqModel,
        AiProvider.OllamaLmStudio => OllamaLmStudioModel,
        AiProvider.Qwen => QwenModel,
        _ => OpenAiModel
    };

    // GitHub Copilot inference endpoint (selectable in Settings): either the local Copilot CLI
    // driven through the official SDK (CopilotCliService.CliEndpoint — default on desktop), or
    // api.githubcopilot.com directly with the device-flow token. GitHub Models
    // (models.inference.ai.azure.com) was fully retired on 2026-07-30.
    public string GitHubCopilotInferenceUrl { get; set; } = CopilotCliService.IsSupported
        ? CopilotCliService.CliEndpoint
        : "https://api.githubcopilot.com/chat/completions";

    // Optional explicit path to the Copilot CLI executable; empty = auto-detect (PATH, npm, winget).
    public string GitHubCopilotCliPath { get; set; } = "";

    /// <summary>True when GitHub Copilot calls go through the locally installed Copilot CLI.</summary>
    public bool UsesGitHubCopilotCli =>
        CopilotCliService.IsSupported && CopilotCliService.IsCliEndpoint(GitHubCopilotInferenceUrl);

    public string ActiveEndpoint => GetProviderEndpoint(Provider);

    // ── Chat (AI Assistant) active settings ─────────────────────────────────
    // Falls back to the translation provider when the chat-specific key is not set
    // (e.g. fresh install where ChatProvider JSON field doesn't exist yet).

    /// <summary>
    /// The provider actually used for chat. When the explicitly selected ChatProvider
    /// has no API key configured, falls back to the translation Provider.
    /// </summary>
    public AiProvider EffectiveChatProvider
    {
        get
        {
            var chatKey = ChatProvider switch
            {
                AiProvider.GitHubCopilot  => GitHubCopilotApiKey,
                AiProvider.OpenRouter     => OpenRouterApiKey,
                AiProvider.Gemini         => GeminiApiKey,
                AiProvider.DeepSeek       => DeepSeekApiKey,
                AiProvider.Groq           => GroqApiKey,
                AiProvider.OllamaLmStudio => OllamaLmStudioApiKey,
                AiProvider.Qwen           => QwenApiKey,
                _                         => OpenAiApiKey
            };
            // Local providers can work without a key — treat as configured when endpoint is set
            if (ChatProvider == AiProvider.OllamaLmStudio)
                return !string.IsNullOrWhiteSpace(OllamaLmStudioEndpoint) ? ChatProvider : Provider;
            // The Copilot CLI brings its own login
            if (ChatProvider == AiProvider.GitHubCopilot && UsesGitHubCopilotCli)
                return ChatProvider;
            return string.IsNullOrWhiteSpace(chatKey) ? Provider : ChatProvider;
        }
    }

    public string ChatActiveApiKey => GetProviderApiKey(EffectiveChatProvider);

    /// <summary>True when the active chat provider needs a non-empty API key to work.</summary>
    public bool ChatProviderRequiresApiKey => ProviderRequiresApiKey(EffectiveChatProvider);

    public string ChatActiveModel => GetChatModel(EffectiveChatProvider);

    public string ChatActiveEndpoint => GetProviderEndpoint(EffectiveChatProvider);

    // ── Generic per-provider accessors ──────────────────────────────────────
    // Unlike ChatActiveXxx (which always resolves through EffectiveChatProvider,
    // the single app-wide "Chat AI" setting), these accept an arbitrary provider
    // so callers — like the standalone AI Chat tab — can let the user pick any
    // already-configured provider/model independently of that global setting.

    public string GetProviderApiKey(AiProvider provider) => provider switch
    {
        AiProvider.GitHubCopilot  => GitHubCopilotApiKey,
        AiProvider.OpenRouter     => OpenRouterApiKey,
        AiProvider.Gemini         => GeminiApiKey,
        AiProvider.DeepSeek       => DeepSeekApiKey,
        AiProvider.Groq           => GroqApiKey,
        AiProvider.OllamaLmStudio => OllamaLmStudioApiKey,
        AiProvider.Qwen           => QwenApiKey,
        _                         => OpenAiApiKey
    };

    public string GetProviderEndpoint(AiProvider provider) => provider switch
    {
        AiProvider.GitHubCopilot  => GitHubCopilotInferenceUrl,
        AiProvider.OpenRouter     => "https://openrouter.ai/api/v1/chat/completions",
        AiProvider.Gemini         => "https://generativelanguage.googleapis.com/v1beta/models",
        AiProvider.DeepSeek       => "https://api.deepseek.com/chat/completions",
        AiProvider.Groq           => "https://api.x.ai/v1/chat/completions",
        AiProvider.OllamaLmStudio => OllamaLmStudioEndpoint,
        AiProvider.Qwen           => "https://dashscope-intl.aliyuncs.com/compatible-mode/v1/chat/completions",
        _                         => "https://api.openai.com/v1/chat/completions"
    };

    /// <summary>True when the given provider needs a non-empty API key to work.</summary>
    public bool ProviderRequiresApiKey(AiProvider provider) => provider switch
    {
        AiProvider.OllamaLmStudio => false,
        AiProvider.GitHubCopilot  => !UsesGitHubCopilotCli,
        _                         => true
    };

    /// <summary>True when the given provider has whatever it needs (API key, or local endpoint) to be usable.</summary>
    public bool IsProviderConfigured(AiProvider provider) =>
        !ProviderRequiresApiKey(provider) || !string.IsNullOrWhiteSpace(GetProviderApiKey(provider));

    /// <summary>The Chat AI model configured in Settings for the given provider.</summary>
    public string GetChatModel(AiProvider provider) => provider switch
    {
        AiProvider.GitHubCopilot  => ChatGitHubCopilotModel,
        AiProvider.OpenRouter     => ChatOpenRouterModel,
        AiProvider.Gemini         => ChatGeminiModel,
        AiProvider.DeepSeek       => ChatDeepSeekModel,
        AiProvider.Groq           => ChatGroqModel,
        AiProvider.OllamaLmStudio => ChatOllamaLmStudioModel,
        AiProvider.Qwen           => ChatQwenModel,
        _                         => ChatOpenAiModel
    };

    /// <summary>
    /// The model choices configured in Settings for the given provider — the user-extensible
    /// picker list where one exists (GitHub Copilot, Groq, OpenRouter, Ollama/LM Studio, Qwen, Gemini),
    /// otherwise just the single model configured for that provider.
    /// </summary>
    public List<string> GetChatModelOptions(AiProvider provider) => provider switch
    {
        AiProvider.GitHubCopilot  => GitHubCopilotModels,
        AiProvider.Groq           => GroqModels,
        AiProvider.OpenRouter     => OpenRouterFreeModels,
        AiProvider.OllamaLmStudio => OllamaModels,
        AiProvider.Qwen           => QwenModels,
        // The configured model goes first: it is the one preselected for this provider.
        AiProvider.Gemini         => [ChatGeminiModel, .. GeminiModels.Select(m => m.Id)],
        _                         => [GetChatModel(provider)]
    };

    public static string DisplayName(AiProvider provider) => provider switch
    {
        AiProvider.GitHubCopilot  => "GitHub Copilot",
        AiProvider.OpenRouter     => "OpenRouter",
        AiProvider.Gemini         => "Gemini",
        AiProvider.DeepSeek       => "DeepSeek",
        AiProvider.Groq           => "xAI",
        AiProvider.OllamaLmStudio => "llama.cpp / LM Studio",
        AiProvider.Qwen           => "Qwen",
        _                         => "OpenAI"
    };
}
